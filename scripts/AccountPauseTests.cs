using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Xml;
using HSCentric;
using HSCentric.Const;

// Invoke only through test-account-pause.ps1 with an isolated, empty configuration.
internal static class AccountPauseTests
{
    const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    static readonly PropertyInfo Session = typeof(HSUnit).GetProperty("LogSession", Hidden);
    static readonly string Root = Path.GetFullPath("game");
    static readonly string Config = AppDomain.CurrentDomain.SetupInformation.ConfigurationFile;
    const string Error = "E 00:12:45.3111776 [] Battle.net logon failed with error ERROR_GAME_ACCOUNT_SUSPENDED (source)\n";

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

    static void SetPath(HSUnit u, string path)
    {
        var dir = Directory.CreateDirectory(Path.Combine(Root, "BepInEx", "config", u.ID));
        File.WriteAllText(Path.Combine(dir.FullName, "HsMod.cfg"), "[开发]\n炉石日志 = " + path + "\n");
    }

    static PauseKind Kind(HSUnit u) => (PauseKind)typeof(HSUnit).GetProperty("Pause", Hidden).GetValue(u);
    static DateTime? Until(HSUnit u) => (DateTime?)typeof(HSUnit).GetProperty("PauseUntilUtc", Hidden).GetValue(u);
    static void Detect(HSUnitManager manager)
    {
        Check(manager.GetHSUnits().Count == 0, "empty isolated config");
        var owner = Account("owner", 57600, true);
        var other = Account("other", 57601, false);
        var off = Account("off", 57602, false);
        var all = new[] { owner, other, off };
        foreach (var unit in all) manager.Add(unit);
        var launch = DateTime.UtcNow.AddSeconds(-5);
        var dir = Directory.CreateDirectory(Path.Combine(Root, "Logs", launch.ToLocalTime().ToString("'Hearthstone_'yyyy_MM_dd_HH_mm_ss"))).FullName;
        var path = dir.Replace(@"\Logs\", @"/Hearthstone_Data/../Logs\");
        var log = Path.Combine(dir, "BattleNet.log");
        object NewSession(string previous = null) => Activator.CreateInstance(Session.PropertyType, Hidden, null,
            new object[] { owner.HSPath, previous, launch }, null);
        bool Match(object s) => (bool)Session.PropertyType.GetMethod("HasSuspension", Hidden).Invoke(s, new object[] { owner, all });
        var session = NewSession();
        Check(!Match(session), "missing assignment");
        SetPath(owner, path);
        Check(!Match(session), "missing BattleNet.log");
        File.WriteAllText(log, "Auth, Auth_Logon, 53\nERROR_GAME_ACCOUNT_SUSPENDED_OTHER\n");
        Check(!Match(session), "numeric status and longer symbols ignored");
        File.AppendAllText(log, Error);
        Check(Match(session), "append detected in a fresh per-account directory");
        Check(!Match(NewSession(dir)), "previous launch ignored even with a different path spelling");
        SetPath(other, dir.ToUpperInvariant());
        var shared = NewSession();
        Check(!Match(shared), "multiple accounts claim the same directory");
        SetPath(other, "");
        Check(!Match(shared), "shared log remains ambiguous after a config rewrite");
        var stale = Directory.CreateDirectory(Path.Combine(Root, "Logs", "Hearthstone_2001_01_01_00_00_00")).FullName;
        File.WriteAllText(Path.Combine(stale, "BattleNet.log"), Error);
        SetPath(owner, stale);
        Check(!Match(NewSession()), "stale directory with freshly written file ignored");
        SetPath(owner, path);
        File.WriteAllText(Path.Combine(dir, "Hearthstone.log"), "无法通过暴雪战网服务进行登录。请等待几分钟并再次尝试。\n");
        for (int i = 1; i <= 3; ++i)
        {
            var field = typeof(HSUnit).GetField("m_hsLogFileDir", Hidden);
            field.SetValue(owner, dir);
            manager.CheckLog();
            Check(owner.Enable && Kind(owner) == PauseKind.None && (string)field.GetValue(owner) == "",
                "generic failure " + i + " closes only this attempt without a confirmed session");
        }
        Session.SetValue(owner, NewSession());
        var before = DateTime.UtcNow;
        // With no running PID, the normal scheduler must check the last log before it can relaunch.
        manager.Check();
        var due = Until(owner);
        Check(!owner.Enable && Kind(owner) == PauseKind.Suspended && due >= before.AddHours(24) &&
            due <= DateTime.UtcNow.AddHours(24) && Session.GetValue(owner) == null, "first confirmed error pauses exactly the owner for 24h");
        manager.CheckLog();
        Check(due == Until(owner) && Kind(other) == PauseKind.None, "repeat scan cannot extend the pause or affect another account");
        var pause = typeof(HSUnitManager).GetMethod("SetPause", Hidden, null, new[] { typeof(int), typeof(int) }, null);
        pause.Invoke(manager, new object[] { 0, 8 });
        pause.Invoke(manager, new object[] { 1, 8 });
        Check(due == Until(owner) && Kind(other) == PauseKind.Manual, "manual pause cannot shorten a confirmed suspension");
        manager.Release();
        File.WriteAllText("deadline.txt", due.Value.ToString("O"));
    }

    static void Restart(HSUnitManager manager)
    {
        var units = manager.GetHSUnits();
        Check(Kind(units[0]) == PauseKind.Suspended && Until(units[0]).Value.ToString("O") == File.ReadAllText("deadline.txt") &&
            Kind(units[1]) == PauseKind.Manual && Until(units[1]) > DateTime.UtcNow.AddHours(7) &&
            !units[2].Enable && Kind(units[2]) == PauseKind.None, "restart preserves both deadlines and leaves ordinary disabled accounts alone");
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
            var manager = new HSUnitManager();
            manager.Init(null, false);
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
