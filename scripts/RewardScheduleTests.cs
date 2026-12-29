using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HSCentric;
using HSCentric.Probe;

internal static class RewardScheduleTests
{
    private static readonly DateTime Day = new DateTime(2026, 12, 29, 2, 0, 0, DateTimeKind.Utc);
    private static int checks;
    private static void Check(bool value, string what)
    {
        if (!value) throw new Exception(what);
        checks++;
    }

    private static EventTrack Current(int level) => new EventTrack {
        State = "Active", TrackId = 192, EventId = 82, Name = "测试活动", Level = level, MaxLevel = 5,
        StartUtc = Day.AddDays(-6), EndUtc = Day.AddHours(16)
    };

    private static RewardCalendar.Snapshot Calendar()
    {
        const string index = @"<a href=""https://hs.blizzard.cn/news/12345678/index.html"" class=""article-item"">
            <div class=""title"">37.2补丁说明</div><div data-time=""2026-11-24""></div></a>";
        var articles = RewardCalendar.Index(index, Day);
        Check(articles.Length == 1 && articles[0].Day.Month == 11, "news index");
        const string body = @"<h3>酒馆战棋奖励路线</h3>活动任务12月23日至30日
            <h3>登录奖励活动</h3>完成活动任务12月23日至30日
            <h3>其他活动</h3>12月23日至30日
            <h4>冬幕节活动</h4><img alt=""HS_InBlog_Event_WinterVeilOfferings_760x435_SW01.png"">
            <p>从12月23日至30日，完成活动任务赢取奖励</p>
            <h4>新年活动</h4>从12月30日至1月13日，完成活动任务获取活动经验
            <h4>过期活动</h4>从12月1日至22日，完成活动任务
            <h4>过去的奖励活动</h4><img alt=""HS_Event_Past_760x435.png"">12月2日至12月9日，赢得以下奖励
            <h4>未确认的奖励活动</h4><img alt=""HS_Event_Extra_760x435.png"">1月10日至1月14日，赢得以下奖励
            <h4>日期错误活动</h4>从12月32日至1月6日，完成活动任务
            <h4>仅社区确认活动</h4><img alt=""HS_InBlog_Event_DarkTwilight_760x435_SW01.png"">
            <p>从1月14日至2月1日</p>";
        var pages = new Dictionary<string, string> { { "12345678", body } };
        var result = RewardCalendar.Parse(articles, pages, "", Day);
        Check(result.Tracks.Length == 2 && result.Tracks[0].Name == "冬幕节活动", "only official quest events");
        Check(result.History.Length == 1 && result.History[0].Name == "过去的奖励活动" &&
            result.History[0].NewsId == "12345678", "ended award art is display only");
        Check(!new RewardCalendar.Snapshot { Cached = true, UpdatedUtc = Day, Tracks = result.Tracks }.Fresh(Day),
            "cold calendar cache is never a wake signal");
        var later = RewardCalendar.Parse(articles, pages, "", Day.AddDays(3));
        Check(later.Tracks.Length == 1 && later.History.Any(e => e.Name == "冬幕节活动") &&
            later.History.All(e => e.EndUtc <= Day.AddDays(3)), "completed event moves into history without activating anything");
        var next = result.Tracks[1];
        Check(next.StartUtc == Day.AddDays(1).AddHours(2) && next.EndUtc.Year == 2027 && next.EndUtc.Month == 1,
            "Beijing midday, omitted month and cross-year range");
        var verified = RewardCalendar.Parse(articles, pages, @"<a href=""/wiki/Event_Track/Dark_Twilight"">", Day);
        Check(verified.Tracks.Length == 3 && verified.WikiAvailable, "wiki corroborates official event artwork");
        var release = new RewardCalendar.Article { Title = "“测试”扩展包现已上线！", Day = Day.Date, Id = "23456" };
        var refresh = new RewardCalendar.Article { Title = "“测试”奖励路线更新", Day = Day.Date.AddDays(-4), Id = "34567" };
        Check(RewardCalendar.Parse(new[] { refresh }, pages, "", Day).SeasonUtc == default(DateTime), "preview alone cannot reset main");
        Check(RewardCalendar.Parse(new[] { release, refresh }, pages, "", Day).SeasonUtc == Day.AddHours(2), "matching expansion release resets main");
        return result;
    }

    private static void Refresh(RewardCalendar.Snapshot snapshot)
    {
        int fetches = 0;
        var first = new TaskCompletionSource<RewardCalendar.Snapshot>();
        using (var calendar = new RewardCalendar(token =>
            Interlocked.Increment(ref fetches) == 1 ? first.Task : Task.FromException<RewardCalendar.Snapshot>(new IOException())))
        {
            bool Idle()
            {
                calendar.ReadStatus(out bool busy, out _);
                return !busy;
            }
            calendar.RefreshIfDue(Day);
            calendar.RefreshIfDue(Day.AddSeconds(1), force: true);
            calendar.ReadStatus(out bool refreshing, out DateTime next);
            Check(refreshing && next == Day.AddHours(6), "concurrent manual refresh joins the existing request");
            first.SetResult(snapshot);
            Check(SpinWait.SpinUntil(Idle, 5000) && fetches == 1 && calendar.Current.Fresh(Day),
                "one successful worker publishes a fresh snapshot");
            calendar.RefreshIfDue(Day.AddMinutes(1));
            Check(Idle() && fetches == 1, "automatic polling honors the schedule");
            calendar.RefreshIfDue(Day.AddMinutes(2), force: true);
            Check(SpinWait.SpinUntil(Idle, 5000) && fetches == 2 && calendar.Current.Error != null &&
                !calendar.Current.Fresh(Day) && calendar.Current.Tracks.Length == 2 && calendar.Current.History.Length == 1,
                "forced update bypasses interval, failure only keeps display data");
        }
        using (var restarted = new RewardCalendar())
        {
            Check(!restarted.Current.Fresh(Day) && restarted.Current.Tracks.Length == 2 &&
                restarted.Current.Sources["12345678"] == "37.2补丁说明", "restart displays disk cache but never wakes from it");
        }
    }

    private static void Unconfirmed(RewardCalendar.Snapshot cal)
    {
        var unit = new HSUnit { Enable = true, RewardSleep = true, XP = new RewardXP { Level = 26, ProgressXP = 415 } };
        var history = unit.Rewards;
        history.LastWakeUtc = Day;
        void Normal(string reason)
        {
            var decision = history.Decide(unit, cal, Day);
            Check(decision.Allowed && !decision.Consume && decision.Reason.Contains("未确认"), reason);
        }
        Normal("legacy 26 + 415 without checkpoint follows normal hours");
        history.Event = Current(5);
        Normal("completed event cannot put an unknown global track to sleep");
        history.LastWakeUtc = Day.AddDays(-14);
        history.Event = null;
        Normal("unconfirmed level does not spend a public wake");
        history.Next = Current(1);
        Normal("unconfirmed level does not spend a game calendar wake");
        history.Next = null;
        unit.XP.Level = 400;
        Normal("displayed 400 alone does not confirm the cap");
        unit.DailyStats.Checkpoint = new XpCheckpoint { TrackId = 188, Counted = new Sources() };
        history.LastWakeUtc = Day;
        Check(!history.Decide(unit, cal, Day).Allowed, "legacy verified level at cap still sleeps");
        unit.XP.Level = 399;
        Check(history.Decide(unit, cal, Day).Allowed, "legacy verified level below cap follows schedule");
        history.GlobalId = 190;
        history.GlobalMax = 399;
        Normal("different track checkpoint cannot confirm the cap");
        unit.DailyStats.Checkpoint = null;
        history.GlobalMax = 0;
        Normal("missing cap for a new track is unconfirmed");
        history.GlobalMax = 400;
        unit.XP.Level = 0;
        Normal("zero level follows normal hours");
        unit.XP.Level = 401;
        Normal("impossible level above cap follows normal hours");
        Check(!Progress.AtCap(0, 400, 400) && !Progress.AtCap(188, 0, 0) &&
            !Progress.AtCap(188, 400, 450) && Progress.AtCap(188, 450, 450), "live cap check requires a valid track and exact level");
    }

    private static void Run()
    {
        var cal = Calendar();
        Refresh(cal);
        Unconfirmed(cal);
        var a = new HSUnit { Enable = true, XP = new RewardXP { Level = 400 } };
        var h = a.Rewards;
        Check(!a.RewardSleep && h.Decide(a, cal, Day).Allowed, "off by default");
        a.RewardSleep = true;
        Check(h.Decide(a, cal, Day).Allowed, "unverified saved level allows ordinary scheduled work");
        var p = new Progress { TrackId = 188, Level = 400, MaxLevel = 400, XpRequired = 1500, SessionXp = new Sources() };
        var sample = new Sample { Login = "LoggedIn", Progress = p, EventTrack = new EventTrack { State = "None" } };
        h.Observe(sample, Day);
        Check(!h.Decide(a, cal, Day).Allowed, "no event, full main with positive XP cost");
        a.XP.Level = 399;
        Check(h.Decide(a, cal, Day).Allowed, "unfinished global");
        a.XP.Level = 400;
        h.GlobalMax = 450;
        Check(h.Decide(a, cal, Day).Allowed, "dynamic global hard cap");
        sample.EventTrack = new EventTrack { Name = "待选", EventId = 9, State = "Selecting", StartUtc = Day, EndUtc = Day.AddHours(8) };
        h.Observe(sample, Day);
        Check(h.Decide(a, cal, Day).Allowed, "event requires selection");
        sample.EventTrack = Current(4);
        h.Observe(sample, Day);
        Check(h.Decide(a, cal, Day).Allowed, "event incomplete");
        sample.EventTrack = Current(5);
        h.Observe(sample, Day);
        Check(!h.Decide(a, cal, Day).Allowed, "event complete");
        h.Observe(new Sample { EventTrack = Current(4) }, Day.AddSeconds(1));
        h.Observe(new Sample { EventTrack = new EventTrack { State = "None" } }, Day.AddSeconds(2));
        Check(h.Event.Level == 5 && !h.Decide(a, cal, Day).Allowed, "gap or regression preserves completed progress");
        a.Rewards = h = RewardHistory.Load(h.Save());
        Check(!h.Decide(a, cal, Day).Allowed && h.Upcoming(cal, Day).Name == "新年活动", "restart retains completed event");
        Check(h.Current(Day.AddHours(16)) == null, "expired progress hidden");
        var next = cal.Tracks[1].StartUtc;
        Check(!h.Decide(a, cal, next).Allowed, "stale calendar stays asleep");
        cal.UpdatedUtc = next.AddHours(-2);
        Check(!h.Decide(a, cal, next.AddMinutes(-1)).Allowed, "no startup before event");
        cal.Error = "unavailable";
        Check(!h.Decide(a, cal, next).Allowed, "failed update cannot wake from news");
        cal.Error = null;
        var decision = h.Decide(a, cal, next);
        Check(decision.Allowed && decision.Consume, "confirmed new event triggers a real run");
        h.LastWakeUtc = next;
        Check(!RewardHistory.Load(h.Save()).Decide(a, cal, next.AddMinutes(3)).Allowed, "failed first run does not become a check loop");
        h.LastWakeUtc = default(DateTime);
        h.Next = new EventTrack { EventId = 83, State = "Upcoming", Name = "服务器日历", StartUtc = next.AddHours(1), EndUtc = next.AddDays(8) };
        Check(!h.Decide(a, cal, next).Allowed, "server start overrides public date");
        Check(h.Decide(a, new RewardCalendar.Snapshot(), next.AddHours(1)).Consume, "server schedule works offline");
        var session = new GameSession(new ProcessStartInfo(), "test", 17322) { Online = true, HasSample = true,
            FrameAt = Day, Frame = 6, Login = "LoggedIn", State = "InGame", EventTrack = Current(5), Progress = p };
        Check(!RewardHistory.CanStop(session, true, Day), "no in-game termination");
        session.State = "Results";
        Check(!RewardHistory.CanStop(session, true, Day), "wait for results");
        session.State = "Lobby";
        session.Scene = "BACON";
        session.LobbySince = Day.AddSeconds(-5);
        Check(!RewardHistory.CanStop(session, true, Day), "wait for claims");
        session.LobbyHeld = true;
        Check(RewardHistory.CanStop(session, true, Day), "confirmed safe lobby stop");
        session.Progress = null;
        Check(!RewardHistory.CanStop(session, true, Day), "missing main track never stops an enabled account");
        session.Progress = new Progress { Level = 400, MaxLevel = 400 };
        Check(!RewardHistory.CanStop(session, true, Day), "unconfirmed track cannot cause a lobby stop");
        session.Progress = new Progress { TrackId = 188, Level = 26, MaxLevel = 400 };
        Check(!RewardHistory.CanStop(session, true, Day), "finished event does not stop an unfinished main track");
        session.Progress = p;
        Check(!RewardHistory.CanStop(session, true, Day.AddSeconds(30)), "stale lobby cannot stop");
        session.EventTrack = null;
        Check(!RewardHistory.CanStop(session, true, Day), "missing event sample is unknown");
        session.EventTrack = Current(4);
        Check(!RewardHistory.CanStop(session, true, Day), "unfinished event cannot stop");
        session.EventTrack = new EventTrack { State = "None" };
        Check(RewardHistory.CanStop(session, true, Day), "explicit none can stop");
        var other = new HSUnit { XP = new RewardXP { Level = 400 } };
        Check(!other.RewardSleep && other.Rewards.Event == null, "account isolation");
    }

    static int Main(string[] args)
    {
        try
        {
            Directory.SetCurrentDirectory(Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "test-calendar-" + Guid.NewGuid().ToString("N"))).FullName);
            Run();
            Console.WriteLine($"PASS {checks} reward calendar, scheduling and lobby checks");
            if (args.Length > 0 && args[0] == "--live")
            {
                var result = RewardCalendar.Fetch(CancellationToken.None).GetAwaiter().GetResult();
                Console.WriteLine(Newtonsoft.Json.JsonConvert.SerializeObject(result));
            }
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
