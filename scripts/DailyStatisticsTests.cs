using System;
using System.Configuration;
using System.IO;
using System.Linq;
using HSCentric.Probe;
using HSCentric;

internal static class DailyStatisticsTests
{
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); Console.WriteLine("PASS " + message); }
    private static int Main()
    {
        try { Run(); return 0; }
        catch (Exception error) {
            while (error != null) { Console.Error.WriteLine(error.GetType().FullName + ": " + error.Message); error = error.InnerException; }
            return 1;
        }
    }
    private static void Run()
    {
        TestCollector();
        TestTaskEvidence();
        var start = new DateTime(2026, 9, 8, 23, 59, 30);
        var daily = new DailyStatistics();
        Check(daily.Record(start, start.AddSeconds(90), 150) == 90, "interval counted once");
        Check(daily.Get(start).RuntimeSeconds == 30 && daily.Get(start.AddDays(1)).RuntimeSeconds == 60, "midnight runtime split");
        Check(daily.Get(start).Xp == 0 && daily.Get(start.AddDays(1)).Xp == 150, "XP belongs to sampling day");
        daily.Record(start.AddSeconds(90), start.AddSeconds(90), -100);
        Check(daily.Get(start.AddDays(1)).Xp == 150, "negative XP never subtracts historical gains");
        Check(daily.Record(DateTime.MaxValue, start, 300) == 0 && daily.Record(start, start.AddSeconds(-1), 300) == 0, "inactive and backward intervals ignored");
        daily.Classify(start.AddDays(1), 30, true); daily.Classify(start.AddDays(1), 20, false);
        Check(daily.Get(start.AddDays(1)).BattleXp == 100, "quest and other breakdown retained");
        var weighted = new DailyStatistics();
        weighted.Record(start.Date.AddHours(1), start.Date.AddHours(2), 100);
        weighted.Record(start.Date.AddDays(1).AddHours(1), start.Date.AddDays(1).AddHours(10), 1800);
        Check(weighted.Between(start.Date, start.Date.AddDays(1)).Rate == 190, "period efficiency weighted by runtime rather than daily mean");
        Check(weighted.Get(start.AddDays(2)).Rate == null, "missing day has no fabricated zero rate");
        var roundTrip = DailyStatistics.Deserialize(daily.Serialize());
        Check(roundTrip.Get(start.AddDays(1)).QuestXp == 30 && roundTrip.Days.Count == 2, "daily serialization roundtrip");
        Check(DailyStatistics.Deserialize("").Days.Count == 0, "legacy config initializes empty daily history");
        bool rejected = false;
        try { DailyStatistics.Deserialize("{\"StartedOn\":\"broken\",\"Days\":{}}"); } catch { rejected = true; }
        Check(rejected, "corrupt history fails instead of silently losing records");
        var multi = new DailyStatistics(); multi.Record(start, start.AddDays(2).AddSeconds(90), 250);
        Check(multi.Days.Values.Sum(x => x.RuntimeSeconds) == 172890, "multi-day allocation conserves runtime");
        var unit = new HSUnit { XP = new RewardXP { Level = 2, ProgressXP = 100 }, TotalGaintXP = 500, TotalRunningTime = 3600 };
        var at = DateTime.Today.AddHours(10);
        Progress ProgressAt(int total, long seq = 0, int quest = 0, int battle = 0, int achievement = 0, int other = 0) =>
            new Progress { TrackId = 81, Level = total / 1000 + 1, Xp = total % 1000, TotalXp = total, LastGainSeq = seq,
                SessionXp = new Sources { Quest = quest, Battle = battle, Achievement = achievement, Other = other } };
        XpCheckpoint.Apply(unit, "A", ProgressAt(1950), null, at);
        Check(unit.TotalGaintXP == 500 && unit.DailyStats.Days.Count == 0, "legacy history is not counted again on the first sample");
        XpCheckpoint.Apply(unit, "A", ProgressAt(2950), null, at.AddSeconds(10));
        var day = unit.DailyStats.Get(at);
        Check(unit.TotalGaintXP == 1500 && day.Xp == 1000 && unit.XP.Level == 3 && day.RuntimeSeconds == 10,
            "cross-level progress updates both histories");
        Check(day.BattleXp == 0 && day.UnknownXp == 1000 && unit.HistoricalStats.BattleXp == 500,
            "unclassified XP is not battle XP");
        var quest = new Gain { Source = "Quest", Amount = 1000, EndTotal = 2950 };
        XpCheckpoint.Apply(unit, "A", ProgressAt(2950, 1, 1000), quest, at.AddSeconds(11));
        XpCheckpoint.Apply(unit, "A", ProgressAt(2950, 1, 1000), quest, at.AddSeconds(11));
        Check(day.QuestXp == 1000 && day.UnknownXp == 0 && day.Xp == 1000 && unit.TotalGaintXP_Quest == 1000,
            "late quest and repeated gain reclassify without double counting");
        XpCheckpoint.Apply(unit, "A", ProgressAt(3100, 4, 1000, 80, 50, 20), null, at.AddSeconds(14));
        Check(day.Xp == 1150 && day.BattleXp == 80 && day.AchievementXp == 50 && day.OtherXp == 20 && day.UnknownXp == 0,
            "lost gain recovered through cumulative source counters in the next status");
        XpCheckpoint.Apply(unit, "A", ProgressAt(2050), null, at.AddSeconds(15));
        XpCheckpoint.Apply(unit, "A", ProgressAt(3200, 3, 1000), null, at.AddSeconds(16));
        Check(day.Xp == 1150 && unit.DailyStats.Checkpoint.TotalXp == 3100, "out-of-order progress and counters ignored");
        unit.DailyStats = DailyStatistics.Deserialize(unit.DailyStats.Serialize());
        XpCheckpoint.Apply(unit, "B", ProgressAt(3350), null, at.AddMinutes(40));
        day = unit.DailyStats.Get(at);
        Check(day.Xp == 1400 && day.UnknownXp == 250 && day.RuntimeSeconds == 14 && unit.TotalGaintXP == 1900,
            "new process recovers same-track progress without counting offline runtime");
        XpCheckpoint.Apply(unit, "B", ProgressAt(3350), null, at.AddMinutes(41));
        Check(day.Xp == 1400 && day.RuntimeSeconds == 14, "stale socket gap adds neither XP nor time");
        var reset = ProgressAt(0); reset.TrackId++;
        XpCheckpoint.Apply(unit, "B", reset, null, at.AddMinutes(42));
        Check(unit.TotalGaintXP == 1900 && unit.DailyStats.Checkpoint.TotalXp == 0, "new reward track sets a fresh baseline");
        unit.Enable = false; Check(unit.LastXPUpdateTime == DateTime.MaxValue, "disable closes sampling interval");
        var clone = (HSUnit)unit.DeepClone(); clone.DailyStats.Get(at).Xp += 1;
        Check(unit.DailyStats.Get(at).Xp == 1400, "account editing clones daily history independently");

        var midnight = new HSUnit();
        var boundary = start.AddSeconds(25);
        XpCheckpoint.Apply(midnight, "first", ProgressAt(100), null, boundary);
        XpCheckpoint.Apply(midnight, "first", ProgressAt(120), null, boundary.AddSeconds(3));
        XpCheckpoint.Apply(midnight, "first", ProgressAt(150, 1, 20),
            new Gain { Source = "Quest", Amount = 20, EndTotal = 120 }, boundary.AddSeconds(6));
        Check(midnight.DailyStats.Get(start).QuestXp == 20 && midnight.DailyStats.Get(start.AddDays(1)).UnknownXp == 30,
            "late detail fixes the original day's gap by its exact range");
        XpCheckpoint.Apply(midnight, "second", ProgressAt(180), null, boundary.AddDays(3));
        Check(midnight.HistoricalStats.Xp == 80 && midnight.HistoricalStats.UnknownXp == 60 &&
            midnight.DailyStats.Get(boundary.AddDays(3)).Xp == 0, "offline gain across dates is not assigned a guessed day");

        var late = new HSUnit();
        XpCheckpoint.Apply(late, "launch", ProgressAt(100), null, at);
        XpCheckpoint.Apply(late, "launch", ProgressAt(200, 1, 50), null, at.AddSeconds(3));
        XpCheckpoint.Apply(late, "launch", ProgressAt(200, 2, 50, 50),
            new Gain { Source = "Battle", Amount = 50, EndTotal = 200 }, at.AddSeconds(4));
        Check(late.HistoricalStats.BattleXp == 50 && late.HistoricalStats.QuestXp == 50 && late.HistoricalStats.UnknownXp == 0,
            "an aggregate followed by an exact same-day range classifies the whole balance");

        // The test executable lives in an isolated copy of the build. Seed only its config.
        var manager = HSUnitManager.Get(); manager.Init(() => {}, false);
        for (int i = 0; i < 3; i++) {
            var account = new HSUnit { ID = "daily-test-" + i, Token = "synthetic-token", HSPath = @"D:\synthetic\Hearthstone.exe", HSModPort = 59740 + i,
                XP = new RewardXP { Level = 2, ProgressXP = 100 }, TotalGaintXP = 1000, TotalRunningTime = 3600 };
            account.Tasks.Add(new TaskUnit { StartTime = DateTime.Today.AddHours(8), StopTime = DateTime.Today.AddHours(18) });
            if (i == 0) {
                account.DailyStats.Record(DateTime.Today.AddDays(-2).AddHours(1), DateTime.Today.AddDays(-2).AddHours(2), 800);
                account.DailyStats.Record(DateTime.Today.AddHours(1), DateTime.Today.AddHours(3), 2000);
                account.DailyStats.Classify(DateTime.Today, 400, true);
                account.DailyStats.Classify(DateTime.Today, 80, false);
                account.DailyStats.Get(DateTime.Today).AchievementXp = 50;
                account.DailyStats.Get(DateTime.Today).UnknownXp = account.DailyStats.UnknownXp = 70;
                account.TotalGaintXP += 2800; account.TotalRunningTime += 10800; account.TotalGaintXP_Quest = 400;
                account.TotalGaintXP_Other = 80;
                account.TotalGaintXP_Achieve = 50;
            }
            manager.Add(account);
        }
        manager.Release();
        var saved = ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.None);
        var section = (HSUnitSection)saved.GetSection("userinfo");
        var first = section.HSUnit.Cast<HSUnitElement>().Single(x => x.ID == "daily-test-0");
        Check(DailyStatistics.Deserialize(first.DailyStats).Get(DateTime.Today).Xp == 2000, "daily history persisted through actual XML save and reload");
        Check(first.TotalGaintXP == 3800, "legacy cumulative totals preserved with daily history");
        File.Copy(AppDomain.CurrentDomain.SetupInformation.ConfigurationFile, Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "HSCentric.exe.config"), true);
        Console.WriteLine("Daily statistics tests completed; isolated API fixture ready.");
    }

    private static void TestCollector()
    {
        var t = new TrackAccumulator();
        Check(t.Read(1, 0, 0, out _) == null, "unloaded track has no invented progress");
        t.Load(10, new[] { 100, 200, 300, 400 });
        var beginning = t.Read(1, 80, 100, out _);
        t.Observe(1, 80, 3, 40, "Quest");
        var early = t.Read(1, 80, 100, out var missing);
        Check(missing == null && early.LastGainSeq == 0, "early notification waits for the data model");
        var changed = t.Read(3, 40, 300, out var gain);
        Check(gain.Amount == 260 && gain.EndTotal == 340 && changed.SessionXp.Quest == 260 && beginning.SessionXp.Sum == 0,
            "several levels use real costs and published snapshots stay immutable");
        t.Observe(1, 80, 3, 40, "Quest");
        t.Observe(2, 50, 3, 80, "Other");
        Check(t.Read(3, 80, 300, out gain).SessionXp.Sum == 260 && gain == null, "duplicate and overlapping reward ranges ignored");
        t.Observe(3, 100, 3, 140, "Achievement");
        t.Observe(3, 80, 3, 100, "Battle");
        t.Observe(3, 40, 3, 80, "Other");
        var batched = t.Read(3, 140, 300, out gain);
        Check(batched.LastGainSeq == 4 && batched.SessionXp.Sum == 360 && batched.SessionXp.Battle == 20 &&
            batched.SessionXp.Achievement == 40 && batched.SessionXp.Other == 40, "batched out-of-order sources reconcile");
        Check(t.Read(3, 100, 300, out _) == null && t.Read(6, 0, 0, out _) == null, "invalid or regressed data model is not published");
        t.Observe(3, 140, 4, 300, "Battle");
        t.Load(11, new[] { 50, 50 });
        var reset = t.Read(1, 5, 50, out gain);
        Check(reset.TotalXp == 5 && reset.SessionXp.Sum == 0 && reset.LastGainSeq == 0 && gain == null,
            "new track clears pending rewards and counters");

        // End-to-end deterministic stress: skip packets, duplicate the rest, and lose some source notices.
        var unit = new HSUnit();
        var now = DateTime.Today.AddHours(10);
        t.Load(12, Enumerable.Repeat(1000, 400).ToArray());
        XpCheckpoint.Apply(unit, "launch", t.Read(1, 0, 1000, out _), null, now);
        int total = 0;
        var expected = new int[5];
        var labels = new[] { "Quest", "Battle", "Achievement", "Other" };
        var random = new Random(17322);
        for (int i = 1; i <= 10000; ++i)
        {
            int amount = random.Next(1, 50), key = random.Next(5), previous = total;
            total += amount;
            expected[key] += amount;
            if (key < 4) t.Observe(previous / 1000 + 1, previous % 1000, total / 1000 + 1, total % 1000, labels[key]);
            var p = t.Read(total / 1000 + 1, total % 1000, 1000, out gain);
            if (i % 5 != 0) continue;
            XpCheckpoint.Apply(unit, "launch", p, null, now.AddSeconds(i));
            XpCheckpoint.Apply(unit, "launch", p, gain, now.AddSeconds(i));
        }
        var all = unit.HistoricalStats;
        Check(all.Xp == total && all.QuestXp == expected[0] && all.BattleXp == expected[1] &&
            all.AchievementXp == expected[2] && all.OtherXp == expected[3] && all.UnknownXp == expected[4] &&
            all.RuntimeSeconds == 10000, "10,000 increments, 80% of reports dropped, survivors replayed once, all totals exact");
    }

    private static void TestTaskEvidence()
    {
        var unit = new HSUnit { XP = new RewardXP { Level = 400 }, MercPvpRate = 13000, ClassicRate = "传说" };
        var task = new TaskUnit { Mode = HSCentric.Const.TASK_MODE.标准, StartTime = DateTime.Today, StopTime = DateTime.Today.AddHours(23) };
        var replacement = new TaskUnit { Mode = HSCentric.Const.TASK_MODE.酒馆 };
        unit.Tasks = new TaskManager(unit, new System.Collections.Generic.List<TaskUnit> { task }, replacement, true);
        Check(unit.CurrentTask.Mode == task.Mode, "legacy rank strings cannot trigger a task switch");
        unit.VerifiedOn = DateTime.Today;
        unit.VerifiedRanks = new Rankings { Wild = new Rank { Legend = true }, Mercenary = 12000 };
        Check(unit.CurrentTask.Mode == task.Mode, "wild legend does not switch a standard task");
        unit.VerifiedRanks.Standard = new Rank { Legend = true };
        Check(unit.CurrentTask.Mode == replacement.Mode, "matching format with a confirmed legend rank switches task");
        task.Mode = HSCentric.Const.TASK_MODE.PVP;
        Check(unit.CurrentTask.Mode == replacement.Mode, "confirmed mercenary rating meets existing threshold");
        unit.VerifiedOn = DateTime.Today.AddDays(-1);
        Check(unit.CurrentTask.Mode == task.Mode, "stale rating does not trigger switching");
    }
}
