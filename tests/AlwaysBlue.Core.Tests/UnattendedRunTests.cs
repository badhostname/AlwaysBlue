// What a run does on its own when nobody is watching: a crashed run is retried, a hung stage is stopped, a fatal
// error ends the run, the Event Log gets one id per outcome, and the configuration says whether the service may start.
using System.Text.Json;
using AlwaysBlue.Catalog;
using AlwaysBlue.Config;
using AlwaysBlue.Logging;
using AlwaysBlue.Pipeline;
using AlwaysBlue.Scheduling;
using AlwaysBlue.State;
using Xunit;

namespace AlwaysBlue.Tests;

public sealed class UnattendedRunTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ab-unatt-" + Guid.NewGuid().ToString("N"));
    private readonly string _catalogDir;
    private readonly AlwaysBlueConfig _cfg;
    private readonly MemoryLog _log = new();
    private DateTimeOffset _now = DateTimeOffset.UtcNow;

    public UnattendedRunTests()
    {
        _catalogDir = Path.Combine(_root, "catalog");
        Directory.CreateDirectory(_catalogDir);
        var cfgPath = Path.Combine(_root, "alwaysblue.json");
        File.WriteAllText(cfgPath, JsonSerializer.Serialize(new { Paths = new { DataRoot = _root, CatalogPath = _catalogDir } }));
        _cfg = AlwaysBlueConfig.Load(cfgPath);
    }

    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch (IOException) { } }

    private static readonly ScheduleSpec DailySpec = new() { Frequency = ScheduleFrequency.Daily, At = "03:00", Grace = "PT6H" };

    private void AddApp(string name, ScheduleSpec? schedule = null)
        => new CatalogStore(_catalogDir).Save(new CatalogEntry
        {
            Name = name, DisplayName = name, Source = new SourceSpec { App = name }, Packaging = new PackagingSpec { Enabled = false }, Schedule = schedule ?? DailySpec,
        });

    private RunOrchestrator Build(IStateStore store, IStage? discover = null, TimeSpan? stageTimeout = null)
    {
        IStage Stage(string n) => n == StageNames.Discover && discover is not null ? discover : new FakeStage(n, _ => StageOutcome.Ok());
        return new RunOrchestrator(_cfg, new CatalogStore(_catalogDir), store, StageNames.Order.Select(Stage).ToList(), NullJobSink.Instance, _log)
        {
            Clock = () => _now,
            TransientRetryDelays = Array.Empty<TimeSpan>(),
            StageTimeout = stageTimeout ?? TimeSpan.Zero,
        };
    }

    [Fact]
    public async Task An_app_a_dead_run_left_marked_as_running_gets_its_slot_back_and_is_retried()
    {
        AddApp("App");
        var store = new JsonStateStore(_cfg.Paths.StatePath);
        var slot = ScheduleEvaluator.LastSlot(DailySpec, DateTimeOffset.UtcNow.AddDays(1))!.Value;
        _now = slot.AddMinutes(1);
        // What a run writes before its stages, then never cleared: the process died.
        var s = store.GetApp("App");
        s.LastRunUtc = _now;
        s.RunInProgress = "dead-run";
        s.PreviousRunUtc = null;
        s.RunSlotUtc = slot;
        store.SaveApp(s);
        var orch = Build(store);

        // "Already ran in this slot" would hide it forever; the tick's DueNow puts it right (the lock is free).
        _now = slot.AddMinutes(2);
        Assert.Empty(orch.DueNow());                              // recovered, now waiting 15 minutes to retry
        var after = store.GetApp("App");
        Assert.Null(after.RunInProgress);
        Assert.Null(after.LastRunUtc);
        Assert.Equal(1, after.SlotFailures);
        Assert.Equal(ErrorCodes.FatalInterrupted, after.LastFailure!.Code);
        Assert.Contains(_log.Entries, l => l.Level == LogLevel.Warn && l.Message.Contains("did not finish") && l.Message.Contains("crash"));

        _now = slot.AddMinutes(20);
        Assert.Equal(new[] { "App" }, orch.DueNow());             // retry 1 of 2
        var run = await orch.RunAsync(new RunOptions(), CancellationToken.None);
        Assert.Equal(AppOutcome.Succeeded, Assert.Single(run.Apps).Outcome);
        var done = store.GetApp("App");
        Assert.Null(done.RunInProgress);
        Assert.Equal(0, done.SlotFailures);
        Assert.NotNull(done.LastFailure);                        // the crash stays on record after the success
    }

    [Fact]
    public async Task A_stage_that_hangs_is_stopped_and_counts_as_a_transient_failure()
    {
        AddApp("App");
        var store = new JsonStateStore(_cfg.Paths.StatePath);
        var hang = new HangingStage(StageNames.Discover);
        var run = await Build(store, hang, stageTimeout: TimeSpan.FromMilliseconds(300)).RunAsync(new RunOptions { Names = new[] { "App" } }, CancellationToken.None);
        var app = Assert.Single(run.Apps);
        Assert.Equal(AppOutcome.Failed, app.Outcome);
        Assert.Equal(ErrorCodes.TransientTimeout, app.ErrorCode);
        Assert.Contains("did not finish within", app.Error);
        Assert.True(hang.SawCancellation);
    }

    [Fact]
    public async Task A_fatal_app_failure_ends_the_run_with_exit_code_2()
    {
        foreach (var n in new[] { "A", "B", "C", "D" }) AddApp(n);
        var store = new JsonStateStore(_cfg.Paths.StatePath);
        var discover = new FakeStage(StageNames.Discover, ctx => ctx.Entry.Name == "A"
            ? throw new AlwaysBlueException(ErrorClass.Fatal, ErrorCodes.FatalConfig, "Wrapp.Packager module not found")
            : StageOutcome.Ok("1.0"));
        var run = await Build(store, discover).RunAsync(new RunOptions { Force = true }, CancellationToken.None);
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("AB9001", run.FatalError);
        Assert.Equal(AppOutcome.Failed, run.Apps.Single(a => a.Name == "A").Outcome);
        Assert.Contains(_log.Entries, l => l.Level == LogLevel.Error && l.Message.Contains("the run ends"));
    }

    [Fact]
    public void Event_ids_name_the_outcome_and_the_error_class()
    {
        Assert.Equal((EventIds.RunStarted, EventKind.Information), EventIds.Classify(LogLevel.Info, "Run 1: 3 app(s) due of 10 in the catalog", "Run"));
        Assert.Equal((EventIds.RunFinished, EventKind.Information), EventIds.Classify(LogLevel.Info, "Run 1 finished: 3 succeeded, 0 nothing new, 0 skipped, 0 failed", "Run"));
        Assert.Equal((EventIds.RunFinishedWithFailures, EventKind.Warning), EventIds.Classify(LogLevel.Warn, "Run 1 finished: 2 succeeded, 0 nothing new, 0 skipped, 1 failed", "Run"));
        Assert.Equal((EventIds.RunNotStarted, EventKind.Warning), EventIds.Classify(LogLevel.Warn, "Another run holds the lock (PKG01|123|...)", "Run"));
        Assert.Equal((EventIds.ConfigurationInvalid, EventKind.Error), EventIds.Classify(LogLevel.Error, "Invalid configuration: Scheduling.TickEvery 'x' is not an ISO 8601 duration", "Run"));
        Assert.Equal((EventIds.ConfigurationInvalid, EventKind.Error), EventIds.Classify(LogLevel.Error, "The service did not start: the configuration is invalid for unattended runs: ...", "Service"));
        Assert.Equal((EventIds.CrashRecovered, EventKind.Warning), EventIds.Classify(LogLevel.Warn, "App: run x did not finish it (a crash or a kill); its slot is retried", "Run"));
        Assert.Equal((EventIds.ServiceStarted, EventKind.Information), EventIds.Classify(LogLevel.Info, "AlwaysBlue service started; looking for due apps every 00:01:00", "Service"));
        Assert.Equal((EventIds.ServiceStopping, EventKind.Information), EventIds.Classify(LogLevel.Info, "AlwaysBlue service stopping", "Service"));
        Assert.Equal((EventIds.ServiceRunStopped, EventKind.Warning), EventIds.Classify(LogLevel.Warn, "Run 1 stopped after 180 minutes (Scheduling.MaxRuntimeMinutes); its apps retry in their slots", "Service"));
        Assert.Equal((3300, EventKind.Error), EventIds.Classify(LogLevel.Error, "App Acquire failed [AB3002]: SHA256 differs", "Acquire"));
        Assert.Equal((3100, EventKind.Warning), EventIds.Classify(LogLevel.Warn, "App Discover: timed out [AB1002]; trying again in 15s", "Discover"));
        Assert.Equal((3900, EventKind.Error), EventIds.Classify(LogLevel.Error, "App: fatal [AB9001]: no module; the run ends", "Package"));
        Assert.Equal((EventIds.Error, EventKind.Error), EventIds.Classify(LogLevel.Error, "something else broke", "X"));
        Assert.Equal((EventIds.Warning, EventKind.Warning), EventIds.Classify(LogLevel.Warn, "a plain warning", "X"));
        Assert.Null(EventIds.Classify(LogLevel.Info, "App: provider reports 1.0", "Discover"));
        Assert.Null(EventIds.Classify(LogLevel.Verbose, "[AB3002] chatter", "Acquire"));
    }

    [Fact]
    public void The_configuration_says_when_the_service_cannot_run_unattended()
    {
        var cfg = new AlwaysBlueConfig();
        cfg.Features.Publish = true;
        cfg.Tenants.Add(new TenantConfig { Key = "t1", Name = "Contoso", AuthFlow = "Interactive" });
        cfg.Tenants.Add(new TenantConfig { Key = "t2", AuthFlow = "ClientCert", CertThumbprint = new string('A', 40), ClientId = "c" });
        var issue = Assert.Single(cfg.UnattendedIssues());
        Assert.Contains("t1 (Contoso) signs in with Interactive", issue);
        cfg.Features.Publish = false;
        Assert.Empty(cfg.UnattendedIssues());
        cfg.Scheduling.StageTimeoutMinutes = 0;
        cfg.Retention.MinFreeSpaceGB = -1;
        Assert.Contains(cfg.Validate(), i => i.Contains("StageTimeoutMinutes"));
        Assert.Contains(cfg.Validate(), i => i.Contains("MinFreeSpaceGB"));
    }

    [Fact]
    public void The_free_space_floor_and_the_rolling_log()
    {
        Assert.Null(AcquireStage.FreeSpaceShortfall(_root, 1_000_000, 0));
        Assert.Null(AcquireStage.FreeSpaceShortfall(@"\\server\share\x", 1, 5));
        // A floor larger than any drive: the shortfall is reported, never an exception.
        Assert.True(AcquireStage.FreeSpaceShortfall(_root, 0, 1_000_000) > 0);

        var log = Path.Combine(_root, "AlwaysBlue.log");
        File.WriteAllText(log, "now");
        File.WriteAllText(Path.Combine(_root, "AlwaysBlue.1.log"), "one");
        File.WriteAllText(Path.Combine(_root, "AlwaysBlue.5.log"), "five");
        CmTraceFileLog.Roll(log);
        Assert.False(File.Exists(log));
        Assert.Equal("now", File.ReadAllText(Path.Combine(_root, "AlwaysBlue.1.log")));
        Assert.Equal("one", File.ReadAllText(Path.Combine(_root, "AlwaysBlue.2.log")));
        Assert.False(File.Exists(Path.Combine(_root, "AlwaysBlue.5.log")));
        Assert.Equal((EventIds.RunNotStarted, EventKind.Warning), EventIds.Classify(LogLevel.Warn, "Another run holds the lock", "Run"));
    }

    private sealed class HangingStage : IStage
    {
        public string Name { get; }
        public bool SawCancellation;
        public HangingStage(string name) => Name = name;
        public async Task<StageOutcome> ExecuteAsync(AppRunContext ctx, IProgress<StageEvent> progress, CancellationToken ct)
        {
            try { await Task.Delay(TimeSpan.FromMinutes(5), ct); }
            catch (OperationCanceledException) { SawCancellation = true; throw; }
            return StageOutcome.Ok();
        }
    }
}
