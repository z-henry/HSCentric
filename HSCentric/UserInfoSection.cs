using System;
using System.Collections.Generic;
using System.Configuration;
using System.Xml;

namespace HSCentric
{
	public class HSUnitSection : ConfigurationSection
	{

		// Declare the UrlsCollection collection property.
		[ConfigurationProperty("HSUnit", IsRequired = true)]
		public HSUnitCollection HSUnit
		{
			get { return (HSUnitCollection)base["HSUnit"]; }
			set { base["HSUnit"] = value; }
		}
	}
	public class HSUnitCollection : ConfigurationElementCollection
	{
		protected override ConfigurationElement CreateNewElement()
		{
			return new HSUnitElement();
		}

		protected override Object GetElementKey(ConfigurationElement element)
		{
			return ((HSUnitElement)element).ID;
		}
		public void Add(HSUnitElement setting)
		{
			this.BaseAdd(setting);
		}

		public void Clear()
		{
			base.BaseClear();
		}

		public void Remove(string name)
		{
			base.BaseRemove(name);
		}
	}
	public class HSUnitElement : System.Configuration.ConfigurationElement
	{
		[ConfigurationProperty("reward_sleep", DefaultValue = false)]
		public bool RewardSleep
		{
			get { return (bool)this["reward_sleep"]; }
			set { this["reward_sleep"] = value; }
		}

		[ConfigurationProperty("reward_history", DefaultValue = "")]
		public string RewardHistory
		{
			get { return (string)this["reward_history"]; }
			set { this["reward_history"] = value; }
		}

		[ConfigurationProperty("pause_kind", IsRequired = false, DefaultValue = PauseKind.None)]
		public PauseKind Pause
		{
			get { return (PauseKind)this["pause_kind"]; }
			set { this["pause_kind"] = value; }
		}

		[ConfigurationProperty("pause_until_utc", IsRequired = false, DefaultValue = "")]
		public string PauseUntilUtc
		{
			get { return (string)this["pause_until_utc"]; }
			set { this["pause_until_utc"] = value; }
		}

		[ConfigurationProperty("daily_stats", IsRequired = false, DefaultValue = "")]
		public string DailyStats
		{
			get { return (string)this["daily_stats"]; }
			set { this["daily_stats"] = value; }
		}

		[ConfigurationProperty("id", IsRequired = true)]
		public string ID
		{
			get { return (string)this["id"]; }
			set { this["id"] = value; }
		}
		[ConfigurationProperty("enable", IsRequired = true)]
		public bool Enable
		{
			get { return (bool)this["enable"]; }
			set { this["enable"] = value; }
		}
		[ConfigurationProperty("tasks", IsRequired = true)]
		public TaskCollection Tasks
		{
			get { return (TaskCollection)base["tasks"]; }
			set { base["tasks"] = value; }
		}
		[ConfigurationProperty("tasks_spec", IsRequired = false)]
		public TaskCollection TasksSpec
		{
			get { return (TaskCollection)base["tasks_spec"]; }
			set { base["tasks_spec"] = value; }
		}

		[ConfigurationProperty("level", IsRequired = false, DefaultValue = 2)]
		public int Level
		{
			get { return (int)this["level"]; }
			set { this["level"] = value; }
		}
		[ConfigurationProperty("xp", IsRequired = false, DefaultValue = 0)]
		public int XP
		{
			get { return (int)this["xp"]; }
			set { this["xp"] = value; }
		}
		[ConfigurationProperty("hbpath", IsRequired = false, DefaultValue = "")]
		public string HBPath
		{
			get { return (string)this["hbpath"]; }
			set { this["hbpath"] = value; }
		}
		[ConfigurationProperty("hspath", IsRequired = false, DefaultValue = "")]
		public string HSPath
		{
			get { return (string)this["hspath"]; }
			set { this["hspath"] = value; }
		}

		[ConfigurationProperty("token", IsRequired = true)]
		public string Token
		{
			get { return (string)this["token"]; }
			set { this["token"] = value; }
		}
		[ConfigurationProperty("pvp_rate", IsRequired = false, DefaultValue = 0)]
		public int PvpRate
		{
			get { return (int)this["pvp_rate"]; }
			set { this["pvp_rate"] = value; }
		}
		[ConfigurationProperty("classic_rate", IsRequired = false, DefaultValue = "")]
		public string ClassicRate
		{
			get { return (string)this["classic_rate"]; }
			set { this["classic_rate"] = value; }
		}
		[ConfigurationProperty("hsmod_port", IsRequired = false, DefaultValue = 58744)]
		public int HSModPort
		{
			get { return (int)this["hsmod_port"]; }
			set { this["hsmod_port"] = value; }
		}
		[ConfigurationProperty("switch_task", IsRequired = false, DefaultValue = false)]
		public bool SwitchTask
		{
			get { return (bool)this["switch_task"]; }
			set { this["switch_task"] = value; }
		}
		[ConfigurationProperty("stats_month", IsRequired = false, DefaultValue = -1)]
		public int StatsMonth
		{
			get { return (int)this["stats_month"]; }
			set { this["stats_month"] = value; }
		}
		[ConfigurationProperty("total_running_time", IsRequired = false, DefaultValue = 0L)]
		public Int64 TotalRunningTime
		{
			get { return (Int64)this["total_running_time"]; }
			set { this["total_running_time"] = value; }
		}
		[ConfigurationProperty("total_gaint_xp", IsRequired = false, DefaultValue = 0L)]
		public Int64 TotalGaintXP
		{
			get { return (Int64)this["total_gaint_xp"]; }
			set { this["total_gaint_xp"] = value; }
		}
		[ConfigurationProperty("total_gaint_xp_quest", IsRequired = false, DefaultValue = 0L)]
		public Int64 TotalGaintXP_Quest
		{
			get { return (Int64)this["total_gaint_xp_quest"]; }
			set { this["total_gaint_xp_quest"] = value; }
		}
		[ConfigurationProperty("total_gaint_xp_achieve", IsRequired = false, DefaultValue = 0L)]
		public Int64 TotalGaintXP_Achieve
		{
			get { return (Int64)this["total_gaint_xp_achieve"]; }
			set { this["total_gaint_xp_achieve"] = value; }
		}
		[ConfigurationProperty("total_gaint_xp_other", IsRequired = false, DefaultValue = 0L)]
		public Int64 TotalGaintXP_Other
		{
			get { return (Int64)this["total_gaint_xp_other"]; }
			set { this["total_gaint_xp_other"] = value; }
		}

	}
	public class TaskCollection : ConfigurationElementCollection
	{
		protected override ConfigurationElement CreateNewElement()
		{
			return new TaskElement();
		}

		protected override Object GetElementKey(ConfigurationElement element)
		{
			return ((TaskElement)element).ID;
		}
		public void Add(TaskElement setting)
		{
			this.BaseAdd(setting);
		}

		public void Clear()
		{
			base.BaseClear();
		}

		public void Remove(string name)
		{
			base.BaseRemove(name);
		}
	}
	public class TaskElement : System.Configuration.ConfigurationElement
	{
		[ConfigurationProperty("id", IsRequired = true)]
		public int ID
		{
			get { return (int)this["id"]; }
			set { this["id"] = value; }
		}
		[ConfigurationProperty("mode", IsRequired = true)]
		public string Mode
		{
			get { return (string)this["mode"]; }
			set { this["mode"] = value; }
		}
		[ConfigurationProperty("teamname", IsRequired = true)]
		public string TeamName
		{
			get { return (string)this["teamname"]; }
			set { this["teamname"] = value; }
		}
		[ConfigurationProperty("strategyname", IsRequired = true)]
		public string StrategyName
		{
			get { return (string)this["strategyname"]; }
			set { this["strategyname"] = value; }
		}
		[ConfigurationProperty("starttime", IsRequired = true)]
		public string StartTime
		{
			get { return (string)this["starttime"]; }
			set { this["starttime"] = value; }
		}
		[ConfigurationProperty("stoptime", IsRequired = true)]
		public string StopTime
		{
			get { return (string)this["stoptime"]; }
			set { this["stoptime"] = value; }
		}
		[ConfigurationProperty("scale", IsRequired = false, DefaultValue = false)]
		public bool Scale
		{
			get { return (bool)this["scale"]; }
			set { this["scale"] = value; }
		}
		[ConfigurationProperty("claim_achievement", IsRequired = false, DefaultValue = false)]
		public bool ClaimAchievement
		{
			get { return (bool)this["claim_achievement"]; }
			set { this["claim_achievement"] = value; }
		}
		[ConfigurationProperty("claim_reward", IsRequired = false, DefaultValue = false)]
		public bool ClaimReward
		{
			get { return (bool)this["claim_reward"]; }
			set { this["claim_reward"] = value; }
		}
		[ConfigurationProperty("refresh_quest", IsRequired = false, DefaultValue = false)]
		public bool RefreshQuest
		{
			get { return (bool)this["refresh_quest"]; }
			set { this["refresh_quest"] = value; }
		}
		[ConfigurationProperty("map", IsRequired = false, DefaultValue = "2-5")]
		public string Map
		{
			get { return (string)this["map"]; }
			set { this["map"] = value; }
		}
		[ConfigurationProperty("numtotal", IsRequired = false, DefaultValue = 6)]
		public int NumTotal
		{
			get { return (int)this["numtotal"]; }
			set { this["numtotal"] = value; }
		}
		[ConfigurationProperty("numcore", IsRequired = false, DefaultValue = 0)]
		public int NumCore
		{
			get { return (int)this["numcore"]; }
			set { this["numcore"] = value; }
		}

	}
}
