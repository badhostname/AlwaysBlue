using AlwaysBlue.Catalog;
using AlwaysBlue.Scheduling;
using AlwaysBlue.State;
using Xunit;

namespace AlwaysBlue.Tests;

public class ScheduleTests
{
    [Fact]
    public void Due_when_never_checked_and_after_next_check()
    {
        var spec = new ScheduleSpec { Every = "P1D" };
        var now = new DateTimeOffset(2026, 10, 21, 10, 0, 0, TimeSpan.Zero);
        Assert.True(ScheduleEvaluator.IsDue(spec, new AppState(), now));
        Assert.False(ScheduleEvaluator.IsDue(spec, new AppState { NextCheckUtc = now.AddHours(1) }, now));
        Assert.True(ScheduleEvaluator.IsDue(spec, new AppState { NextCheckUtc = now.AddHours(-1) }, now));
        Assert.True(ScheduleEvaluator.IsDue(spec, new AppState { NextCheckUtc = now.AddHours(1) }, now, force: true));
    }

    [Fact]
    public void Blackout_weekday_and_date_block_the_run()
    {
        // 2026-10-24 is a Saturday.
        var sat = new DateTimeOffset(2026, 10, 24, 12, 0, 0, TimeSpan.Zero).ToLocalTime();
        Assert.True(ScheduleEvaluator.IsBlackout(new ScheduleSpec { Blackout = { "Sat" } }, sat));
        Assert.True(ScheduleEvaluator.IsBlackout(new ScheduleSpec { Blackout = { sat.ToString("yyyy-MM-dd") } }, sat));
        Assert.False(ScheduleEvaluator.IsBlackout(new ScheduleSpec { Blackout = { "Sun" } }, sat));
        Assert.True(ScheduleEvaluator.IsBlackoutToken("Monday"));
        Assert.False(ScheduleEvaluator.IsBlackoutToken("Someday"));
    }

    [Fact]
    public void NextCheck_adds_Every_and_bounded_jitter()
    {
        var spec = new ScheduleSpec { Every = "PT6H", Jitter = "PT30M" };
        var now = new DateTimeOffset(2026, 10, 21, 10, 0, 0, TimeSpan.Zero);
        var next = ScheduleEvaluator.NextCheck(spec, now, new Random(1));
        Assert.InRange(next, now.AddHours(6), now.AddHours(6).AddMinutes(30));
    }

    [Fact]
    public void NextCheck_snaps_to_At_for_daily_schedules()
    {
        var spec = new ScheduleSpec { Every = "P1D", At = "02:00" };
        var now = DateTimeOffset.UtcNow;
        var next = ScheduleEvaluator.NextCheck(spec, now).ToLocalTime();
        Assert.Equal(2, next.Hour);
        Assert.Equal(0, next.Minute);
    }

    [Fact]
    public void MaintenanceWindow_wraps_midnight()
    {
        var spec = new ScheduleSpec { MaintenanceWindow = new MaintenanceWindowSpec { Start = "22:00", End = "04:00" } };
        var day = new DateTime(2026, 10, 21);
        Assert.True(ScheduleEvaluator.InMaintenanceWindow(spec, new DateTimeOffset(day.AddHours(23), TimeSpan.Zero)));
        Assert.True(ScheduleEvaluator.InMaintenanceWindow(spec, new DateTimeOffset(day.AddHours(3), TimeSpan.Zero)));
        Assert.False(ScheduleEvaluator.InMaintenanceWindow(spec, new DateTimeOffset(day.AddHours(12), TimeSpan.Zero)));
    }
}

public class StateStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ab-state-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch (IOException) { } }

    [Fact]
    public void App_state_round_trips()
    {
        var store = new JsonStateStore(_root);
        var s = store.GetApp("7zip");
        Assert.Null(s.CurrentVersion);
        s.CurrentVersion = "24.09";
        var v = s.GetOrAddVersion("24.09");
        v.Sha256 = "abc";
        v.Stages["Acquire"] = new StageRecord { Status = StageStatus.Succeeded, CompletedUtc = DateTimeOffset.UtcNow };
        store.SaveApp(s);

        var again = store.GetApp("7zip");
        Assert.Equal("24.09", again.CurrentVersion);
        Assert.True(again.Versions["24.09"].StageDone("Acquire"));
        Assert.Single(store.ListApps());
    }

    [Fact]
    public void Run_lock_is_exclusive_and_released()
    {
        var store = new JsonStateStore(_root);
        using (var first = store.AcquireRunLock(TimeSpan.FromMinutes(5)))
        {
            Assert.True(first.Acquired);
            using var second = store.AcquireRunLock(TimeSpan.FromMinutes(5));
            Assert.False(second.Acquired);
            Assert.NotNull(second.HeldBy);
        }
        using var third = store.AcquireRunLock(TimeSpan.FromMinutes(5));
        Assert.True(third.Acquired);
    }

    [Fact]
    public void Stale_lock_from_a_dead_process_is_replaced()
    {
        var store = new JsonStateStore(_root);
        File.WriteAllText(Path.Combine(_root, "run.lock"), $"host|999999|{DateTimeOffset.UtcNow:O}");
        using var l = store.AcquireRunLock(TimeSpan.FromMinutes(5));
        Assert.True(l.Acquired);
    }

    [Fact]
    public void Runs_are_listed_newest_first()
    {
        var store = new JsonStateStore(_root);
        store.SaveRun(new RunRecord { RunId = "20260101-000000-aaaaaa", StartedUtc = DateTimeOffset.UtcNow });
        store.SaveRun(new RunRecord { RunId = "20260102-000000-bbbbbb", StartedUtc = DateTimeOffset.UtcNow, FatalError = "x" });
        var runs = store.ListRuns();
        Assert.Equal("20260102-000000-bbbbbb", runs[0].RunId);
        Assert.Equal(2, runs[0].ExitCode);
    }
}
