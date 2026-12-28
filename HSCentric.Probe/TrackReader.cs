using Hearthstone.Progression;
using PegasusUtil;

namespace HSCentric.Probe
{
    // Read the value already fetched by the game or another plugin. Do not consume the notification again.
    internal sealed class TrackReader
    {
        private readonly TrackAccumulator tracker = new TrackAccumulator();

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
            if (model == null || !reward.IsValid || reward.RewardTrackId <= 0 || model.Level <= 0) return null;
            if (tracker.TrackId != reward.RewardTrackId)
            {
                var levels = global::GameUtils.GetRewardTrackLevelsForRewardTrack(reward.RewardTrackId);
                if (levels == null || levels.Count == 0) return null;
                tracker.Load(reward.RewardTrackId, levels.ConvertAll(record => record.XpNeeded).ToArray());
                if (tracker.TrackId != reward.RewardTrackId) return null;
            }
            return tracker.Read(model.Level, model.Xp, model.XpNeeded, out latest);
        }
    }
}
