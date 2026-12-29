using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using HSCentric.Probe;

namespace HSCentric
{
    // Per launch, not per port. Only the child process gets the secret, via its private environment.
    internal sealed class GameSession
    {
        internal readonly string Id = Guid.NewGuid().ToString("N");
        private readonly string key;
        internal readonly DateTime Started = DateTime.UtcNow;
        internal int Pid;
        internal long Connection, Sequence, Frame;
        internal DateTime FrameAt;
        internal bool Online, HasSample, StartBuddy;
        internal string Login, Error, State, Scene, Mode;
        internal int? Rating;
        internal Rankings Ranks;
        internal Progress Progress;
        internal EventTrack EventTrack;
        internal bool LobbyHeld;
        internal DateTime? LobbySince;
        internal volatile bool RewardSleep;
        internal int Matches;
        internal bool PendingStop;
        internal bool PendingUpdate;

        internal GameSession(ProcessStartInfo child, string account, int port)
        {
            var bytes = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            key = Convert.ToBase64String(bytes);
            child.EnvironmentVariables[Wire.PortEnv] = port.ToString();
            child.EnvironmentVariables[Wire.SessionEnv] = Id;
            child.EnvironmentVariables[Wire.IdEnv] = account;
            child.EnvironmentVariables[Wire.KeyEnv] = key;
        }

        internal bool Authenticate(Message hello) => hello.Type == "Register" && hello.Seq == 0 &&
            hello.Pid == Pid && Pid > 0 && hello.SessionId == Id && hello.Credential == key;

        internal bool Fresh(DateTime utc) => Online && HasSample && Frame > 0 && (utc - FrameAt).TotalSeconds <= 15;
        internal string Label(DateTime utc)
        {
            if (!Fresh(utc))
            {
                if (Frame == 0 && (utc - Started).TotalSeconds < 15) return "启动中";
                if (Frame > 0 && Online && (utc - FrameAt).TotalSeconds > 60) return "疑似卡死";
                return "未知";
            }
            switch (Login)
            {
                case "Failed": return "登录失败";
                case "Disconnected": return "已断线";
                case "LoggingIn": return "登录中";
                case "LoggedIn":
                    switch (State)
                    {
                        case "InGame": return "对局中";
                        case "Lobby": return "大厅";
                        case "Matchmaking": return "匹配中";
                        case "Results": return "结算中";
                        default: return "已登录";
                    }
                default: return "未知";
            }
        }

        internal void Observe(Message message, DateTime now)
        {
            var data = message.Data;
            if (data.FrameCount > Frame)
            {
                Frame = data.FrameCount;
                FrameAt = data.CapturedUtc == default(DateTime) || data.CapturedUtc > now ? now : data.CapturedUtc;
                HasSample = true;
            }
            if (data.Login != "LoggedIn" || data.State != "Lobby") LobbySince = null;
            else if (LobbySince == null || Scene != data.Scene) LobbySince = FrameAt;
            Login = data.Login;
            Error = data.ErrorCode;
            Scene = data.Scene;
            Mode = data.Mode;
            State = data.State;
            Rating = data.Rating;
            Ranks = data.Ranks;
            Progress = data.Login == "LoggedIn" && XpCheckpoint.Valid(data.Progress) ? data.Progress : null;
            EventTrack = data.Login == "LoggedIn" && data.EventTrack?.ValidAt(now) == true ? data.EventTrack : null;
            LobbyHeld = data.LobbyHeld && State == "Lobby";
            if (message.Type == "MatchEnd") Matches++;
        }
    }

    internal sealed class ProbeServer : IDisposable
    {
        private readonly TcpListener listener;
        private readonly HSUnitManager manager;
        private readonly HashSet<TcpClient> clients = new HashSet<TcpClient>();
        private readonly object sync = new object();
        private volatile bool stopping;
        private long connection;
        internal int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);

        // .NET Framework starts the game with handle inheritance enabled. A child
        // retaining a listener or accepted socket can prevent an immediate restart.
        private static void KeepInController(Socket socket)
        {
            const uint HandleFlagInherit = 1;
            if (!SetHandleInformation(socket.Handle, HandleFlagInherit, 0))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }

        internal ProbeServer(HSUnitManager manager, int port)
        {
            this.manager = manager;
            listener = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            try
            {
                KeepInController(listener.Server);
                listener.Start();
            }
            catch
            {
                listener.Stop();
                throw;
            }
            manager.ProbePort = Port;
            Task.Run((Func<Task>)Accept);
        }

        private async Task Accept()
        {
            while (!stopping)
            {
                try
                {
                    var client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    try { KeepInController(client.Client); }
                    catch (System.ComponentModel.Win32Exception ex)
                    {
                        client.Close();
                        Out.ProbeError("无法限制连接句柄继承，已关闭该连接。错误码 " + ex.NativeErrorCode);
                        continue;
                    }
                    lock (sync)
                    {
                        if (stopping || clients.Count >= 64) { client.Close(); continue; }
                        clients.Add(client);
                    }
                    long number = Interlocked.Increment(ref connection);
                    _ = Task.Run(() => Handle(client, number));
                }
                catch (ObjectDisposedException) { break; }
                catch (SocketException) { if (!stopping) await Task.Delay(250).ConfigureAwait(false); }
            }
        }

        private void Handle(TcpClient client, long number)
        {
            GameSession session = null;
            try
            {
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 5000;
                client.NoDelay = true;
                using (var stream = client.GetStream())
                {
                    Message hello = Wire.Read(stream);
                    session = manager.Register(hello, number);
                    if (session == null) return;
                    WriteAck(stream, session, 0);
                    // A silent main thread must remain distinguishable from a closed connection.
                    client.ReceiveTimeout = 210000;
                    while (!stopping)
                    {
                        var message = Wire.Read(stream);
                        if (!manager.AcceptSample(session, number, message)) return;
                        if (message.Type != "Status" || message.RewardSleep.HasValue)
                            WriteAck(stream, session, message.Seq);
                        if (session.PendingStop || session.PendingUpdate) break;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is SocketException || ex is ObjectDisposedException ||
                ex is InvalidDataException || ex is Newtonsoft.Json.JsonException || ex is ArgumentException) { }
            catch (Exception ex) { Out.ProbeError("状态消息处理失败：" + ex.GetType().Name); }
            finally
            {
                client.Close();
                lock (sync) clients.Remove(client);
                if (session != null) manager.Disconnect(session, number, stopping);
            }
        }

        private static void WriteAck(Stream stream, GameSession session, long seq)
        {
            var ack = Message.Create("Ack", session.Id, seq);
            ack.RewardSleep = session.RewardSleep;
            Wire.Write(stream, ack);
        }

        public void Dispose()
        {
            if (stopping) return;
            stopping = true;
            listener.Stop();
            lock (sync)
                foreach (var client in clients) client.Close();
        }
    }

    public partial class HSUnitManager
    {
        internal int ProbePort { get; set; } = Wire.DefaultPort;

        internal GameSession Register(Message hello, long number)
        {
            lock (m_lockHS)
            {
                var unit = m_listHS.FirstOrDefault(u => u.ID == hello.AccountId);
                var s = unit?.Session;
                if (s == null || !s.Authenticate(hello) || s.Connection >= number || s.PendingStop || s.PendingUpdate) return null;
                if (s.Connection != 0) unit.LastXPUpdateTime = DateTime.MaxValue;
                s.Connection = number;
                s.RewardSleep = unit.RewardSleep && unit.Enable;
                s.Online = true;
                s.HasSample = false;
                s.LobbySince = null;
                return s;
            }
        }

        internal bool AcceptSample(GameSession s, long number, Message m)
        {
            var data = m.Data;
            if (m.SessionId != s.Id || m.Seq <= 0 || data == null || data.FrameCount < 0 ||
                (m.Type != "Login" && m.Type != "Status" && m.Type != "XpGain" && m.Type != "MatchEnd" && m.Type != "Error") ||
                data.ErrorCode?.Length > 100 || data.Login?.Length > 32 || data.State?.Length > 32 ||
                data.Scene?.Length > 80 || data.Mode?.Length > 80 || data.Ranks?.Valid() == false) return false;
            lock (m_lockHS)
            {
                var unit = m_listHS.FirstOrDefault(u => ReferenceEquals(u.Session, s));
                if (unit == null || !s.Online || s.Connection != number) return false;
                s.RewardSleep = unit.RewardSleep && unit.Enable;
                if (m.Seq <= s.Sequence) return true; // ACK lost, already accepted.
                if (s.PendingStop || s.PendingUpdate) return false;
                if (data.Login == "Failed" && (string.IsNullOrWhiteSpace(data.ErrorCode) || data.ErrorCode == "ERROR_OK"))
                    data.Login = "Unknown";
                string previous = s.Login;
                bool newFrame = data.FrameCount > s.Frame;
                s.Observe(m, DateTime.UtcNow);
                bool save = false;
                if (m.Type == "Login" && data.Login == "Failed")
                {
                    if (data.ErrorCode == Wire.Suspended)
                    {
                        // A permanent manual disable must never be turned into a timed auto-enable.
                        if (unit.Enable || unit.Pause == PauseKind.Manual) BeginPause(unit, PauseKind.Suspended, 24);
                        s.PendingStop = true;
                    }
                    else if (data.ErrorCode == Wire.BadVersion)
                    {
                        Out.ProbeInfo($"[{unit.ID}] 游戏报告版本不匹配。");
                        s.PendingUpdate = true;
                    }
                    else
                    {
                        Out.ProbeError($"[{unit.ID}] 登录失败，关闭本次进程。");
                        s.PendingStop = true;
                    }
                    save = true;
                }
                else if (data.Login == "LoggedIn")
                {
                    if (previous != data.Login) Out.ProbeInfo($"[{unit.ID}] 炉石登录成功。");
                    if (unit.Enable && XpCheckpoint.Valid(data.Progress))
                    {
                        var now = data.CapturedUtc == default(DateTime) || data.CapturedUtc > DateTime.UtcNow ?
                            DateTime.Now : data.CapturedUtc.ToLocalTime();
                        save = XpCheckpoint.Apply(unit, s.Id, data.Progress, data.Gain, now);
                        var point = unit.DailyStats.Checkpoint;
                        if (point.TrackId == data.Progress.TrackId && point.TotalXp == data.Progress.TotalXp &&
                            point.GainSeq == data.Progress.LastGainSeq && unit.Tasks.GetTasks().Count != 0 && s.Fresh(DateTime.UtcNow))
                        {
                            unit.VerifiedOn = now.Date;
                            if (newFrame) save |= unit.Rewards.Observe(data, s.FrameAt);
                            unit.VerifiedRanks = data.Ranks;
                            if (data.Ranks?.Mercenary != null) unit.MercPvpRate = data.Ranks.Mercenary.Value;
                            var rank = HSUnit.RankFor(data.Ranks, unit.Tasks.GetScheduledTask().Mode);
                            if (rank?.Name != null) unit.ClassicRate = rank.Name;
                        }
                    }
                    if (m.Type == "MatchEnd") Out.ProbeInfo($"[{unit.ID}] 对局结束。");
                }
                else if (previous == "LoggedIn") unit.LastXPUpdateTime = DateTime.MaxValue;
                if (save || m.Type == "XpGain") SaveConfig();
                s.Sequence = m.Seq;
                return true;
            }
        }

        internal void Disconnect(GameSession session, long number, bool stopping)
        {
            lock (m_lockHS)
            {
                if (session.Connection != number) return;
                session.Online = false;
                var unit = m_listHS.FirstOrDefault(u => ReferenceEquals(u.Session, session));
                if (unit == null || stopping) return;
                unit.LastXPUpdateTime = DateTime.MaxValue;
                if (session.PendingStop) unit.KillHS();
                else if (session.PendingUpdate) InterruptBeforeUpdate();
            }
        }
    }
}
