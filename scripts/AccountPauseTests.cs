using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Reflection;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Xml;
using Blizzard.GameService.SDK.Client.Integration;
using HSCentric;
using HSCentric.Const;

namespace HSCentric.Probe.Tests;

// Invoke only through test-account-pause.ps1 with an isolated, empty configuration.
internal static class AccountPauseTests
{
    static readonly string Root = Path.GetFullPath("game");
    static readonly string Config = AppDomain.CurrentDomain.SetupInformation.ConfigurationFile;
    static int updateRequests;
    static void Check(bool value, string name)
    {
        if (!value) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    static HSUnit Account(string id, int port, bool enable)
    {
        var unit = new HSUnit { ID = id, Enable = enable, HSPath = Path.Combine(Root, "Hearthstone.exe"),
            HBPath = "", HSModPort = port, Token = "synthetic" };
        var task = new TaskUnit { Mode = TASK_MODE.酒馆, StartTime = DateTime.Today, StopTime = DateTime.Today.AddDays(1).AddSeconds(-1),
            MercTeamNumTotal = 6, TeamName = "Test", StrategyName = "Test", Map = "" };
        unit.Tasks = new TaskManager(unit, new List<TaskUnit> { task }, task, false);
        return unit;
    }

    static PauseKind Kind(HSUnit u) => u.Pause;
    static DateTime? Until(HSUnit u) => u.PauseUntilUtc;

    static Message Attach(HSUnit u, int port)
    {
        var child = new ProcessStartInfo { UseShellExecute = false };
        u.Session = new GameSession(child, u.ID, port) { Pid = 4242 + u.HSModPort };
        var hello = Message.Create("Register", child.EnvironmentVariables[Wire.SessionEnv]);
        hello.Pid = u.Session.Pid;
        hello.AccountId = child.EnvironmentVariables[Wire.IdEnv];
        hello.Credential = child.EnvironmentVariables[Wire.KeyEnv];
        return hello;
    }

    static TcpClient Connect(int port)
    {
        var socket = new TcpClient { NoDelay = true, ReceiveTimeout = 4000, SendTimeout = 4000 };
        socket.Connect(IPAddress.Loopback, port);
        return socket;
    }

    static void ReceiveAck(NetworkStream stream, Message m)
    {
        var reply = Wire.Read(stream);
        if (reply.Type != "Ack" || reply.SessionId != m.SessionId || reply.Seq != m.Seq)
            throw new InvalidDataException("Wrong ACK");
    }

    static void Exchange(NetworkStream stream, Message m)
    {
        Wire.Write(stream, m);
        ReceiveAck(stream, m);
    }

    static bool Rejected(int port, Message hello)
    {
        using (var client = Connect(port))
        {
            var stream = client.GetStream();
            Wire.Write(stream, hello);
            try { return stream.ReadByte() < 0; }
            catch (IOException e) { return (e.InnerException as SocketException)?.SocketErrorCode == SocketError.ConnectionReset; }
        }
    }

    static Sample Status(long frame, int total, int quest = 0) => new Sample {
        FrameCount = frame, State = "InGame", Scene = "GAMEPLAY", Login = "LoggedIn",
        Progress = new Progress { TrackId = 41, Level = 2, Xp = total - 100, TotalXp = total,
            SessionXp = new Sources { Quest = quest }, LastGainSeq = quest > 0 ? 1 : 0 }
    };

    // Exercise the shipped DLL's reduced Json.NET settings against the actual controller codec.
    static void TestProbeCodec()
    {
        var probe = Assembly.LoadFrom("HSCentric.Probe.dll");
        var wire = probe.GetType("HSCentric.Probe.Wire", true);
        var type = probe.GetType("HSCentric.Probe.Message", true);
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        var sample = Status(8, 200, 50);
        sample.CapturedUtc = DateTime.UtcNow;
        sample.Ranks = new Rankings { Standard = new Rank { Name = "测试", Legend = false } };
        var message = Message.Create("XpGain", "codec", 7, sample);
        var dto = Newtonsoft.Json.JsonConvert.DeserializeObject(Newtonsoft.Json.JsonConvert.SerializeObject(message), type);
        using (var bytes = new MemoryStream())
        {
            wire.GetMethod("Write", flags).Invoke(null, new object[] { bytes, dto });
            bytes.Position = 0;
            var actual = Wire.Read(bytes);
            Check(actual.Seq == 7 && actual.Data.CapturedUtc == sample.CapturedUtc && actual.Data.Progress.SessionXp.Quest == 50 &&
                actual.Data.Ranks.Standard.Name == "测试", "shipped probe sends XP, timestamp and ranks to controller");
            bytes.SetLength(0);
            Wire.Write(bytes, Message.Create("Ack", "codec", 7));
            bytes.Position = 0;
            var ack = wire.GetMethod("Read", flags).Invoke(null, new object[] { bytes });
            Check((long)type.GetProperty("Seq").GetValue(ack) == 7 && (string)type.GetProperty("SessionId").GetValue(ack) == "codec" &&
                (string)type.GetProperty("Type").GetValue(ack) == "Ack", "shipped probe accepts controller ACK");
        }
    }

    static void TestListenerOwnership()
    {
        // Use the same non-shell launch mode as Hearthstone. Keeping a child alive
        // must not keep an exited controller's listening socket alive.
        var manager = new HSUnitManager();
        var unit = Account("listener-test", 57650, false);
        manager.Add(unit);
        using (var listener = new ProbeServer(manager, 0))
        using (var connected = Connect(listener.Port))
        {
            int port = listener.Port;
            Exchange(connected.GetStream(), Attach(unit, port));
            var info = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, "wait-for-parent")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true
            };
            using (var child = Process.Start(info))
            {
                try
                {
                    listener.Dispose();
                    using (var replacement = new ProbeServer(manager, port))
                        Check(!child.HasExited && replacement.Port == port, "child cannot keep the controller listener open");
                }
                finally
                {
                    child.StandardInput.Close();
                    if (!child.WaitForExit(5000)) throw new TimeoutException("Test child did not exit");
                }
            }
        }
    }

    static void TestRetry()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using (var transport = new ProbeClient(port, "test", 99, "launch", "key"))
            {
                transport.Publish("XpGain", Status(5, 150, 50));
                for (int pass = 0; pass < 2; pass++)
                {
                    if (!SpinWait.SpinUntil(() => listener.Pending(), 5500)) throw new Exception("No registration");
                    using (var socket = listener.AcceptTcpClient())
                    {
                        socket.ReceiveTimeout = 3000;
                        var stream = socket.GetStream();
                        var hello = Wire.Read(stream);
                        Check(hello.Type == "Register" && hello.Seq == 0 && hello.AccountId == "test" && hello.Pid == 99,
                            "registration on connection " + (pass + 1));
                        Wire.Write(stream, Message.Create("Ack", hello.SessionId));
                        var gain = Wire.Read(stream);
                        Check(gain.Type == "XpGain" && gain.Seq == 1 && gain.SessionId == "launch" && gain.Credential == null,
                            "reliable event keeps its sequence, no key in payload, attempt " + (pass + 1));
                        if (pass == 0) continue; // close without ACK
                        Wire.Write(stream, Message.Create("Ack", hello.SessionId, gain.Seq));
                        transport.Publish("Status", Status(6, 150, 50));
                        Check(Wire.Read(stream).Type == "Status" && transport.TakeRefreshRequest(),
                            "ACK unblocks queue and reconnect requests a fresh status");
                    }
                }
            }
        }
        finally { listener.Stop(); }
    }

    static void TestLogonErrors()
    {
        var signature = new[] { typeof(BnetFeature), typeof(BnetFeatureEvent), typeof(BattleNetErrors), typeof(int) };
        Check(typeof(BattleNetCSharp).GetMethod(nameof(BattleNetCSharp.EnqueueErrorInfo), signature) != null,
            "SDK exposes the observed four-argument error queue method");
        const BattleNetErrors suspended = (BattleNetErrors)53;
        Check(LoginObservation.IsLogonSuspension(BnetFeature.Auth, BnetFeatureEvent.Auth_Logon, suspended),
            "Auth / Auth_Logon / 53 identifies a suspended game account");
        Check(!LoginObservation.IsLogonSuspension(BnetFeature.Friends, BnetFeatureEvent.Auth_Logon, suspended) &&
            !LoginObservation.IsLogonSuspension(BnetFeature.Auth, BnetFeatureEvent.Auth_OnFinish, suspended) &&
            !LoginObservation.IsLogonSuspension(BnetFeature.Auth, BnetFeatureEvent.Auth_Logon, BattleNetErrors.ERROR_TIMED_OUT) &&
            !LoginObservation.IsLogonSuspension(BnetFeature.Auth, BnetFeatureEvent.Auth_Logon, BattleNetErrors.ERROR_OK),
            "the early observer ignores unrelated features, events, timeouts and success");
        var login = new LoginObservation();
        Check(login.Failure(BattleNetErrors.ERROR_OK, 1) == null && !login.Failed, "success leaves login observation active");
        int emitted = 0;
        System.Threading.Tasks.Parallel.For(0, 64, i => {
            if (login.Failure(suspended, i) != null) Interlocked.Increment(ref emitted);
        });
        Check(login.Failed && emitted == 1 && login.Failure(BattleNetErrors.ERROR_DENIED, 65) == null,
            "concurrent SDK and Network callbacks produce one terminal failure");
    }

    static void Detect(HSUnitManager manager)
    {
        Check(manager.GetHSUnits().Count == 0, "empty isolated config");
        var login = new LoginObservation();
        Check(login.Read(false, false) == "LoggingIn", "no login proof while startup is pending");
        login.Completed();
        Check(login.Read(false, false) == "LoggedIn", "login completed before optional startup UI");
        login.Disconnected();
        Check(login.Read(true, true) == "Disconnected", "disconnect invalidates stale success");
        login.Started();
        Check(login.Read(false, false) == "LoggingIn" && login.Read(true, false) == "LoggedIn",
            "new login clears old proof and accepts authenticated network before full UI");
        TestLogonErrors();
        TestListenerOwnership();
        TestProbeCodec();
        TestRetry();
        var owner = Account("owner", 57600, true);
        var other = Account("other", 57601, true);
        var off = Account("off", 57602, false);
        foreach (var unit in new[] { owner, other, off }) manager.Add(unit);
        using (var server = new ProbeServer(manager, 0))
        {
            int port = server.Port;
            var hello = Attach(owner, port);
            var otherHello = Attach(other, port);
            string key = hello.Credential;
            hello.Credential = "wrong";
            Check(Rejected(port, hello), "wrong launch key rejected");
            hello.Credential = key;
            hello.Pid++;
            Check(Rejected(port, hello), "wrong PID rejected");
            hello.Pid--;
            hello.AccountId = other.ID;
            Check(Rejected(port, hello), "another account cannot claim a session");
            hello.AccountId = owner.ID;
            hello.Version++;
            Check(Rejected(port, hello), "incompatible protocol rejected");
            hello.Version--;
            using (var bad = Connect(port))
            {
                var stream = bad.GetStream();
                stream.Write(new byte[] { 0, 1, 0, 1 }, 0, 4);
                Check(stream.ReadByte() < 0, "oversized message rejected before body read");
            }
            bool Wait(Func<bool> condition) => SpinWait.SpinUntil(() => manager.Access(units => condition()), 5000);
            using (var transport = new ProbeClient(port, other.ID, otherHello.Pid, otherHello.SessionId, otherHello.Credential))
            using (var first = Connect(port))
            {
                var stream = first.GetStream();
                Exchange(stream, hello);
                var s = owner.Session;
                var delayed = Status(1, 100);
                delayed.CapturedUtc = DateTime.UtcNow.AddSeconds(-20);
                Exchange(stream, Message.Create("Login", s.Id, 1, delayed));
                Check(!s.Fresh(DateTime.UtcNow), "replaying an old frame does not restore fresh status");
                transport.Publish("Login", Status(1, 200));
                transport.Publish("Status", Status(2, 280, 80));
                Wire.Write(stream, Message.Create("Status", s.Id, 2, Status(2, 175)));
                Check(Wait(() => owner.TotalGaintXP == 75 && other.TotalGaintXP_Quest == 80), "two real connections on one port remain isolated");
                Check(!transport.RewardSleep, "legacy accounts do not hold matches");
                manager.Access(list => other.RewardSleep = true);
                var eventUpdate = Status(3, 280, 80);
                eventUpdate.Progress.MaxLevel = 400;
                eventUpdate.EventTrack = new EventTrack { State = "Active", Name = "事件", EventId = 80, TrackId = 192,
                    StartUtc = DateTime.UtcNow.AddDays(-1), EndUtc = DateTime.UtcNow.AddDays(2),
                    Level = 4, MaxLevel = 5, Xp = 1000, XpRequired = 1600 };
                transport.Publish("Status", eventUpdate);
                Check(Wait(() => transport.RewardSleep && other.Rewards.Event?.Level == 4 && !owner.RewardSleep &&
                    owner.Rewards.Event == null && other.TotalGaintXP_Quest == 80), "opt-in ACK and event progress isolated from global stats");
                manager.Access(list => other.RewardSleep = false);
                transport.Publish("Status", Status(4, 280, 80));
                Check(Wait(() => !transport.RewardSleep && other.Rewards.Event?.Level == 4), "disable updates live probe, missing samples preserve progress");
                Check(owner.HistoricalStats.UnknownXp == 75 && owner.HistoricalStats.BattleXp == 0, "unattributed gain is unknown");
                var gain = Message.Create("XpGain", s.Id, 3, Status(3, 175, 75));
                gain.Data.Gain = new Gain { Source = "Quest", Amount = 75, EndTotal = 175 };
                Exchange(stream, gain);
                Exchange(stream, gain);
                Check(owner.TotalGaintXP == 75 && owner.TotalGaintXP_Quest == 75 && owner.HistoricalStats.UnknownXp == 0, "late and duplicate XP event");
                Check(s.Label(DateTime.UtcNow) == "对局中" && s.Label(s.FrameAt.AddSeconds(16)) == "未知" &&
                    s.Label(s.FrameAt.AddSeconds(61)) == "疑似卡死", "main-thread freshness thresholds");
                long oldConnection = s.Connection;
                using (var second = Connect(port))
                {
                    var next = second.GetStream();
                    Exchange(next, hello);
                    Check(!s.Fresh(DateTime.UtcNow) && !manager.AcceptSample(s, oldConnection,
                        Message.Create("Login", s.Id, 4, new Sample { Login = "Failed", ErrorCode = Wire.Suspended })),
                        "reconnect needs a fresh sample and fences the old connection");
                    Exchange(next, gain);
                    var match = Message.Create("MatchEnd", s.Id, 4, Status(4, 175, 75));
                    Exchange(next, match);
                    Exchange(next, match);
                    Check(s.Matches == 1 && owner.TotalGaintXP == 75, "replay after reconnect and match deduplication");
                    Exchange(next, Message.Create("Login", s.Id, 5, new Sample { FrameCount = 5, Login = "Failed" }));
                    Check(owner.Enable && s.Label(DateTime.UtcNow) == "未知", "missing evidence never triggers a pause");
                }
                Check(Wait(() => !s.Online) && s.Label(DateTime.UtcNow) == "未知", "closed connection clears live state immediately");
            }

            void Failure(string error)
            {
                var start = Attach(owner, port);
                using (var socket = Connect(port))
                {
                    var stream = socket.GetStream();
                    Exchange(stream, start);
                    Exchange(stream, Message.Create("Login", start.SessionId, 1, new Sample {
                        FrameCount = 1, Login = "Failed", ErrorCode = error
                    }));
                }
                if (!Wait(() => owner.Session == null)) throw new Exception("Failed session was not closed");
            }
            for (int i = 1; i <= 3; ++i)
            {
                Failure(i == 1 ? "ERROR_GAME_ACCOUNT_SUSPENDED_OTHER" : "ERROR_LOGON_FAILED");
                Check(owner.Enable && Kind(owner) == PauseKind.None, "generic failure " + i + " only closes the attempt");
            }
            var before = DateTime.UtcNow;
            var launch = Attach(owner, port);
            using (var transport = new ProbeClient(port, owner.ID, launch.Pid, launch.SessionId, launch.Credential))
            {
                transport.Publish("Status", new Sample { FrameCount = 10, Login = "LoggingIn" });
                Check(Wait(() => owner.Session?.Label(DateTime.UtcNow) == "登录中"), "pending login has a live heartbeat");
                var failure = new LoginObservation().Failure((BattleNetErrors)53, 11);
                Check(failure.Login == "Failed" && failure.ErrorCode == Wire.Suspended && failure.FrameCount == 11,
                    "the probe encodes the SDK suspension as an explicit Login failure");
                transport.Publish("Login", failure);
                Check(Wait(() => owner.Session == null), "suspension ends the live session without a Network callback");
            }
            var due = Until(owner);
            Check(!owner.Enable && Kind(owner) == PauseKind.Suspended && due >= before.AddHours(24) &&
                due <= DateTime.UtcNow.AddHours(24), "first exact suspension pauses for 24 hours");
            Check(Rejected(port, hello) && due == Until(owner) && other.Enable && Kind(other) == PauseKind.None,
                "stale launch cannot extend pause or affect another account");
            Check(updateRequests == 0, "neither ordinary failures nor suspensions request an update");
            var version = Attach(other, port);
            using (var socket = Connect(port))
            {
                Exchange(socket.GetStream(), version);
                Exchange(socket.GetStream(), Message.Create("Login", version.SessionId, 1, new Sample {
                    FrameCount = 1, Login = "Failed", ErrorCode = Wire.BadVersion
                }));
            }
            Check(Wait(() => updateRequests == 1) && other.Enable && other.Pause == PauseKind.None,
                "an explicit version error invokes only the simulated update callback");
            manager.RecoverAfterUpdated();
            manager.SetPause(0, 8);
            manager.SetPause(1, 8);
            Check(due == Until(owner) && Kind(other) == PauseKind.Manual, "manual pause cannot shorten a confirmed suspension");
            manager.Release();
            Check(!File.ReadAllText(Config).Contains(key), "launch key is not persisted");
            File.WriteAllText("deadline.txt", due.Value.ToString("O"));
        }
    }

    static void Restart(HSUnitManager manager)
    {
        var units = manager.GetHSUnits();
        Check(!units[1].RewardSleep && units[1].Rewards.Event?.TrackId == 192 && units[1].Rewards.Event.Xp == 1000 &&
            units[1].Rewards.Event.StartUtc.Kind == DateTimeKind.Utc, "event levels and dates survive XML restart");
        Check(Kind(units[0]) == PauseKind.Suspended && Until(units[0]).Value.ToString("O") == File.ReadAllText("deadline.txt") &&
            Kind(units[1]) == PauseKind.Manual && Until(units[1]) > DateTime.UtcNow.AddHours(7) &&
            !units[2].Enable && Kind(units[2]) == PauseKind.None, "restart preserves both deadlines and leaves ordinary disabled accounts alone");
        Check(units[0].DailyStats.Checkpoint.TotalXp == 175 && units[0].TotalGaintXP_Quest == 75 &&
            units[1].DailyStats.Checkpoint.TotalXp == 280 && units[1].TotalGaintXP_Quest == 80, "XP checkpoints survive process restart");
        File.Copy(Config, "paused.config");
        var doc = new XmlDocument();
        doc.Load(Config);
        var rows = doc.SelectNodes("/configuration/userinfo/HSUnit/add").Cast<XmlElement>().ToList();
        rows[0].SetAttribute("pause_until_utc", DateTime.UtcNow.AddSeconds(-1).ToString("O"));
        rows[1].SetAttribute("pause_until_utc", DateTime.UtcNow.AddSeconds(3).ToString("O"));
        doc.Save(Config);
    }

    static void Expiry(HSUnitManager manager)
    {
        var units = manager.GetHSUnits();
        Check(units[0].Enable && Until(units[0]) == null && !units[1].Enable, "expired suspension resumes on startup");
        Check(SpinWait.SpinUntil(() => manager.GetHSUnits()[1].Enable, 8000), "manual timer resumes without restarting");
        units = manager.GetHSUnits();
        Check(Kind(units[1]) == PauseKind.None && !units[2].Enable, "timer only clears its own pause");
    }

    static int Main(string[] args)
    {
        try
        {
            if (args.Single() == "wait-for-parent") { Console.ReadLine(); return 0; }
            var manager = new HSUnitManager();
            manager.Init(() => Interlocked.Increment(ref updateRequests), false);
            switch (args.Single())
            {
                case "detect": Detect(manager); break;
                case "restart": Restart(manager); break;
                case "expiry": Expiry(manager); break;
                default: throw new ArgumentException();
            }
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
