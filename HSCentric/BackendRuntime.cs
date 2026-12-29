using System;
using System.Collections.Generic;
using System.Configuration;
using System.Linq;
using System.Threading;

namespace HSCentric
{
    internal sealed class BackendRuntime : IDisposable
    {
        private readonly ManualResetEvent stop = new ManualResetEvent(false);
        private readonly object logLock = new object();
        private readonly Queue<LogEntry> logs = new Queue<LogEntry>();
        private Thread worker;
        private ProbeServer probeServer;
        private long sequence;
        internal bool SafeMode { get; }
        internal string SessionId { get; } = Guid.NewGuid().ToString("N");
        internal string BattleNetPath { get; private set; }
        internal DateTime? NextCheck { get; private set; }
        internal bool Checking { get; private set; }
        internal bool Ready { get; private set; }

        internal BackendRuntime(bool safeMode)
        {
            SafeMode = safeMode;
            BattleNetPath = ConfigurationManager.AppSettings["bnet_path"] ?? "";
            Out.Logged += OnLog;
        }
        internal void Start()
        {
            // Bind before recovering processes so a port conflict never kills running games.
            if (!SafeMode)
            {
                string configured = ConfigurationManager.AppSettings["probe_port"];
                int port = HSCentric.Probe.Wire.DefaultPort;
                if (!string.IsNullOrWhiteSpace(configured) &&
                    (!int.TryParse(configured, out port) || port < 1024 || port > 65535))
                    throw new ConfigurationErrorsException("probe_port 须为 1024 到 65535。");
                probeServer = new ProbeServer(HSUnitManager.Get(), port);
                Out.ProbeInfo($"已监听 127.0.0.1:{probeServer.Port}");
            }
            UpdateManger.Get().Init(HSUnitManager.Get().RecoverAfterUpdated, BattleNetPath);
            HSUnitManager.Get().Init(UpdateManger.Get().Start, !SafeMode);
            if (!SafeMode)
            {
                MyRestFul.Init(ConfigurationManager.AppSettings["rest_url"]);
                worker = new Thread(Run) { IsBackground = true, Name = "HSCentric scheduler" };
                worker.Start();
            }
            Ready = true;
            Out.Info(SafeMode ? "安全模式：调度和游戏进程操作已停用。" : "Web 中控后端已启动。");
        }
        private void Run()
        {
            DateTime nextSave = DateTime.Now;
            while (!stop.WaitOne(0))
            {
                Checking = true;
                try
                {
                    var manager = HSUnitManager.Get();
                    if (manager.Access(accounts => accounts.Any(a => a.RewardSleep)))
                        manager.Calendar.RefreshIfDue(DateTime.UtcNow);
                    manager.Check();
                    if (DateTime.Now >= nextSave)
                    {
                        HSUnitManager.Get().SavePeriodicState();
                        nextSave = DateTime.Now.AddMinutes(1);
                    }
                }
                catch (Exception ex) { Out.Error("检测失败：" + ex.Message); }
                finally { Checking = false; NextCheck = DateTime.Now.AddSeconds(10); }
                if (stop.WaitOne(10000)) break;
            }
        }
        internal void SaveSettings(string path)
        {
            var config = ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.None);
            if (config.AppSettings.Settings["bnet_path"] == null) config.AppSettings.Settings.Add("bnet_path", path);
            else config.AppSettings.Settings["bnet_path"].Value = path;
            config.Save();
            BattleNetPath = path;
            UpdateManger.Get().Init(HSUnitManager.Get().RecoverAfterUpdated, path);
        }
        private void OnLog(string level, string message)
        {
            lock (logLock)
            {
                logs.Enqueue(new LogEntry { Id = ++sequence, Time = DateTime.Now, Level = level, Message = message });
                while (logs.Count > 500) logs.Dequeue();
            }
        }
        internal LogEntry[] GetLogs(long after)
        {
            lock (logLock) return logs.Where(l => l.Id > after).ToArray();
        }
        internal void RequestStop() { stop.Set(); }
        internal void WaitForStop() { stop.WaitOne(); }
        public void Dispose()
        {
            stop.Set();
            if (worker != null) worker.Join();
            if (worker != null) HSUnitManager.Get().Calendar.Dispose();
            probeServer?.Dispose();
            UpdateManger.Get().Stop();
            MyRestFul.Rlease();
            if (Ready) HSUnitManager.Get().Release();
            Out.Logged -= OnLog;
            stop.Dispose();
        }
    }
    internal sealed class LogEntry
    {
        public long Id { get; set; }
        public DateTime Time { get; set; }
        public string Level { get; set; }
        public string Message { get; set; }
    }
}
