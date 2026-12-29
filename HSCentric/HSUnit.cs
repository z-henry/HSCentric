using HSCentric.Const;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Serialization.Formatters.Binary;
using System.Text;
using System.Threading.Tasks;

namespace HSCentric
{
	public enum PauseKind { None, Manual, Suspended }

	[Serializable]
	public class HSUnit
	{
		public HSUnit()
		{
			m_taskManager = new TaskManager(this, null, new TaskUnit(), false);
		}

		[Serializable]
		public class CacheConfig
		{
			[Serializable]
			public class MercCacheConfig
			{
				public string mode = "";
				public DateTime awakeTime = new DateTime(2000, 1, 1);
				public int awakePeriod = 25;
				public string teamName = "";
				public string strategyName = "";
				public bool PluginEnable = false;
				public bool scale = false;
				public string map = "2-5";
				public int numCore = 0;
				public int numTotal = 6;
			}
			[Serializable]
			public class BGCacheConfig
			{
				public bool PluginEnable = false;
			}

			public MercCacheConfig mercCacheConfig = new MercCacheConfig();
			public BGCacheConfig bgCacheConfig = new BGCacheConfig();
		}

		public object DeepClone()
		{
			BinaryFormatter bf = new BinaryFormatter();
			MemoryStream ms = new MemoryStream();
			bf.Serialize(ms, this); //复制到流中
			ms.Position = 0;
			return (bf.Deserialize(ms));
		}

		public CacheConfig BasicConfigValue
		{
			get
			{
				m_cacheConfig.mercCacheConfig = ReadConfigValue_Merc() ?? m_cacheConfig.mercCacheConfig;
				m_cacheConfig.bgCacheConfig = ReadConfigValue_BG() ?? m_cacheConfig.bgCacheConfig;
				return m_cacheConfig;
			}
		}

		[field: NonSerialized] internal GameSession Session { get; set; }
		internal bool RewardSleep { get; set; }
		internal RewardHistory Rewards { get; set; } = new RewardHistory();
		// Keep today's confirmed achievements across a task-driven game restart.
		// Never use the previous controller's persisted display strings to switch a task.
		internal DateTime VerifiedOn { get; set; }
		internal HSCentric.Probe.Rankings VerifiedRanks { get; set; }

		internal static HSCentric.Probe.Rank RankFor(HSCentric.Probe.Rankings ranks, TASK_MODE mode)
		{
			switch (mode)
			{
				case TASK_MODE.标准: return ranks?.Standard;
				case TASK_MODE.狂野: return ranks?.Wild;
				case TASK_MODE.经典: return ranks?.Classic;
				case TASK_MODE.幻变: return ranks?.Twist;
				default: return null;
			}
		}
		internal PauseKind Pause { get; private set; }
		internal DateTime? PauseUntilUtc { get; private set; }

		internal void PauseUntil(PauseKind reason, DateTime untilUtc)
		{
			Enable = false;
			Pause = reason;
			PauseUntilUtc = untilUtc;
		}

		public bool Enable
		{
			get { return m_enable; }
			set
			{
				if (m_enable != value && value == true)
				{
					for (int i = 0; i < m_fileLastEdit.Length; ++i)
						m_fileLastEdit[i] = DateTime.Now;
				}

				m_enable = value;
				Pause = PauseKind.None;
				PauseUntilUtc = null;
				if (!value) LastXPUpdateTime = DateTime.MaxValue;

			}
		}

		public string ID
		{
			get { return m_ID; }
			set { m_ID = value; }
		}

		public string Token
		{
			get { return m_token; }
			set { m_token = value; }
		}

		public string HBPath
		{
			get { return m_hbPath; }
			set { m_hbPath = value; }
		}

		public string HSPath
		{
			get { return m_hsPath; }
			set { m_hsPath = value; }
		}

		public TaskUnit CurrentTask
		{
			get { return Tasks.GetCurrentTask(); }
		}

		public TaskManager Tasks
		{
			get { return m_taskManager; }
			set { m_taskManager = value; }
		}

		public RewardXP XP
		{
			get { return m_rewardXP; }
			set { m_rewardXP = value; }
		}

		public string XPRate
		{
			get 
			{
				if (m_totalRunningTime == 0)
					return "0+0+0";
				return $"{((double)(m_totalGaintXP - m_totalGaintXP_Quest - m_totalGaintXP_Achieve - m_totalGaintXP_Other - DailyStats.UnknownXp) / m_totalRunningTime * 3600):0}+" +
					$"{((double)(m_totalGaintXP_Quest) / m_totalRunningTime * 3600):0}+" +
					$"{((double)(m_totalGaintXP_Achieve + m_totalGaintXP_Other) / m_totalRunningTime * 3600):0}";
			}
		}

		public DailyStatistics DailyStats { get; set; } = new DailyStatistics();
		public ExperienceTotals HistoricalStats => new ExperienceTotals { Xp = Math.Max(0, TotalGaintXP), RuntimeSeconds = Math.Max(0, TotalRunningTime),
			QuestXp = Math.Max(0, TotalGaintXP_Quest), OtherXp = Math.Max(0, TotalGaintXP_Other),
			AchievementXp = Math.Max(0, TotalGaintXP_Achieve), UnknownXp = DailyStats.UnknownXp };

		public Int64 TotalRunningTime
		{
			get { return m_totalRunningTime; }
			set { m_totalRunningTime = value; }
		}

		public Int64 TotalGaintXP
		{
			get { return m_totalGaintXP; }
			set { m_totalGaintXP = value; }
		}

		public Int64 TotalGaintXP_Quest
		{
			get { return m_totalGaintXP_Quest; }
			set { m_totalGaintXP_Quest = value; }
		}

		public Int64 TotalGaintXP_Achieve
		{
			get { return m_totalGaintXP_Achieve; }
			set { m_totalGaintXP_Achieve = value; }
		}

		public Int64 TotalGaintXP_Other
		{
			get { return m_totalGaintXP_Other; }
			set { m_totalGaintXP_Other = value; }
		}

		public string ClassicRate
		{
			get { return m_classicRate; }
			set { m_classicRate = value; }
		}

		public int MercPvpRate
		{
			get { return m_pvpRate; }
			set { m_pvpRate = value; }
		}

		public int HSModPort
		{
			get { return m_hsmodPort; }
			set { m_hsmodPort = value; }
		}

		public int StatsMonth
		{
			get { return m_statsMonth; }
			set { m_statsMonth = value; }
		}
		public DateTime LastXPUpdateTime
		{
			get { return m_lastXPUpdateTime; }
			set
			{
				if (m_lastXPUpdateTime != value)
				{
					if (value == DateTime.MaxValue)
						Out.Debug(string.Format($"[{ID}] 更新经验效率：关闭"));
					else if (m_lastXPUpdateTime == DateTime.MaxValue)
						Out.Debug(string.Format($"[{ID}] 更新经验效率：开启"));
				}
				m_lastXPUpdateTime = value; 
			}
		}

		public void InitConfig()
		{
			InitMercPlugin();
			InitHsMod();
			InitBGPlugin();
		}

		private void InitMercPlugin()
		{
			DirectoryInfo pathConfig = new DirectoryInfo(System.IO.Path.GetDirectoryName(m_hsPath) + "/BepInEx/config/" + ID + "/io.github.jimowushuang.hs.cfg");
			if (false == System.IO.File.Exists(pathConfig.ToString()))
			{
				// 获取文件的目录路径
				string directory = System.IO.Path.GetDirectoryName(pathConfig.ToString());

				// 如果目录不存在，创建目录
				if (!Directory.Exists(directory))
					Directory.CreateDirectory(directory);

				// 创建文件并写入空内容或初始内容，UTF-8 编码
				using (StreamWriter sw = new StreamWriter(pathConfig.ToString(), false, new UTF8Encoding(false)))
				{
					sw.Write("");  // 可以在这里写入默认内容，如果不需要可以留空
				}
			}

			MyConfig.WriteIniValue("配置", "是否自动升级技能", true.ToString(), pathConfig.ToString());
			MyConfig.WriteIniValue("配置", "是否自动制作佣兵", true.ToString(), pathConfig.ToString());
		}

		private void InitBGPlugin()
		{
			DirectoryInfo pathConfig = new DirectoryInfo(System.IO.Path.GetDirectoryName(m_hsPath) + "/BepInEx/config/" + ID + "/Battlegrounds.cfg");
			if (false == System.IO.File.Exists(pathConfig.ToString()))
			{
				// 获取文件的目录路径
				string directory = System.IO.Path.GetDirectoryName(pathConfig.ToString());

				// 如果目录不存在，创建目录
				if (!Directory.Exists(directory))
					Directory.CreateDirectory(directory);

				// 创建文件并写入空内容或初始内容，UTF-8 编码
				using (StreamWriter sw = new StreamWriter(pathConfig.ToString(), false, new UTF8Encoding(false)))
				{
					sw.Write("");  // 可以在这里写入默认内容，如果不需要可以留空
				}
			}

			MyConfig.WriteIniValue("配置", "前四摆烂", true.ToString(), pathConfig.ToString());
			MyConfig.WriteIniValue("配置", "维持分段", "2000", pathConfig.ToString());
			MyConfig.WriteIniValue("配置", "快捷键调试", false.ToString(), pathConfig.ToString());
		}

		private void InitHsMod()
		{
			DirectoryInfo pathConfig = new DirectoryInfo(System.IO.Path.GetDirectoryName(m_hsPath) + "/BepInEx/config/" + ID + "/HsMod.cfg");
			if (false == File.Exists(pathConfig.ToString()))
			{
				// 获取文件的目录路径
				string directory = System.IO.Path.GetDirectoryName(pathConfig.ToString());

				// 如果目录不存在，创建目录
				if (!Directory.Exists(directory))
					Directory.CreateDirectory(directory);

				// 创建文件并写入空内容或初始内容，UTF-8 编码
				using (StreamWriter sw = new StreamWriter(pathConfig.ToString(), false, new UTF8Encoding(false)))
				{
					sw.Write("");  // 可以在这里写入默认内容，如果不需要可以留空
				}
			}

			MyConfig.WriteIniValue("全局", "HsMod状态", true.ToString(), pathConfig.ToString());
			MyConfig.WriteIniValue("全局", "设置模板", "AwayFromKeyboard", pathConfig.ToString());
 			MyConfig.WriteIniValue("全局", "游戏帧率", "15", pathConfig.ToString());
			MyConfig.WriteIniValue("优化", "自动置换卡牌", true.ToString(), pathConfig.ToString());
			MyConfig.WriteIniValue("炉石", "快速战斗", true.ToString(), pathConfig.ToString());
			MyConfig.WriteIniValue("开发", "网站端口", m_hsmodPort.ToString(), pathConfig.ToString());
			
		}

		public void ReleaseConfig()
		{
			ReleaseMercPlugin();
			ReleaseHsMod();
		}
				

		private void ReleaseMercPlugin()
		{
			DirectoryInfo pathConfig = new DirectoryInfo(System.IO.Path.GetDirectoryName(m_hsPath) + "/BepInEx/config/" + ID + "/io.github.jimowushuang.hs.cfg");
			if (true == File.Exists(pathConfig.ToString()))
				MyConfig.WriteIniValue("配置", "插件开关", false.ToString(), pathConfig.ToString());
		}

		private void ReleaseBGPlugin()
		{
			DirectoryInfo pathConfig = new DirectoryInfo(System.IO.Path.GetDirectoryName(m_hsPath) + "/BepInEx/config/" + ID + "/Battlegrounds.cfg");
			if (true == File.Exists(pathConfig.ToString()))
				MyConfig.WriteIniValue("配置", "插件开关", false.ToString(), pathConfig.ToString());
		}

		private void ReleaseHsMod()
		{
			DirectoryInfo pathConfig = new DirectoryInfo(System.IO.Path.GetDirectoryName(m_hsPath) + "/BepInEx/config/" + ID + "/HsMod.cfg");
			if (true == File.Exists(pathConfig.ToString()))
				MyConfig.WriteIniValue("全局", "HsMod状态", false.ToString(), pathConfig.ToString());
		}


		public bool IsActive()
		{
			TaskUnit currentTask = CurrentTask;
			TimeSpan now = DateTime.Now.TimeOfDay;
			TimeSpan start = currentTask.StartTime.TimeOfDay;
			TimeSpan stop = currentTask.StopTime.TimeOfDay;

			if (!Enable)
				return false;

			if (stop >= start)
			{
				// 正常同一天区间
				return now >= start && now <= stop;
			}
			else
			{
				// 跨天区间，例如 23:00 - 02:00
				return now >= start || now <= stop;
			}
		}

		public bool IsProcessAlive()
		{
			using (var process = HearthstoneProcess()) return process != null;
		}

		public void KillHS()
		{
			try
			{
				using (var process = HearthstoneProcess()) process?.Kill();
				Out.Info($"[{ID}] 关闭进程");
				m_pid = 0;
				Session = null;
				LastXPUpdateTime = DateTime.MaxValue;
			}
			catch (Exception ex) { Out.Error($"[{ID}] 关闭进程失败：" + ex.Message); }
		}

		// Missing telemetry alone is not evidence that the game must be terminated.
		internal bool IsHung(DateTime utc)
		{
			if (Session == null || !Session.Online || Session.Frame == 0 || (utc - Session.FrameAt).TotalSeconds < 180) return false;
			using (var process = HearthstoneProcess())
				return process != null && process.MainWindowHandle != IntPtr.Zero && !process.Responding;
		}

		[DllImport("user32.dll")]
		private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

		private static async Task Minimize(Process process)
		{
			using (process)
			{
				try
				{
					await Task.Delay(30000);
					for (int i = 0; i < 300 && !process.HasExited; i++)
					{
						process.Refresh();
						var window = process.MainWindowHandle;
						if (window != IntPtr.Zero) { ShowWindow(window, 6); break; }
						await Task.Delay(100);
					}
				}
				catch (InvalidOperationException) { }
				catch (System.ComponentModel.Win32Exception) { }
			}
		}

		internal void StartHS(string msg, int port, bool startBuddy = false)
		{
			LastXPUpdateTime = DateTime.MaxValue;
			var process = new Process();
			process.StartInfo.UseShellExecute = false;
			process.StartInfo.FileName = m_hsPath;
			process.StartInfo.Arguments = m_token + " \"--hsunitid:" + m_ID.Replace("\"", "") + "\" --startmethod:hscentric";
			var session = new GameSession(process.StartInfo, ID, port) { StartBuddy = startBuddy };
			try
			{
				process.Start();
				m_pid = session.Pid = process.Id;
				m_startedTicks = process.StartTime.ToUniversalTime().Ticks;
				Session = session;
				Out.Info($"[{ID}] 启动 {msg} [pid:{m_pid}]");
				_ = Minimize(process);
			}
			catch { process.Dispose(); throw; }
		}

		public void StartHB(string msg = "")
		{
			var currentTask = CurrentTask;
			Process process = new Process();
			process.StartInfo.UseShellExecute = false;
			process.StartInfo.FileName = HBPath;
			process.StartInfo.WorkingDirectory = System.IO.Path.GetDirectoryName(HBPath);
			process.StartInfo.Arguments = "--autostart --config:Default";
			process.StartInfo.Arguments += " --pid:" + m_pid.ToString();
			process.StartInfo.Arguments += " --deck:" + currentTask.TeamName;
			process.StartInfo.Arguments += " --behavior:" + ((int)(BEHAVIOR_MODE)Enum.Parse(typeof(BEHAVIOR_MODE), currentTask.StrategyName)).ToString();
			process.StartInfo.Arguments += " --rule:" + ((int)currentTask.Mode - (int)TASK_MODE.狂野).ToString();
			process.StartInfo.Arguments += " --os:10";
			process.Start();
			int pid = process.Id;
			process.Dispose();
			Out.Info(string.Format("[{0}] 启动HB {1} [pid:{2}] [arg:{3}]", ID, msg, pid, process.StartInfo.Arguments));
		}

		public bool NeedAdjustMode()
		{
			var basicConfigValue = BasicConfigValue;
			TaskUnit currentTask = CurrentTask;
			if (Common.IsBuddyMode(currentTask.Mode))
			{
				return basicConfigValue.mercCacheConfig.PluginEnable ||
					basicConfigValue.bgCacheConfig.PluginEnable;
			}
			else if (Common.IsMercMode(currentTask.Mode))
			{
				if (basicConfigValue.mercCacheConfig.PluginEnable == false ||
					currentTask.Mode.ToString() != basicConfigValue.mercCacheConfig.mode ||
					currentTask.TeamName != basicConfigValue.mercCacheConfig.teamName ||
					currentTask.StrategyName != basicConfigValue.mercCacheConfig.strategyName ||
					currentTask.Scale != basicConfigValue.mercCacheConfig.scale ||
					currentTask.Map != basicConfigValue.mercCacheConfig.map ||
					currentTask.MercTeamNumCore != basicConfigValue.mercCacheConfig.numCore ||
					currentTask.MercTeamNumTotal != basicConfigValue.mercCacheConfig.numTotal ||
					basicConfigValue.bgCacheConfig.PluginEnable)
				{
					return true;
				}
				return false;
			}
			else if (Common.IsBGMode(currentTask.Mode))
			{
				if (basicConfigValue.bgCacheConfig.PluginEnable == false || 
					basicConfigValue.mercCacheConfig.PluginEnable)
				{
					return true;
				}
				return false;
			}
			return false;
		}

		public bool AdjustMode()
		{
			TaskUnit currentTask = CurrentTask;
			WriteConfigValue(currentTask);
			var basicConfigValue = BasicConfigValue;
			return true;
		}

		private Process HearthstoneProcess()
		{
			if (m_pid == 0)
				return null;

			Process target = null;
			try
			{
				target = Process.GetProcessById(m_pid);
				if (target.HasExited || target.StartTime.ToUniversalTime().Ticks != m_startedTicks)
				{
					target.Dispose();
					return null;
				}
			}
			catch
			{
				target?.Dispose();
				return null;
			}
			return target;
		}

		private CacheConfig.MercCacheConfig ReadConfigValue_Merc()
		{
			DirectoryInfo pathConfig = new DirectoryInfo(System.IO.Path.GetDirectoryName(m_hsPath) + "/BepInEx/config/" + ID + "/io.github.jimowushuang.hs.cfg");
			if (false == File.Exists(pathConfig.ToString()))
				return null;
			FileInfo fileConfig = new FileInfo(pathConfig.ToString());
			if (fileConfig.LastWriteTime <= m_fileLastEdit[(int)FILE_TYPE.佣兵配置])
				return null;
			m_fileLastEdit[(int)FILE_TYPE.佣兵配置] = fileConfig.LastWriteTime;

			CacheConfig.MercCacheConfig resultConfig = new CacheConfig.MercCacheConfig();
			resultConfig.awakeTime = MyConfig.ReadIniValue<DateTime>("配置", "唤醒时间", new DateTime(2000, 1, 1), pathConfig.ToString());
			resultConfig.awakePeriod = 60 * MyConfig.ReadIniValue<int>("配置", "唤醒时间间隔", 22, pathConfig.ToString());
			resultConfig.mode = MyConfig.ReadIniValue<string>("配置", "插件运行模式", "", pathConfig.ToString());
			resultConfig.teamName = MyConfig.ReadIniValue<string>("配置", "使用的队伍名称", "", pathConfig.ToString());
			resultConfig.strategyName = MyConfig.ReadIniValue<string>("配置", "战斗策略", "", pathConfig.ToString());
			resultConfig.PluginEnable = MyConfig.ReadIniValue<bool>("配置", "插件开关", false, pathConfig.ToString());
			resultConfig.scale = MyConfig.ReadIniValue<bool>("配置", "自动齿轮加速", false, pathConfig.ToString());
			resultConfig.map = MyConfig.ReadIniValue<string>("配置", "要刷的地图", "2-5", pathConfig.ToString());
			resultConfig.numCore = MyConfig.ReadIniValue<int>("配置", "队伍核心人数", 0, pathConfig.ToString());
			resultConfig.numTotal = MyConfig.ReadIniValue<int>("配置", "总队伍人数", 6, pathConfig.ToString());

			return resultConfig;
		}
		private CacheConfig.BGCacheConfig ReadConfigValue_BG()
		{
			DirectoryInfo pathConfig = new DirectoryInfo(System.IO.Path.GetDirectoryName(m_hsPath) + "/BepInEx/config/" + ID + "/Battlegrounds.cfg");
			if (false == File.Exists(pathConfig.ToString()))
				return null;
			FileInfo fileConfig = new FileInfo(pathConfig.ToString());
			if (fileConfig.LastWriteTime <= m_fileLastEdit[(int)FILE_TYPE.酒馆配置])
				return null;
			m_fileLastEdit[(int)FILE_TYPE.酒馆配置] = fileConfig.LastWriteTime;

			CacheConfig.BGCacheConfig resultConfig = new CacheConfig.BGCacheConfig();
			resultConfig.PluginEnable = MyConfig.ReadIniValue<bool>("配置", "插件开关", false, pathConfig.ToString());

			return resultConfig;
		}

		private void WriteConfigValue(TaskUnit task)
		{
			WriteConfigHSMod(task);
			WriteConfigValueMercPlugin(task);
			WriteConfigValueBGPlugin(task);
			Out.Debug($"[{ID}] 写入配置 mode:{task?.Mode} teamName:{task?.TeamName} strategyName:{task?.StrategyName} " +
				$"Enable:{Enable} Scale:{task?.Scale} Map:{task?.Map} " +
				$"MercTeamNumTotal:{task?.MercTeamNumTotal} MercTeamNumCore:{task?.MercTeamNumCore}" +
				$"ClaimReward:{task?.ClaimReward} ClaimAchievement:{task?.ClaimAchievement} RefreshQuest:{task?.RefreshQuest} "
				);
		}

		private void WriteConfigHSMod(TaskUnit task)
		{
			DirectoryInfo pathConfig = new DirectoryInfo(System.IO.Path.GetDirectoryName(m_hsPath) + "/BepInEx/config/" + ID + "/HsMod.cfg");
			if (false == System.IO.File.Exists(pathConfig.ToString()))
				return;

			// 佣兵模式有自己的齿轮
			if (Common.IsMercMode(task.Mode))
				MyConfig.WriteIniValue("全局", "变速齿轮状态", task.Scale.ToString(), pathConfig.ToString());
			else
				MyConfig.WriteIniValue("全局", "变速齿轮状态", false.ToString(), pathConfig.ToString());
			MyConfig.WriteIniValue("全局", "变速倍率", "8", pathConfig.ToString());
		}

		private void WriteConfigValueMercPlugin(TaskUnit task)
		{
			DirectoryInfo pathConfig = new DirectoryInfo(System.IO.Path.GetDirectoryName(m_hsPath) + "/BepInEx/config/" + ID + "/io.github.jimowushuang.hs.cfg");
			if (false == System.IO.File.Exists(pathConfig.ToString()))
				return;

			bool Enable = Common.IsMercMode(task.Mode);
			MyConfig.WriteIniValue("配置", "插件开关", Enable.ToString(), pathConfig.ToString());
			if (Enable == true)
			{
				MyConfig.WriteIniValue("配置", "插件运行模式", task.Mode.ToString(), pathConfig.ToString());
				MyConfig.WriteIniValue("配置", "使用的队伍名称", task.TeamName.ToString(), pathConfig.ToString());
				MyConfig.WriteIniValue("配置", "战斗策略", task.StrategyName.ToString(), pathConfig.ToString());
				MyConfig.WriteIniValue("配置", "自动齿轮加速", task.Scale.ToString(), pathConfig.ToString());
				MyConfig.WriteIniValue("配置", "要刷的地图", task.Map.ToString(), pathConfig.ToString());
				MyConfig.WriteIniValue("配置", "总队伍人数", task.MercTeamNumTotal.ToString(), pathConfig.ToString());
				MyConfig.WriteIniValue("配置", "队伍核心人数", task.MercTeamNumCore.ToString(), pathConfig.ToString());
			}
		}

		private void WriteConfigValueBGPlugin(TaskUnit task)
		{
			DirectoryInfo pathConfig = new DirectoryInfo(System.IO.Path.GetDirectoryName(m_hsPath) + "/BepInEx/config/" + ID + "/Battlegrounds.cfg");
			if (false == System.IO.File.Exists(pathConfig.ToString()))
				return;

			bool Enable = Common.IsBGMode(task.Mode);
			MyConfig.WriteIniValue("配置", "插件开关", Enable.ToString(), pathConfig.ToString());
			MyConfig.WriteIniValue("自动", "刷新任务", task.RefreshQuest.ToString(), pathConfig.ToString());
			MyConfig.WriteIniValue("自动", "领取成就", task.ClaimAchievement.ToString(), pathConfig.ToString());
			MyConfig.WriteIniValue("自动", "领取奖励", task.ClaimReward.ToString(), pathConfig.ToString());
		}

		public void UpdateStatsMonth()
		{
			if (m_statsMonth == DateTime.Now.Month)
				return;

			DateTime check_point = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1, 1, 0, 0);
			if (DateTime.Now > check_point)
			{
				m_statsMonth = DateTime.Now.Month;
				m_pvpRate = 0;
				m_classicRate = "";
			}
		}

		private DateTime m_lastXPUpdateTime = DateTime.MaxValue;
		private Int64 m_totalRunningTime = 0;
		private Int64 m_totalGaintXP = 0;
		private Int64 m_totalGaintXP_Quest = 0;
		private Int64 m_totalGaintXP_Achieve = 0;
		private Int64 m_totalGaintXP_Other = 0;
		private RewardXP m_rewardXP = new RewardXP();
		private int m_pvpRate = 0;
		private string m_classicRate = "";
		private string m_hbPath = "";//hb路径
		private string m_hsPath = "";
		private string m_token = "";//token
		private int m_pid = 0;//进程id
		private long m_startedTicks;
		private string m_ID = "";//自定id
		private bool m_enable = false;//启用状态
		private int m_hsmodPort = 58744;//hsmod端口
		private TaskManager m_taskManager;

		private readonly DateTime[] m_fileLastEdit = new DateTime[(int)FILE_TYPE.Total];
		private CacheConfig m_cacheConfig = new CacheConfig();
		private int m_statsMonth = -1;
	}
}
