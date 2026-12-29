using System;
using System.Linq;
using HSCentric.Probe;
using Newtonsoft.Json;

namespace HSCentric
{
    // Independent of both manual pauses and resettable XP statistics.
    [Serializable]
    internal sealed class RewardHistory
    {
        public int GlobalId { get; set; }
        public int GlobalMax { get; set; }
        public DateTime GlobalAtUtc { get; set; }
        public DateTime EventAtUtc { get; set; }
        public EventTrack Event { get; set; }
        public EventTrack Next { get; set; }
        public DateTime LastWakeUtc { get; set; }

        internal static RewardHistory Load(string json)
        {
            if (string.IsNullOrEmpty(json)) return new RewardHistory();
            var result = JsonConvert.DeserializeObject<RewardHistory>(json, new JsonSerializerSettings { MaxDepth = 8 });
            if (result == null || result.GlobalMax < 0 || result.GlobalMax > 10000 ||
                result.Event != null && !result.Event.ValidAt(result.EventAtUtc) ||
                result.Next != null && (result.Next.State != "Upcoming" || !result.Next.ValidWindow()))
                throw new JsonException("账号战令记录无效。");
            return result;
        }

        internal string Save() => GlobalId == 0 && Event == null && Next == null && LastWakeUtc == default(DateTime)
            ? "" : JsonConvert.SerializeObject(this);

        // Only a new, authenticated frame can move these timestamps. Flush changes now and clocks periodically.
        internal bool Observe(Sample data, DateTime at)
        {
            bool dirty = false;
            var p = data.Progress;
            if (at >= GlobalAtUtc && p != null && Progress.ValidLevel(p.TrackId, p.Level, p.MaxLevel))
            {
                dirty = GlobalId != p.TrackId || GlobalMax != p.MaxLevel;
                GlobalId = p.TrackId;
                GlobalMax = p.MaxLevel;
                GlobalAtUtc = at;
            }
            var evt = data.EventTrack;
            if (at >= EventAtUtc && evt?.ValidAt(at) == true)
            {
                // A temporary gap during refresh must not erase a known track or reduce earned levels.
                bool sameWindow = Event?.State == "Active" && Event.Contains(at);
                if (!sameWindow || evt.State == "Active" && (Event.TrackId != evt.TrackId ||
                    evt.Level > Event.Level || evt.Level == Event.Level && evt.Xp >= Event.Xp))
                {
                    dirty |= !evt.Same(Event);
                    Event = evt;
                    EventAtUtc = at;
                }
            }
            var next = data.Upcoming;
            if (next?.State == "Upcoming" && next.EventId > 0 && next.NewsId == null && next.ValidWindow() &&
                next.StartUtc > at && next.StartUtc <= at.AddDays(60) && !next.Same(Next))
            {
                Next = next;
                dirty = true;
            }
            return dirty;
        }

        internal EventTrack Current(DateTime now) =>
            Event?.State != "None" && Event?.Contains(now) == true ? Event : null;

        internal EventTrack Upcoming(RewardCalendar.Snapshot calendar, DateTime now)
        {
            var game = Next?.StartUtc > now ? Next : null;
            var news = calendar.Tracks.FirstOrDefault(t => t.StartUtc > now &&
                !SamePeriod(Event, t) && !SamePeriod(Next, t));
            return game != null && (news == null || game.StartUtc <= news.StartUtc) ? game : news;
        }

        internal RewardDecision Decide(HSUnit unit, RewardCalendar.Snapshot calendar, DateTime now)
        {
            if (!unit.RewardSleep) return RewardDecision.Run("正常调度");
            // A saved display level alone cannot establish completion. Older probes persisted
            // a verified XP checkpoint but had no hard cap field.
            var checkpoint = unit.DailyStats.Checkpoint;
            int trackId = GlobalId == 0 ? checkpoint?.TrackId ?? 0 : GlobalId;
            int cap = GlobalId == 0 ? 400 : GlobalMax;
            int level = unit.XP.Level;
            if (!Progress.ValidLevel(trackId, level, cap) || (checkpoint != null && checkpoint.TrackId != trackId))
                return RewardDecision.Run("主战令等级未确认，按时段运行");
            if (level < cap)
                return RewardDecision.Run("主战令未满级");

            var current = Current(now);
            if (current != null && (current.State == "Selecting" || current.Level < current.MaxLevel))
                return RewardDecision.Run(current.State == "Selecting" ? "等待选择活动路线" : "活动通行证未满级");

            // Permit a single new launch per confirmed start. Never infer a new event from a
            // missing sample, day change, expired schedule, application restart or manual resume.
            if (Next?.Contains(now) == true && NewStart(Next.StartUtc, EventAtUtc) && current == null)
                return RewardDecision.Wake("游戏日历 · " + Next.Name);
            if (calendar.Fresh(now))
            {
                if (calendar.SeasonUtc <= now && NewStart(calendar.SeasonUtc, GlobalAtUtc))
                    return RewardDecision.Wake("主战令已更新");
                var news = calendar.Tracks.FirstOrDefault(t => t.Contains(now));
                if (news != null && current == null && NewStart(news.StartUtc, EventAtUtc) &&
                    !SamePeriod(Next, news) && !SamePeriod(Event, news))
                    return RewardDecision.Wake("国服公告 · " + news.Name);
            }
            if (current != null) return RewardDecision.Sleep("主战令和活动通行证已满级");
            return RewardDecision.Sleep(calendar.Fresh(now) ? "未确认有新的奖励路线" : "等待可靠的活动日历");
        }

        private bool NewStart(DateTime start, DateTime observed) =>
            start > LastWakeUtc && start > observed && (observed != default(DateTime) || LastWakeUtc != default(DateTime));

        private static bool SamePeriod(EventTrack known, EventTrack news) =>
            known != null && known.State != "None" && (known.Contains(news.StartUtc) || news.Contains(known.StartUtc));

        // Match completion is not a safe stop. Wait for a fresh lobby report after reward maintenance.
        internal static bool CanStop(GameSession session, bool battlegrounds, DateTime utc)
        {
            if (session == null || !session.Fresh(utc) || session.Login != "LoggedIn" ||
                session.State != "Lobby" || !session.LobbySince.HasValue ||
                session.FrameAt - session.LobbySince.Value < TimeSpan.FromSeconds(3) ||
                battlegrounds && (!session.LobbyHeld || session.Scene != "BACON")) return false;
            var p = session.Progress;
            var evt = session.EventTrack;
            return p != null && Progress.AtCap(p.TrackId, p.Level, p.MaxLevel) &&
                evt?.ValidAt(utc) == true && (evt.State == "None" || evt.State == "Active" && evt.Level >= evt.MaxLevel);
        }
    }

    internal sealed class RewardDecision
    {
        internal bool Allowed, Consume;
        internal string Reason;
        internal static RewardDecision Run(string text) => new RewardDecision { Allowed = true, Reason = text };
        internal static RewardDecision Wake(string text) => new RewardDecision { Allowed = true, Consume = true, Reason = text };
        internal static RewardDecision Sleep(string text) => new RewardDecision { Reason = text };
    }
}
