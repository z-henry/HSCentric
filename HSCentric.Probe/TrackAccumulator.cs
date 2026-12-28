using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace HSCentric.Probe
{
    // Level offsets and source counters belong to one global reward track and one game process.
    internal sealed class TrackAccumulator
    {
        private sealed class Change
        {
            internal int BeforeLevel, BeforeXp, Level, Xp;
            internal string Source;
        }

        private readonly ConcurrentQueue<Change> pending = new ConcurrentQueue<Change>();
        private readonly List<Tuple<int, int>> ranges = new List<Tuple<int, int>>();
        private int[] offsets;
        private Sources counts;
        private long lastGain;
        private int firstTotal;
        internal int TrackId { get; private set; }

        internal void Observe(int beforeLevel, int beforeXp, int level, int xp, string source)
        {
            if (pending.Count >= 512) return;
            pending.Enqueue(new Change { BeforeLevel = beforeLevel, BeforeXp = beforeXp,
                Level = level, Xp = xp, Source = source });
        }

        internal void Load(int id, int[] costs)
        {
            if (id <= 0 || costs == null || costs.Length == 0 || TrackId == id) return;
            var next = new int[costs.Length + 1];
            for (int i = 0; i < costs.Length; i++)
            {
                if (costs[i] < 0) return;
                next[i + 1] = checked(next[i] + costs[i]);
            }
            if (TrackId != 0) while (pending.TryDequeue(out _)) { }
            offsets = next;
            TrackId = id;
            counts = new Sources();
            lastGain = 0;
            firstTotal = -1;
            ranges.Clear();
        }

        private int Total(int level, int xp)
        {
            if (offsets == null || level < 1 || level >= offsets.Length || xp < 0) return -1;
            int cost = offsets[level] - offsets[level - 1];
            if (cost > 0 && xp > cost) return -1;
            return checked(offsets[level - 1] + xp);
        }

        // Merge adjacent ranges. The same or overlapping notification cannot classify two rewards.
        private bool Remember(int start, int end)
        {
            int i = ranges.Count;
            while (i > 0 && ranges[i - 1].Item1 >= start) i--;
            if ((i > 0 && ranges[i - 1].Item2 > start) || (i < ranges.Count && ranges[i].Item1 < end)) return false;
            if (i < ranges.Count && ranges[i].Item1 == end)
            {
                end = ranges[i].Item2;
                ranges.RemoveAt(i);
            }
            if (i > 0 && ranges[i - 1].Item2 == start)
            {
                start = ranges[--i].Item1;
                ranges.RemoveAt(i);
            }
            ranges.Insert(i, Tuple.Create(start, end));
            return true;
        }

        internal Progress Read(int level, int xp, int needed, out Gain latest)
        {
            latest = null;
            int total = Total(level, xp);
            if (total < 0 || (firstTotal >= 0 && total < firstTotal + counts.Sum)) return null;
            if (firstTotal < 0) firstTotal = total;
            // A notification may precede the updated model. Leave it pending until the reward is visible.
            int remaining = pending.Count;
            while (remaining-- > 0 && pending.TryDequeue(out var item))
            {
                int start = Total(item.BeforeLevel, item.BeforeXp);
                int end = Total(item.Level, item.Xp);
                if (start < firstTotal || end <= start) continue;
                if (end > total) { pending.Enqueue(item); continue; }
                if (!Remember(start, end)) continue;
                int amount = end - start;
                switch (item.Source)
                {
                    case "Quest": counts.Quest += amount; break;
                    case "Achievement": counts.Achievement += amount; break;
                    case "Battle": counts.Battle += amount; break;
                    case "Other": counts.Other += amount; break;
                    default: continue;
                }
                lastGain++;
                latest = new Gain { Amount = amount, Source = item.Source, EndTotal = end };
            }
            return new Progress { TrackId = TrackId, Level = level, Xp = xp, TotalXp = total,
                XpRequired = Math.Max(0, needed), SessionXp = counts.Copy(), LastGainSeq = lastGain };
        }
    }
}
