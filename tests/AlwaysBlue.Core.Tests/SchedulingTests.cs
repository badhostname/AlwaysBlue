using System.Globalization;
using System.Text.Json;
using AlwaysBlue.Catalog;
using AlwaysBlue.Config;
using AlwaysBlue.Logging;
using AlwaysBlue.Pipeline;
using AlwaysBlue.Scheduling;
using AlwaysBlue.Services;
using AlwaysBlue.State;
using Xunit;

namespace AlwaysBlue.Tests;

/// <summary>Phase 4: Daily and Weekly slots with grace, ConfiguredAt, retries per slot, last run before the run, pins, history, status.</summary>
public class ScheduleSlotTests
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    // Wednesday 2026-10-28.
    private static readonly DateTimeOffset Wed = new(2026, 10, 28, 0, 0, 0, TimeSpan.Zero);
    private static ScheduleSpec Daily(string at = "03:00", string? grace = null, DateTimeOffset? configured = null)
        => new() { Frequency = ScheduleFrequency.Daily, At = at, Grace = grace, ConfiguredAt = configured };

    private static ScheduleDecision Eval(ScheduleSpec spec, AppState state, DateTimeOffset now) => ScheduleEvaluator.Evaluate(spec, state, now, zone: Utc);

    [Fact]
    public void A_daily_slot_is_due_once_from_its_time()
    {
        var spec = Daily();
        var slot = Wed.AddHours(3);
        Assert.False(Eval(spec, new AppState(), slot.AddMinutes(-1)).Due && Eval(spec, new AppState(), slot.AddMinutes(-1)).Slot == slot);
        var due = Eval(spec, new AppState { LastRunUtc = slot.AddDays(-1) }, slot.AddMinutes(1));
        Assert.True(due.Due);
        Assert.Equal(slot, due.Slot);
        Assert.Equal("Its slot has come", due.Reason);
        var ran = Eval(spec, new AppState { LastRunUtc = slot.AddMinutes(1) }, slot.AddMinutes(30));
        Assert.False(ran.Due);
        Assert.Equal("Already ran in this slot", ran.Reason);
    }

    [Fact]
    public void A_missed_slot_runs_inside_its_grace_after_a_restart_and_not_after()
    {
        var spec = Daily(grace: "PT6H");
        var state = new AppState { LastRunUtc = Wed.AddDays(-1).AddHours(3) };
        var late = Eval(spec, state, Wed.AddHours(8));
        Assert.True(late.Due);
        Assert.Equal("A missed slot, inside its grace", late.Reason);
        var tooLate = Eval(spec, state, Wed.AddHours(9).AddMinutes(30));
        Assert.False(tooLate.Due);
        Assert.Contains("grace", tooLate.Reason);
        Assert.Equal(TimeSpan.FromHours(6), ScheduleEvaluator.GraceOf(new ScheduleSpec()));
    }

    [Fact]
    public void Setting_a_schedule_never_fires_a_slot_that_already_passed()
    {
        var spec = Daily(configured: Wed.AddHours(5));
        var after = Eval(spec, new AppState(), Wed.AddHours(6));
        Assert.False(after.Due);
        Assert.Equal("The schedule was set after this slot", after.Reason);
        Assert.True(Eval(spec, new AppState(), Wed.AddDays(1).AddHours(3).AddMinutes(1)).Due);
    }

    [Fact]
    public void Weekly_slots_fall_on_their_days_and_Monday_when_none_are_named()
    {
        var spec = new ScheduleSpec { Frequency = ScheduleFrequency.Weekly, Days = { "Mon", "Thursday" }, At = "22:30" };
        Assert.Equal(new DateTimeOffset(2026, 10, 26, 22, 30, 0, TimeSpan.Zero), ScheduleEvaluator.LastSlot(spec, Wed.AddHours(12), Utc));
        Assert.Equal(new DateTimeOffset(2026, 10, 29, 22, 30, 0, TimeSpan.Zero), ScheduleEvaluator.NextSlot(spec, Wed.AddHours(12), Utc));
        Assert.Equal(new DateTimeOffset(2026, 10, 29, 22, 30, 0, TimeSpan.Zero), ScheduleEvaluator.NextCheck(spec, Wed.AddHours(12), zone: Utc));
        var monday = new ScheduleSpec { Frequency = ScheduleFrequency.Weekly };
        Assert.Equal(DayOfWeek.Monday, ScheduleEvaluator.NextSlot(monday, Wed, Utc).DayOfWeek);
        Assert.Equal("Mon, Thu at 22:30", ScheduleEvaluator.Describe(spec));
        Assert.Equal("Every day at 03:00", ScheduleEvaluator.Describe(new ScheduleSpec { Frequency = ScheduleFrequency.Daily }));
        Assert.Equal("Every 6 hours", ScheduleEvaluator.Describe(new ScheduleSpec { Every = "PT6H" }));
    }

    [Fact]
    public void A_failed_slot_is_retried_twice_15_minutes_apart_then_waits_for_the_next()
    {
        var spec = Daily();
        var slot = Wed.AddHours(3);
        var state = new AppState();
        ScheduleEvaluator.RecordFailure(spec, state, slot, slot.AddMinutes(1));
        state.LastFailure = new FailureRecord { Utc = slot.AddMinutes(1) };
        Assert.Equal(1, state.SlotFailures);
        Assert.Equal(slot.AddMinutes(16), state.NextCheckUtc);
        Assert.Equal("Waiting to retry", Eval(spec, state, slot.AddMinutes(10)).Reason);
        Assert.Equal("Retry 1 of 2", Eval(spec, state, slot.AddMinutes(17)).Reason);

        ScheduleEvaluator.RecordFailure(spec, state, slot, slot.AddMinutes(17));
        state.LastFailure = new FailureRecord { Utc = slot.AddMinutes(17) };
        Assert.True(Eval(spec, state, slot.AddMinutes(33)).Due);
        ScheduleEvaluator.RecordFailure(spec, state, slot, slot.AddMinutes(33));
        state.LastFailure = new FailureRecord { Utc = slot.AddMinutes(33) };
        Assert.Equal(3, state.SlotFailures);
        var done = Eval(spec, state, slot.AddMinutes(60));
        Assert.False(done.Due);
        Assert.Contains("waits for the next", done.Reason);
        // The next slot starts over.
        Assert.True(Eval(spec, state, slot.AddDays(1).AddMinutes(1)).Due);
        ScheduleEvaluator.RecordSuccess(state, slot.AddDays(1).AddMinutes(2));
        Assert.Equal(0, state.SlotFailures);
        Assert.Null(state.RetrySlotUtc);
    }

    [Theory]
    [InlineData(ErrorCodes.IntegritySha256)]
    [InlineData(ErrorCodes.IntegrityCheck)]
    [InlineData(ErrorCodes.ValidationBundle)]
    public void An_integrity_or_validation_failure_is_not_retried_and_waits_for_the_next_slot(string code)
    {
        var spec = Daily();
        var slot = Wed.AddHours(3);
        var failedAt = slot.AddMinutes(1);
        var state = new AppState { LastFailure = new FailureRecord { Utc = failedAt, Code = code } };
        ScheduleEvaluator.RecordFailure(spec, state, slot, failedAt);
        // Recorded against its slot, so the status still shows it...
        Assert.Equal(1, state.SlotFailures);
        Assert.Equal(slot, state.RetrySlotUtc);
        // ...but the next check is the next regular one, not 15 minutes on.
        Assert.Equal(ScheduleEvaluator.NextCheck(spec, failedAt), state.NextCheckUtc);
        foreach (var minutes in new[] { 17, 33, 60 })
        {
            var later = Eval(spec, state, slot.AddMinutes(minutes));
            Assert.False(later.Due);
            Assert.Contains("waits for the next slot", later.Reason);
            Assert.Contains(code, later.Reason);
        }
        Assert.True(Eval(spec, state, slot.AddDays(1).AddMinutes(1)).Due);
    }

    [Fact]
    public void Only_integrity_and_validation_failures_skip_the_slot_retries()
    {
        foreach (var code in new[] { "AB3001", "AB3005", "AB3008", "AB4001", "AB4006" })
            Assert.False(ScheduleEvaluator.RetriedInSlot(code), code);
        foreach (var code in new[] { "AB1001", "AB1002", "AB2003", "AB5001", "AB9008", null, "", "boom" })
            Assert.True(ScheduleEvaluator.RetriedInSlot(code), code ?? "(null)");
        Assert.Equal(ErrorClass.Integrity, ErrorCodes.ClassOf("AB3002"));
        Assert.Equal(ErrorClass.Validation, ErrorCodes.ClassOf("AB4099"));
        Assert.Equal(ErrorClass.Transient, ErrorCodes.ClassOf(null));

        // Interval: the regular next check at once, and no retry chain left behind.
        var spec = new ScheduleSpec { Every = "P1D" };
        var state = new AppState { NextCheckUtc = Wed, LastFailure = new FailureRecord { Utc = Wed.AddMinutes(1), Code = ErrorCodes.IntegrityInstallerVersion } };
        ScheduleEvaluator.RecordFailure(spec, state, state.NextCheckUtc, Wed.AddMinutes(1));
        Assert.Equal(1, state.SlotFailures);
        Assert.Equal(Wed.AddMinutes(1).AddDays(1), state.NextCheckUtc);
        Assert.Null(state.RetrySlotUtc);
        Assert.False(Eval(spec, state, Wed.AddMinutes(20)).Due);

        // A transient failure keeps its two retries.
        var transient = new AppState { NextCheckUtc = Wed, LastFailure = new FailureRecord { Code = ErrorCodes.TransientHttp } };
        ScheduleEvaluator.RecordFailure(spec, transient, transient.NextCheckUtc, Wed.AddMinutes(1));
        Assert.Equal(Wed.AddMinutes(16), transient.NextCheckUtc);
    }

    [Fact]
    public void An_interval_retry_chain_keeps_its_first_due_time_and_ends_after_two_retries()
    {
        var spec = new ScheduleSpec { Every = "P1D" };
        var due = Wed;
        var state = new AppState { NextCheckUtc = due };
        ScheduleEvaluator.RecordFailure(spec, state, state.NextCheckUtc, Wed.AddMinutes(1));
        Assert.Equal(Wed.AddMinutes(16), state.NextCheckUtc);
        ScheduleEvaluator.RecordFailure(spec, state, state.NextCheckUtc, Wed.AddMinutes(17));
        Assert.Equal(2, state.SlotFailures);
        Assert.Equal(due, state.RetrySlotUtc);
        ScheduleEvaluator.RecordFailure(spec, state, state.NextCheckUtc, Wed.AddMinutes(33));
        Assert.Equal(3, state.SlotFailures);
        Assert.True(state.NextCheckUtc > Wed.AddHours(23), "after the retries the next check is a day on");
    }

    [Fact]
    public void Interval_schedules_keep_their_old_behaviour()
    {
        var spec = new ScheduleSpec { Every = "PT6H" };
        Assert.True(Eval(spec, new AppState(), Wed).Due);
        Assert.False(Eval(spec, new AppState { NextCheckUtc = Wed.AddHours(1) }, Wed).Due);
        Assert.True(Eval(spec, new AppState { NextCheckUtc = Wed.AddHours(-1) }, Wed).Due);
        Assert.True(ScheduleEvaluator.Evaluate(spec, new AppState { NextCheckUtc = Wed.AddHours(1) }, Wed, force: true).Due);
    }

    [Fact]
    public void The_catalog_refuses_bad_days_and_grace()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ab-sched-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new CatalogStore(dir);
            var e = new CatalogEntry { Name = "A", DisplayName = "A", Source = new SourceSpec { App = "A" }, Packaging = new PackagingSpec { Enabled = false } };
            e.Schedule = new ScheduleSpec { Frequency = ScheduleFrequency.Weekly, Days = { "Someday" }, Grace = "six hours" };
            store.Save(e);
            var issues = store.LoadAll().Issues;
            Assert.Contains(issues, i => i.FieldPath == "Schedule.Days" && i.Severity == "Error");
            Assert.Contains(issues, i => i.FieldPath == "Schedule.Grace" && i.Severity == "Error");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}

public sealed class PinAndHistoryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ab-pins-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    [Fact]
    public void Pins_freeze_pause_or_skip_versions_and_can_be_removed()
    {
        var pins = new PinStore(_root);
        var now = DateTimeOffset.UtcNow;
        Assert.Same(PinVerdict.None, pins.Verdict("7zip"));
        pins.Add("7zip", "26.05");
        pins.Add("7zip", "26.05");
        Assert.Equal(new[] { "26.05" }, pins.Verdict("7zip").SkippedVersions);
        Assert.False(pins.Verdict("7zip").Holds(now));
        Assert.True(pins.Verdict("7zip").Any(now));

        pins.Add("Chrome", PinRules.PauseUntil(DateOnly.FromDateTime(DateTime.Today.AddDays(10))));
        Assert.True(pins.Verdict("Chrome").Holds(now));
        Assert.StartsWith("Paused until", pins.Verdict("Chrome").Describe(now));
        pins.Add("Chrome", "<2020-01-01");
        Assert.False(pins.Verdict("Chrome").Holds(now));
        Assert.Single(pins.Get("Chrome"));

        pins.Add("Zoom", "*");
        Assert.True(pins.Verdict("Zoom").Frozen);
        pins.Remove("Zoom");
        Assert.Same(PinVerdict.None, pins.Verdict("Zoom"));
        pins.Remove("7zip", "26.05");
        Assert.Empty(pins.Get("7zip"));
        Assert.Throws<ArgumentException>(() => pins.Add("x", "<not a date"));
        Assert.Throws<ArgumentException>(() => pins.Add("x", "two words"));
        Assert.DoesNotContain("\r", File.ReadAllText(pins.Path));
    }

    [Fact]
    public void The_history_keeps_the_newest_lines_within_its_cap()
    {
        var history = new HistoryStore(_root, maxEntries: 20);
        for (var i = 0; i < 30; i++)
            history.Append(new HistoryEntry { Utc = DateTimeOffset.UtcNow.AddMinutes(i), App = i % 2 == 0 ? "A" : "B", Version = $"1.{i}", Outcome = AppOutcome.Succeeded });
        var all = history.Read(100);
        Assert.InRange(all.Count, 20, 22);
        Assert.Equal("1.29", all[0].Version);
        Assert.All(history.Read(100, "A"), e => Assert.Equal("A", e.App));
        File.AppendAllText(history.Path, "not json\n");
        Assert.Equal("1.29", history.Read(1)[0].Version);
        Assert.False(HistoryStore.Records(AppOutcome.NothingNew));
        Assert.True(HistoryStore.Records(AppOutcome.Failed));
    }

    [Fact]
    public void The_status_summary_picks_the_most_pressing_state()
    {
        var policies = new[] { new CatalogEntry { Name = "A" }, new CatalogEntry { Name = "B" }, new CatalogEntry { Name = "C", Enabled = false } };
        var now = DateTimeOffset.UtcNow;
        var idle = StatusSummary.Compute(policies, new Dictionary<string, AppState>(), 0, null, now);
        Assert.Equal(OverallStatus.Idle, idle.Status);
        Assert.Equal("Up to date", idle.Word);
        Assert.Equal(2, idle.Enabled);

        var states = new Dictionary<string, AppState>
        {
            ["A"] = new() { Name = "A", CurrentVersion = "1", LastSeenVersion = "2" },
            ["B"] = new() { Name = "B", CurrentVersion = "5", LastSeenVersion = "5" },
        };
        Assert.Equal(OverallStatus.NewVersion, StatusSummary.Compute(policies, states, 0, null, now).Status);
        states["B"].Versions["5"] = new VersionState { Version = "5", EvaluationStatus = EvaluationStatus.Pending };
        var awaiting = StatusSummary.Compute(policies, states, 0, null, now);
        Assert.Equal(OverallStatus.AwaitingEvaluation, awaiting.Status);
        Assert.Contains("1 new version waiting", awaiting.Detail);
        states["B"].LastErrorCode = "AB2003";
        var failed = StatusSummary.Compute(policies, states, 0, new Dictionary<string, List<PinRule>> { ["A"] = new() { new PinRule { Rule = "*" } } }, now);
        Assert.Equal(OverallStatus.Failed, failed.Status);
        Assert.Equal("1 app needs attention", failed.Title);
        Assert.Equal(1, failed.Pinned);
        Assert.Equal(OverallStatus.Running, StatusSummary.Compute(policies, states, 2, null, now).Status);
    }
}

public sealed class RetryOrchestratorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ab-retry-" + Guid.NewGuid().ToString("N"));
    private readonly string _catalogDir;
    private readonly AlwaysBlueConfig _cfg;
    private readonly MemoryLog _log = new();
    private DateTimeOffset _now;

    public RetryOrchestratorTests()
    {
        _catalogDir = Path.Combine(_root, "catalog");
        Directory.CreateDirectory(_catalogDir);
        var cfgPath = Path.Combine(_root, "alwaysblue.json");
        File.WriteAllText(cfgPath, JsonSerializer.Serialize(new { Paths = new { DataRoot = _root, CatalogPath = _catalogDir }, Scheduling = new { MinReleaseAgeDays = 3 } }));
        _cfg = AlwaysBlueConfig.Load(cfgPath);
    }

    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch (IOException) { } }

    private static readonly ScheduleSpec DailySpec = new() { Frequency = ScheduleFrequency.Daily, At = "03:00", Grace = "PT6H" };

    private void AddApp(string name, ScheduleSpec? schedule = null, int minAge = 0)
        => new CatalogStore(_catalogDir).Save(new CatalogEntry
        {
            Name = name, DisplayName = name, Source = new SourceSpec { App = name, MinReleaseAgeDays = minAge },
            Packaging = new PackagingSpec { Enabled = false }, Schedule = schedule ?? DailySpec,
        });

    private RunOrchestrator Build(IStateStore store, IStage discover, PinStore? pins = null, HistoryStore? history = null)
    {
        IStage Stage(string n) => n == StageNames.Discover ? discover : new FakeStage(n, _ => StageOutcome.Ok());
        return new RunOrchestrator(_cfg, new CatalogStore(_catalogDir), store, StageNames.Order.Select(Stage).ToList(), NullJobSink.Instance, _log)
        {
            Clock = () => _now,
            TransientRetryDelays = Array.Empty<TimeSpan>(),
            Pins = pins,
            History = history,
        };
    }

    [Fact]
    public async Task A_failed_slot_keeps_its_last_run_back_retries_twice_and_keeps_the_last_failure()
    {
        AddApp("App");
        var store = new JsonStateStore(_cfg.Paths.StatePath);
        var slot = ScheduleEvaluator.LastSlot(DailySpec, DateTimeOffset.UtcNow.AddDays(1))!.Value;
        DateTimeOffset? lastRunDuringRun = null;
        var fail = true;
        var discover = new FakeStage(StageNames.Discover, ctx =>
        {
            lastRunDuringRun = store.GetApp(ctx.Entry.Name).LastRunUtc;
            return fail ? throw new AlwaysBlueException(ErrorClass.Provider, ErrorCodes.ProviderFailed, "feed down") : StageOutcome.Ok("1.0");
        });
        var orch = Build(store, discover, history: new HistoryStore(_cfg.Paths.StatePath));

        _now = slot.AddMinutes(1);
        Assert.Equal(new[] { "App" }, orch.DueNow());
        await orch.RunAsync(new RunOptions(), CancellationToken.None);
        Assert.Equal(_now, lastRunDuringRun);                      // written before the run
        var s = store.GetApp("App");
        Assert.Null(s.LastRunUtc);                                 // put back after the failure
        Assert.Equal(1, s.SlotFailures);
        Assert.Equal("feed down", s.LastFailure!.Message);
        Assert.Equal(slot.AddMinutes(16), s.NextCheckUtc);

        _now = slot.AddMinutes(10);
        Assert.Empty(orch.DueNow());                               // waits 15 minutes
        foreach (var minutes in new[] { 17, 33 })
        {
            _now = slot.AddMinutes(minutes);
            Assert.Single(orch.DueNow());
            await orch.RunAsync(new RunOptions(), CancellationToken.None);
        }
        Assert.Equal(3, store.GetApp("App").SlotFailures);
        _now = slot.AddMinutes(60);
        Assert.Empty(orch.DueNow());                               // two retries used

        fail = false;
        _now = slot.AddDays(1).AddMinutes(2);
        await orch.RunAsync(new RunOptions(), CancellationToken.None);
        s = store.GetApp("App");
        Assert.Equal(_now, s.LastRunUtc);
        Assert.Equal(_now, s.LastSuccessUtc);
        Assert.Equal(0, s.SlotFailures);
        Assert.Null(s.LastErrorCode);
        Assert.NotNull(s.LastFailure);                             // kept apart
        Assert.Equal(ScheduleEvaluator.NextSlot(DailySpec, _now), s.NextCheckUtc);

        var history = new HistoryStore(_cfg.Paths.StatePath).Read();
        Assert.Equal(4, history.Count);
        Assert.Equal(AppOutcome.Succeeded, history[0].Outcome);
        Assert.Equal(AppOutcome.Failed, history[1].Outcome);
        Assert.Equal(StageNames.Discover, history[1].Stage);
        Assert.False(history[0].Forced);
    }

    [Fact]
    public async Task An_integrity_failure_is_not_retried_in_its_slot_and_the_app_runs_at_the_next_slot()
    {
        AddApp("App");
        var store = new JsonStateStore(_cfg.Paths.StatePath);
        var slot = ScheduleEvaluator.LastSlot(DailySpec, DateTimeOffset.UtcNow.AddDays(1))!.Value;
        var fail = true;
        // Acquire would download the installer again on every retry; the hash fails the same way each time.
        var discover = new FakeStage(StageNames.Discover, _ => fail
            ? throw new AlwaysBlueException(ErrorClass.Integrity, ErrorCodes.IntegritySha256, "SHA256 differs from the published hash")
            : StageOutcome.Ok("1.0"));
        var orch = Build(store, discover);

        _now = slot.AddMinutes(1);
        var run = await orch.RunAsync(new RunOptions(), CancellationToken.None);
        Assert.Equal(AppOutcome.Failed, Assert.Single(run.Apps).Outcome);
        var s = store.GetApp("App");
        Assert.Equal(1, s.SlotFailures);
        Assert.Equal(slot, s.RetrySlotUtc);
        Assert.Equal(ErrorCodes.IntegritySha256, s.LastFailure!.Code);
        Assert.Equal(ScheduleEvaluator.NextSlot(DailySpec, _now), s.NextCheckUtc);
        Assert.Contains(_log.Entries, l => l.Message.Contains("App: [AB3002] is an integrity failure, which a retry would not fix"));

        foreach (var minutes in new[] { 17, 33, 120 })
        {
            _now = slot.AddMinutes(minutes);
            Assert.Empty(orch.DueNow());                           // no retries in this slot
        }
        Assert.Equal(1, discover.Calls);

        fail = false;
        _now = slot.AddDays(1).AddMinutes(2);
        Assert.Equal(new[] { "App" }, orch.DueNow());              // the next slot runs it
        await orch.RunAsync(new RunOptions(), CancellationToken.None);
        Assert.Equal(0, store.GetApp("App").SlotFailures);
    }

    [Fact]
    public async Task A_run_with_no_app_due_says_which_app_is_checked_next()
    {
        var catalog = new CatalogStore(_catalogDir);
        foreach (var name in new[] { "Later", "Sooner", "Off" })
            catalog.Save(new CatalogEntry
            {
                Name = name, DisplayName = name, Enabled = name != "Off", Source = new SourceSpec { App = name },
                Packaging = new PackagingSpec { Enabled = false }, Schedule = new ScheduleSpec { Every = "P1D" },
            });
        var store = new JsonStateStore(_cfg.Paths.StatePath);
        _now = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
        foreach (var (name, hours) in new[] { ("Later", 5), ("Sooner", 2), ("Off", 1) })
        {
            var s = store.GetApp(name);
            s.NextCheckUtc = _now.AddHours(hours);
            store.SaveApp(s);
        }
        var jobs = new RecordingJobSink();
        var discover = new FakeStage(StageNames.Discover, _ => StageOutcome.Ok());
        var orch = new RunOrchestrator(_cfg, catalog, store, StageNames.Order.Select(n => n == StageNames.Discover ? discover : (IStage)new FakeStage(n, _ => StageOutcome.Ok())).ToList(), jobs, _log)
        {
            Clock = () => _now,
        };

        var run = await orch.RunAsync(new RunOptions(), CancellationToken.None);
        var expected = $"No app is due. Next check: Sooner {_now.AddHours(2).ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}";
        Assert.Empty(run.Apps);
        Assert.Equal(0, discover.Calls);
        Assert.Contains(expected, run.Notes);
        Assert.Contains(_log.Entries, l => l.Message == $"Run {run.RunId} finished: {expected}");
        Assert.Equal(expected, jobs.Completed[$"AlwaysBlue run {run.RunId}"]);
        // Still the Event Log's "run finished" event.
        Assert.Equal((EventIds.RunFinished, EventKind.Information), EventIds.Classify(LogLevel.Info, $"Run {run.RunId} finished: {expected}", "Run"));

        // No enabled app: the sentence says so.
        foreach (var name in new[] { "Later", "Sooner" })
        {
            var e = catalog.LoadAll().Entries.Single(x => x.Name == name);
            e.Enabled = false;
            catalog.Save(e);
        }
        var none = await orch.RunAsync(new RunOptions(), CancellationToken.None);
        Assert.Contains("No app is due. Next check: no enabled app has a next check", none.Notes);

        // A named run that finds nothing is not an empty scheduled run.
        var named = await orch.RunAsync(new RunOptions { Names = new[] { "Missing" } }, CancellationToken.None);
        Assert.DoesNotContain(named.Notes, n => n.StartsWith(RunOrchestrator.NothingDuePrefix, StringComparison.Ordinal));
    }

    private sealed class RecordingJobSink : IJobSink
    {
        public Dictionary<string, string?> Completed { get; } = new();
        public IJobHandle Begin(string title, string? category = null) => new Handle(this, title);

        private sealed class Handle : IJobHandle
        {
            private readonly RecordingJobSink _sink;
            private readonly string _title;
            public Handle(RecordingJobSink sink, string title) { _sink = sink; _title = title; }
            public CancellationToken Token => CancellationToken.None;
            public bool IsCompleted { get; private set; }
            public void SetStatus(string status) { }
            public void SetProgress(int percent) { }
            public void SetDetail(string label, string value) { }
            public void Complete(string? finalStatus = null) { IsCompleted = true; lock (_sink.Completed) _sink.Completed[_title] = finalStatus; }
            public void Fail(string error) => IsCompleted = true;
            public void Stopped(string status) => IsCompleted = true;
        }
    }

    [Fact]
    public async Task A_service_down_at_its_slot_runs_inside_the_grace_and_a_new_schedule_does_not_fire()
    {
        AddApp("Late");
        AddApp("Fresh", new ScheduleSpec { Frequency = ScheduleFrequency.Daily, At = "03:00", ConfiguredAt = DateTimeOffset.UtcNow.AddDays(3) });
        var store = new JsonStateStore(_cfg.Paths.StatePath);
        var orch = Build(store, new FakeStage(StageNames.Discover, _ => StageOutcome.Ok()));
        var slot = ScheduleEvaluator.LastSlot(DailySpec, DateTimeOffset.UtcNow.AddDays(2))!.Value;
        _now = slot.AddHours(2);
        Assert.Equal(new[] { "Late" }, orch.DueNow());
        _now = slot.AddHours(7);
        Assert.Empty(orch.DueNow());
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Pins_hold_an_app_or_skip_a_version_and_a_named_run_ignores_the_hold()
    {
        AddApp("Frozen", new ScheduleSpec());
        AddApp("Skips", new ScheduleSpec(), minAge: 1);
        var store = new JsonStateStore(_cfg.Paths.StatePath);
        var pins = new PinStore(_cfg.Paths.StatePath);
        pins.Add("Frozen", "*");
        pins.Add("Skips", "2.0");
        var seen = new Dictionary<string, (IReadOnlyList<string> Skipped, int Age)>();
        var discover = new FakeStage(StageNames.Discover, ctx => { lock (seen) seen[ctx.Entry.Name] = (ctx.SkippedVersions, ctx.MinReleaseAgeDays); return StageOutcome.Ok(); });
        var orch = Build(store, discover, pins);
        _now = DateTimeOffset.UtcNow;

        Assert.Equal(new[] { "Skips" }, orch.DueNow());
        var run = await orch.RunAsync(new RunOptions(), CancellationToken.None);
        Assert.Contains(run.Notes, n => n.StartsWith("Frozen is pinned"));
        Assert.Equal(new[] { "2.0" }, seen["Skips"].Skipped);
        Assert.Equal(3, seen["Skips"].Age);                        // the global 3 days beats the app's 1

        await orch.RunAsync(new RunOptions { Names = new[] { "Frozen" } }, CancellationToken.None);
        Assert.True(seen.ContainsKey("Frozen"));
    }
}
