using Hearthstone.Progression;
using PegasusUtil;
using System;

namespace HSCentric.Probe
{
    // Read the value already fetched by the game or another plugin. Do not consume the notification again.
    internal sealed class TrackReader
    {
        private readonly TrackAccumulator tracker = new TrackAccumulator();
        private int globalMax;

        internal int GlobalCap(int trackId, int hardCap) =>
            hardCap > 0 ? hardCap : tracker.TrackId == trackId ? globalMax : 0;

        internal void Observe(RewardTrackXpNotification notification)
        {
            if (notification?.XpChange == null) return;
            foreach (var item in notification.XpChange)
            {
                if (item.RewardTrackType != (int)Assets.Global.RewardTrackType.GLOBAL) continue;
                string source;
                switch ((RewardSourceType)item.RewardSourceType)
                {
                    case RewardSourceType.UNKNOWN: continue;
                    case RewardSourceType.MERCENARY_TASK:
                    case RewardSourceType.QUEST: source = "Quest"; break;
                    case RewardSourceType.ACHIEVEMENT: source = "Achievement"; break;
                    case RewardSourceType.XP_PER_GAME: source = "Battle"; break;
                    default: source = "Other"; break;
                }
                tracker.Observe(item.PrevLevel, item.PrevXp, item.CurrLevel, item.CurrXp, source);
            }
        }

        internal Progress Read(out Gain latest)
        {
            latest = null;
            var reward = RewardTrackManager.Get()?.GetRewardTrack(Assets.Global.RewardTrackType.GLOBAL);
            var model = reward?.TrackDataModel;
            if (model == null || model.Expired || !reward.IsValid || reward.RewardTrackId <= 0 || model.Level <= 0) return null;
            if (tracker.TrackId != reward.RewardTrackId)
            {
                var levels = global::GameUtils.GetRewardTrackLevelsForRewardTrack(reward.RewardTrackId);
                if (levels == null || levels.Count == 0) return null;
                tracker.Load(reward.RewardTrackId, levels.ConvertAll(record => record.XpNeeded).ToArray());
                if (tracker.TrackId != reward.RewardTrackId) return null;
                globalMax = levels.Count;
            }
            var p = tracker.Read(model.Level, model.Xp, model.XpNeeded, out latest);
            if (p != null) p.MaxLevel = GlobalCap(reward.RewardTrackId, model.LevelHardCap);
            return p;
        }

        // These are already loaded, local game models. Never request a login or select a track here.
        internal static EventTrack ReadEvent(bool upcoming)
        {
            var events = SpecialEventManager.Get();
            var timing = EventTimingManager.Get();
            var rewards = RewardTrackManager.Get();
            if (events == null || timing?.HasReceivedEventTimingsFromServer != true ||
                rewards?.HasReceivedRewardTracksFromServer != true) return null;
            var record = upcoming ? events.GetUpcomingSpecialEvent(TimeSpan.FromDays(60)) : events.GetCurrentSpecialEvent(true);
            var active = upcoming ? null : rewards.GetCurrentEventRewardTrack();
            if (record == null || record.RewardTracks?.Count == 0)
                return upcoming || active != null ? null : new EventTrack { State = "None" };
            if (record.RewardTracks == null) return null;
            var start = timing.GetEventStartTimeUtc(record.EventTiming);
            var end = timing.GetEventEndTimeUtc(record.EventTiming);
            if (!start.HasValue || !end.HasValue) return null;
            var track = new EventTrack {
                State = upcoming ? "Upcoming" : "Selecting", EventId = record.ID,
                Name = record.DisplayName?.GetString(),
                StartUtc = DateTime.SpecifyKind(start.Value, DateTimeKind.Utc),
                EndUtc = DateTime.SpecifyKind(end.Value, DateTimeKind.Utc)
            };
            if (string.IsNullOrWhiteSpace(track.Name)) track.Name = "活动 " + record.ID;
            if (!track.ValidWindow()) return null;
            if (upcoming) return track.StartUtc > DateTime.UtcNow ? track : null;
            if (!track.Contains(DateTime.UtcNow)) return null;
            if (active == null) return track;
            var model = active.TrackDataModel;
            if (model == null || model.Expired || !record.RewardTracks.Exists(t => t.EventRewardTrackId == active.RewardTrackId))
                return null;
            track.State = "Active";
            track.TrackId = active.RewardTrackId;
            track.Level = model.Level;
            track.MaxLevel = model.LevelHardCap > 0 ? model.LevelHardCap :
                (global::GameUtils.GetRewardTrackLevelsForRewardTrack(active.RewardTrackId)?.Count ?? 0);
            track.Xp = model.Xp;
            track.XpRequired = Math.Max(0, model.XpNeeded);
            return track.ValidAt(DateTime.UtcNow) ? track : null;
        }
    }
}
