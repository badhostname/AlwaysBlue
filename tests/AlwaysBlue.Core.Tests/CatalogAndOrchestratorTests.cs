using System.Text.Json;
using AlwaysBlue.Catalog;
using AlwaysBlue.Config;
using AlwaysBlue.Logging;
using AlwaysBlue.Pipeline;
using AlwaysBlue.State;
using Xunit;

namespace AlwaysBlue.Tests;

public class CatalogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ab-catalog-" + Guid.NewGuid().ToString("N"));

    public CatalogTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } }

    [Fact]
    public void Repository_catalog_entries_are_valid()
    {
        var repo = RepoLocator.FindRepoRoot();
        Assert.NotNull(repo);
        var result = new CatalogStore(Path.Combine(repo!, "catalog")).LoadAll();
        Assert.False(result.HasErrors, string.Join(Environment.NewLine, result.Issues.Select(i => $"{i.Entry} {i.FieldPath}: {i.Message}")));
        Assert.Contains(result.Entries, e => e.Name == "NotepadPlusPlus");
    }

    [Fact]
    public void Name_must_match_file_name_and_schedule_must_parse()
    {
        File.WriteAllText(Path.Combine(_dir, "Foo.json"), "{ \"Name\": \"Bar\", \"Source\": { \"App\": \"Bar\" }, \"Schedule\": { \"Every\": \"daily\" } }");
        var result = new CatalogStore(_dir).LoadAll();
        Assert.Empty(result.Entries);
        Assert.Contains(result.Issues, i => i.FieldPath == "Name" && i.Severity == "Error");
        Assert.Contains(result.Issues, i => i.FieldPath == "Schedule.Every" && i.Severity == "Error");
    }

    [Fact]
    public void Invalid_json_is_an_issue_not_an_exception()
    {
        File.WriteAllText(Path.Combine(_dir, "Broken.json"), "{ not json");
        var result = new CatalogStore(_dir).LoadAll();
        Assert.Single(result.Issues);
        Assert.Equal("Broken", result.Issues[0].Entry);
    }

    [Fact]
    public void Save_then_load_round_trips_enums_as_strings()
    {
        var store = new CatalogStore(_dir);
        store.Save(new CatalogEntry { Name = "Sample", DisplayName = "Sample", Source = new SourceSpec { Provider = ProviderKind.AlwaysBlue, App = "Sample" }, Packaging = new PackagingSpec { Enabled = false } });
        var text = File.ReadAllText(Path.Combine(_dir, "Sample.json"));
        Assert.Contains("\"Provider\": \"AlwaysBlue\"", text);
        var loaded = store.LoadAll();
        Assert.Single(loaded.Entries);
        Assert.Equal(ProviderKind.AlwaysBlue, loaded.Entries[0].Source.Provider);
    }
}

/// <summary>A stage whose behaviour the test scripts per app.</summary>
internal sealed class FakeStage : IStage
{
    private readonly Func<AppRunContext, StageOutcome> _fn;
    public string Name { get; }
    public int Calls;
    public int MaxConcurrent;
    private int _active;

    public FakeStage(string name, Func<AppRunContext, StageOutcome> fn) { Name = name; _fn = fn; }

    public async Task<StageOutcome> ExecuteAsync(AppRunContext ctx, IProgress<StageEvent> progress, CancellationToken ct)
    {
        Interlocked.Increment(ref Calls);
        var now = Interlocked.Increment(ref _active);
        if (now > MaxConcurrent) MaxConcurrent = now;
        try
        {
            await Task.Delay(30, ct);
            var outcome = _fn(ctx);
            // A real Discover leaves a candidate behind; the fake does the same so the app counts as updated.
            if (Name == StageNames.Discover && outcome.Status == StageOutcomeStatus.Succeeded && ctx.Candidate is null)
                ctx.Candidate = new VersionCandidate { Version = "1.0", Uri = "https://example.invalid/app.msi", Provider = "Fake" };
            return outcome;
        }
        finally { Interlocked.Decrement(ref _active); }
    }
}

public class OrchestratorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ab-orch-" + Guid.NewGuid().ToString("N"));
    private readonly string _catalogDir;
    private readonly AlwaysBlueConfig _cfg;
    private readonly MemoryLog _log = new();

    public OrchestratorTests()
    {
        _catalogDir = Path.Combine(_root, "catalog");
        Directory.CreateDirectory(_catalogDir);
        var cfgPath = Path.Combine(_root, "alwaysblue.json");
        File.WriteAllText(cfgPath, JsonSerializer.Serialize(new { Paths = new { DataRoot = _root, CatalogPath = _catalogDir }, Features = new { ParallelDiscovery = 3 } }));
        _cfg = AlwaysBlueConfig.Load(cfgPath);
    }

    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch (IOException) { } }

    private void AddApp(string name, int priority = 100, bool enabled = true)
        => new CatalogStore(_catalogDir).Save(new CatalogEntry { Name = name, DisplayName = name, Enabled = enabled, Priority = priority, Source = new SourceSpec { App = name }, Packaging = new PackagingSpec { Enabled = false } });

    private RunOrchestrator Build(IStateStore store, params IStage[] overrides)
    {
        IStage Stage(string n) => overrides.FirstOrDefault(s => s.Name == n) ?? new FakeStage(n, _ => StageOutcome.Ok());
        var stages = StageNames.Order.Select(Stage).ToList();
        return new RunOrchestrator(_cfg, new CatalogStore(_catalogDir), store, stages, NullJobSink.Instance, _log);
    }

    [Fact]
    public async Task A_failing_app_does_not_stop_the_others()
    {
        AddApp("Good"); AddApp("Bad"); AddApp("AlsoGood");
        var store = new JsonStateStore(_cfg.Paths.StatePath);
        var discover = new FakeStage(StageNames.Discover, ctx => ctx.Entry.Name == "Bad"
            ? throw new AlwaysBlueException(ErrorClass.Provider, ErrorCodes.ProviderEmpty, "nothing came back")
            : StageOutcome.Ok("1.0"));
        var run = await Build(store, discover).RunAsync(new RunOptions(), CancellationToken.None);

        Assert.Equal(3, run.Apps.Count);
        Assert.Equal(1, run.Failed);
        Assert.Equal(1, run.ExitCode);
        var bad = run.Apps.Single(a => a.Name == "Bad");
        Assert.Equal(StageNames.Discover, bad.FailedStage);
        Assert.Equal(ErrorCodes.ProviderEmpty, bad.ErrorCode);
        Assert.Equal(StageStatus.Failed, bad.Stages[StageNames.Discover]);
        Assert.All(run.Apps.Where(a => a.Name != "Bad"), a => Assert.Equal(AppOutcome.Succeeded, a.Outcome));

        var badState = store.GetApp("Bad");
        Assert.Equal(1, badState.ConsecutiveFailures);
        Assert.NotNull(badState.NextCheckUtc);
        Assert.Equal(ErrorCodes.ProviderEmpty, badState.LastErrorCode);
    }

    [Fact]
    public async Task A_network_error_in_Acquire_is_retried_but_other_errors_are_not()
    {
        AddApp("Flaky"); AddApp("Broken");
        var store = new JsonStateStore(_cfg.Paths.StatePath);
        var flakyCalls = 0;
        var acquire = new FakeStage(StageNames.Acquire, ctx => ctx.Entry.Name == "Flaky"
            ? (Interlocked.Increment(ref flakyCalls) < 3 ? throw new AlwaysBlueException(ErrorClass.Transient, ErrorCodes.TransientHttp, "503") : StageOutcome.Ok())
            : throw new AlwaysBlueException(ErrorClass.Integrity, "AB3001", "hash mismatch"));
        IStage Stage(string n) => n == StageNames.Acquire ? acquire : new FakeStage(n, _ => StageOutcome.Ok());
        var orch = new RunOrchestrator(_cfg, new CatalogStore(_catalogDir), store, StageNames.Order.Select(Stage).ToList(), NullJobSink.Instance, _log)
        {
            TransientRetryDelays = new[] { TimeSpan.Zero, TimeSpan.Zero },
        };
        var run = await orch.RunAsync(new RunOptions(), CancellationToken.None);

        Assert.Equal(AppOutcome.Succeeded, run.Apps.Single(a => a.Name == "Flaky").Outcome);
        Assert.Equal(3, flakyCalls);
        Assert.Equal(AppOutcome.Failed, run.Apps.Single(a => a.Name == "Broken").Outcome);
        Assert.Equal(4, acquire.Calls);
    }

    [Fact]
    public async Task Three_provider_failures_mark_the_app_degraded()
    {
        AddApp("Flaky");
        var store = new JsonStateStore(_cfg.Paths.StatePath);
        var discover = new FakeStage(StageNames.Discover, _ => throw new AlwaysBlueException(ErrorClass.Provider, ErrorCodes.ProviderFailed, "boom"));
        var orch = Build(store, discover);
        for (var i = 0; i < 3; i++) await orch.RunAsync(new RunOptions { Force = true }, CancellationToken.None);
        Assert.True(store.GetApp("Flaky").Degraded);
    }

    [Fact]
    public async Task Discover_and_Acquire_overlap_but_Package_is_serialized()
    {
        for (var i = 0; i < 6; i++) AddApp($"App{i}");
        var store = new JsonStateStore(_cfg.Paths.StatePath);
        var discover = new FakeStage(StageNames.Discover, _ => StageOutcome.Ok());
        var package = new FakeStage(StageNames.Package, _ => StageOutcome.Ok());
        await Build(store, discover, package).RunAsync(new RunOptions(), CancellationToken.None);
        Assert.True(discover.MaxConcurrent > 1, $"discover max concurrency was {discover.MaxConcurrent}");
        Assert.Equal(1, package.MaxConcurrent);
        Assert.Equal(6, package.Calls);
    }

    [Fact]
    public async Task StopsPipeline_outcome_ends_the_app_as_NothingNew()
    {
        AddApp("Current");
        var store = new JsonStateStore(_cfg.Paths.StatePath);
        var discover = new FakeStage(StageNames.Discover, _ => StageOutcome.Skip("Already at 1.0") with { StopsPipeline = true });
        var acquire = new FakeStage(StageNames.Acquire, _ => StageOutcome.Ok());
        var run = await Build(store, discover, acquire).RunAsync(new RunOptions(), CancellationToken.None);
        Assert.Equal(AppOutcome.NothingNew, run.Apps[0].Outcome);
        Assert.Equal(0, acquire.Calls);
        Assert.Equal(0, run.ExitCode);
    }

    [Fact]
    public async Task StopAfter_runs_only_up_to_that_stage_and_Names_ignore_schedule()
    {
        AddApp("One");
        var store = new JsonStateStore(_cfg.Paths.StatePath);
        var s = store.GetApp("One"); s.NextCheckUtc = DateTimeOffset.UtcNow.AddDays(1); store.SaveApp(s);

        var acquire = new FakeStage(StageNames.Acquire, _ => StageOutcome.Ok());
        var package = new FakeStage(StageNames.Package, _ => StageOutcome.Ok());
        var orch = Build(store, acquire, package);

        var scheduled = await orch.RunAsync(new RunOptions(), CancellationToken.None);
        Assert.Empty(scheduled.Apps);

        var named = await orch.RunAsync(new RunOptions { Names = new[] { "One" }, StopAfter = StageNames.Acquire }, CancellationToken.None);
        Assert.Single(named.Apps);
        Assert.Equal(1, acquire.Calls);
        Assert.Equal(0, package.Calls);
    }

    [Fact]
    public async Task Second_run_while_locked_is_fatal_exit_2()
    {
        AddApp("One");
        var store = new JsonStateStore(_cfg.Paths.StatePath);
        using var held = store.AcquireRunLock(TimeSpan.FromMinutes(5));
        var run = await Build(store).RunAsync(new RunOptions(), CancellationToken.None);
        Assert.NotNull(run.FatalError);
        Assert.Equal(2, run.ExitCode);
    }

    [Fact]
    public async Task Cancellation_stops_apps_without_marking_them_failed()
    {
        for (var i = 0; i < 4; i++) AddApp($"Slow{i}");
        var store = new JsonStateStore(_cfg.Paths.StatePath);
        using var cts = new CancellationTokenSource();
        var discover = new FakeStage(StageNames.Discover, _ => { cts.Cancel(); return StageOutcome.Ok(); });
        var run = await Build(store, discover).RunAsync(new RunOptions(), cts.Token);
        Assert.Equal(0, run.Failed);
        Assert.Contains(run.Apps, a => a.Outcome == AppOutcome.Stopped);
    }

    [Fact]
    public async Task Priority_orders_and_MaxAppsPerRun_caps()
    {
        AddApp("Z", priority: 1); AddApp("A", priority: 50); AddApp("M", priority: 100);
        _cfg.Scheduling.MaxAppsPerRun = 2;
        var order = new List<string>();
        var store = new JsonStateStore(_cfg.Paths.StatePath);
        var discover = new FakeStage(StageNames.Discover, ctx => { lock (order) order.Add(ctx.Entry.Name); return StageOutcome.Ok(); });
        _cfg.Features.ParallelDiscovery = 1;
        var run = await Build(store, discover).RunAsync(new RunOptions(), CancellationToken.None);
        Assert.Equal(new[] { "Z", "A" }, order);
        Assert.Equal(2, run.Apps.Count);
    }
}
