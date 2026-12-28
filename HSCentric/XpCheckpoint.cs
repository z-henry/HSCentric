using System;
using System.Collections.Generic;
using System.Linq;
using HSCentric.Probe;

namespace HSCentric
{
    // Saved atomically with daily_stats. Progress is authoritative; notifications only classify it.
    [Serializable]
    internal sealed class XpCheckpoint
    {
        public int TrackId { get; set; }
        public int TotalXp { get; set; }
        public string Session { get; set; }
        public long GainSeq { get; set; }
        public Sources Counted { get; set; }
        public DateTime SampleDay { get; set; }
        public List<Gap> Gaps { get; set; } = new List<Gap>();

        [Serializable]
        internal sealed class Gap
        {
            public int Start { get; set; }
            public int End { get; set; }
            public DateTime Day { get; set; }
        }

        internal bool IsValid() => TrackId > 0 && TotalXp >= 0 && GainSeq >= 0 && Counted != null &&
            Counted.Covers(new Sources()) && Counted.Sum <= TotalXp &&
            Gaps != null && Gaps.All(g => g != null && g.Start >= 0 && g.End > g.Start && g.End <= TotalXp);

        internal static bool Valid(Progress p) => p != null && p.TrackId > 0 && p.Level > 0 && p.Xp >= 0 &&
            p.TotalXp >= p.Xp && p.LastGainSeq >= 0 && p.SessionXp != null &&
            p.SessionXp.Covers(new Sources()) && p.SessionXp.Sum <= p.TotalXp;

        internal static bool Apply(HSUnit unit, string session, Progress p, Gain gain, DateTime now)
        {
            if (!Valid(p)) return false;
            var daily = unit.DailyStats;
            var point = daily.Checkpoint;
            bool baseline = point == null || point.TrackId != p.TrackId;
            if (baseline)
            {
                point = new XpCheckpoint { TrackId = p.TrackId, TotalXp = p.TotalXp, Session = session,
                    GainSeq = p.LastGainSeq, Counted = p.SessionXp.Copy(), SampleDay = now.Date };
                daily.Checkpoint = point;
                unit.LastXPUpdateTime = DateTime.MaxValue;
            }
            // A stale model may briefly reappear during login. Never move a track's watermark backwards.
            if (p.TotalXp < point.TotalXp) return false;
            bool restart = session != point.Session;
            if (restart)
            {
                point.Session = session;
                point.Counted = new Sources();
                point.GainSeq = 0;
                point.Gaps.Clear();
                unit.LastXPUpdateTime = DateTime.MaxValue;
            }
            if (p.LastGainSeq < point.GainSeq || !p.SessionXp.Covers(point.Counted)) return false;
            int increase = p.TotalXp - point.TotalXp;
            bool changed = baseline || restart || increase > 0 || point.GainSeq != p.LastGainSeq;
            var start = unit.LastXPUpdateTime;
            bool continuous = start != DateTime.MaxValue && start <= now && (now - start).TotalSeconds <= 15;
            if (continuous)
            {
                // Carry the fractional second so that short intervals do not systematically undercount.
                long seconds = daily.Record(start, now, 0);
                unit.TotalRunningTime += seconds;
                unit.LastXPUpdateTime = start.AddSeconds(seconds);
            }
            else unit.LastXPUpdateTime = now;
            if (increase > 0)
            {
                unit.TotalGaintXP += increase;
                daily.UnknownXp += increase;
                // A gap across midnight without a valid sample interval has no defensible day.
                if (continuous || point.SampleDay == now.Date)
                {
                    var day = daily.Ensure(now);
                    day.Xp += increase;
                    day.UnknownXp += increase;
                    if (point.Gaps.Count > 0 && point.Gaps.Last().Day == now.Date && point.Gaps.Last().End == point.TotalXp)
                        point.Gaps.Last().End = p.TotalXp;
                    else point.Gaps.Add(new Gap { Day = now.Date, Start = point.TotalXp, End = p.TotalXp });
                }
                point.TotalXp = p.TotalXp;
            }
            unit.XP = new RewardXP { Level = p.Level, ProgressXP = p.Xp };
            point.SampleDay = now.Date;
            if (p.LastGainSeq > point.GainSeq)
            {
                var c = p.SessionXp;
                var delta = new Sources { Quest = c.Quest - point.Counted.Quest, Battle = c.Battle - point.Counted.Battle,
                    Achievement = c.Achievement - point.Counted.Achievement, Other = c.Other - point.Counted.Other };
                // Precise ranges allow a late notification to fix an earlier day's unknown XP.
                if (gain != null && gain.Amount > 0 && gain.EndTotal >= gain.Amount && gain.EndTotal <= p.TotalXp)
                {
                    int first = gain.EndTotal - gain.Amount, last = gain.EndTotal;
                    switch (gain.Source)
                    {
                        case "Quest": if (delta.Quest >= gain.Amount) delta.Quest -= point.Assign(unit, "Quest", gain.Amount, first, last); break;
                        case "Achievement": if (delta.Achievement >= gain.Amount) delta.Achievement -= point.Assign(unit, "Achievement", gain.Amount, first, last); break;
                        case "Other": if (delta.Other >= gain.Amount) delta.Other -= point.Assign(unit, "Other", gain.Amount, first, last); break;
                        case "Battle": if (delta.Battle >= gain.Amount) delta.Battle -= point.Assign(unit, "Battle", gain.Amount, first, last); break;
                    }
                }
                // A later Status can supply cumulative counts even when the individual XpGain was lost.
                // An aggregate alone cannot tell which of two days earned an unclassified reward.
                if (point.Gaps.Count > 0 && point.Gaps[0].Day == point.Gaps.Last().Day)
                {
                    point.Assign(unit, "Battle", delta.Battle);
                    point.Assign(unit, "Quest", delta.Quest);
                    point.Assign(unit, "Achievement", delta.Achievement);
                    point.Assign(unit, "Other", delta.Other);
                }
                point.Counted = c.Copy();
                point.GainSeq = p.LastGainSeq;
            }
            return changed;
        }

        private int Assign(HSUnit unit, string source, int amount, int from = 0, int to = int.MaxValue)
        {
            int requested = amount;
            for (int i = Gaps.Count - 1; i >= 0 && amount > 0; i--)
            {
                var gap = Gaps[i];
                int end = Math.Min(to, gap.End), begin = Math.Max(Math.Max(gap.Start, from), end - amount);
                int n = end - begin;
                if (n <= 0) continue;
                var day = unit.DailyStats.Ensure(gap.Day);
                if (day.UnknownXp < n || unit.DailyStats.UnknownXp < n) continue;
                if (end < gap.End) Gaps.Insert(i + 1, new Gap { Start = end, End = gap.End, Day = gap.Day });
                if (begin == gap.Start) Gaps.RemoveAt(i); else gap.End = begin;
                switch (source)
                {
                    case "Quest": day.QuestXp += n; unit.TotalGaintXP_Quest += n; break;
                    case "Achievement": day.AchievementXp += n; unit.TotalGaintXP_Achieve += n; break;
                    case "Other": day.OtherXp += n; unit.TotalGaintXP_Other += n; break;
                    // Battle XP is the remaining classified balance, as in legacy configurations.
                }
                day.UnknownXp -= n;
                unit.DailyStats.UnknownXp -= n;
                amount -= n;
            }
            return requested - amount;
        }
    }
}
