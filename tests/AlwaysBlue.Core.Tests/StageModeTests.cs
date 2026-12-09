// Runs that start at a stage: the version and what earlier stages recorded come from the state and are checked
// against the disk; Discover never runs; the stages before the requested one are marked "not requested".
using System.Text.Json;
using AlwaysBlue.Catalog;
using AlwaysBlue.Config;
using AlwaysBlue.Logging;
using AlwaysBlue.Pipeline;
using AlwaysBlue.State;
using Xunit;

namespace AlwaysBlue.Tests;

public sealed class StageModeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ab-mode-" + Guid.NewGuid().ToString("N"));
    private readonly string _catalogDir;
    private readonly AlwaysBlueConfig _cfg;
    private readonly MemoryLog _log = new();

    public StageModeTests()
    {
        _catalogDir = Path.Combine(_root, "catalog");
        Directory.CreateDirectory(_catalogDir);
        var cfgPath = Path.Combine(_root, "alwaysblue.json");
        File.WriteAllText(cfgPath, JsonSerializer.Serialize(new { Paths = new { DataRoot = _root, CatalogPath = _catalogDir } }));
        _cfg = AlwaysBlueConfig.Load(cfgPath);
        new CatalogStore(_catalogDir).Save(new CatalogEntry { Name = "App", DisplayName = "App", Source = new SourceSpec { App = "App" }, Packaging = new PackagingSpec { Enabled = true, TemplateBundle = "x" } });
    }

    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch (IOException) { } }

    /// <summary>A state with 1.0 downloaded (a real file, hashed) and bundled (a real Script\Config.json).</summary>
    private JsonStateStore StateWithVersion(bool bundle = true)
    {
        var store = new JsonStateStore(_cfg.Paths.StatePath);
        var dl = Directory.CreateDirectory(Path.Combine(_cfg.Paths.WorkPath, "Downloads", "App", "1.0")).FullName;
        var file = Path.Combine(dl, "setup.msi");
        File.WriteAllText(file, "installer bytes");
        var s = store.GetApp("App");
        s.CurrentVersion = "1.0";
        var vs = s.GetOrAddVersion("1.0");
        vs.Uri = "https://x/setup.msi";
        vs.Filename = "setup.msi";
        vs.DownloadPath = file;
        vs.Sha256 = DownloadChecker.Sha256Async(file, CancellationToken.None).GetAwaiter().GetResult();
        vs.Size = 15;
        vs.Stages[StageNames.Acquire] = new StageRecord { Status = StageStatus.Succeeded };
        if (bundle)
        {
            var b = Directory.CreateDirectory(Path.Combine(_cfg.Paths.WorkPath, "Bundles", "App", "1_0", "Script")).Parent!.FullName;
            File.WriteAllText(Path.Combine(b, "Script", "Config.json"), "{}");
            vs.BundlePath = b;
            vs.Stages[StageNames.Prepare] = new StageRecord { Status = StageStatus.Succeeded };
        }
        store.SaveApp(s);
        return store;
    }

    private (RunOrchestrator Orchestrator, Dictionary<string, FakeStage> Stages, List<StageEvent> Events) Build(IStateStore store, Func<AppRunContext, StageOutcome>? body = null)
    {
        var stages = StageNames.Order.ToDictionary(n => n, n => new FakeStage(n, body ?? (_ => StageOutcome.Ok())));
        var events = new List<StageEvent>();
        var orch = new RunOrchestrator(_cfg, new CatalogStore(_catalogDir), store, stages.Values.Cast<IStage>().ToList(), NullJobSink.Instance, _log) { TransientRetryDelays = Array.Empty<TimeSpan>() };
        orch.StageEvent += e => { lock (events) events.Add(e); };
        return (orch, stages, events);
    }

    [Fact]
    public async Task Starting_at_Prepare_skips_Discover_and_Acquire_and_works_from_the_recorded_download()
    {
        var store = StateWithVersion();
        AppRunContext? seen = null;
        var (orch, stages, events) = Build(store, ctx => { seen ??= ctx; return StageOutcome.Ok(); });
        var run = await orch.RunAsync(new RunOptions { Names = new[] { "App" }, StartAt = StageNames.Prepare, StopAfter = StageNames.Package }, CancellationToken.None);

        var app = Assert.Single(run.Apps);
        Assert.Equal(AppOutcome.Succeeded, app.Outcome);
        Assert.Equal("1.0", app.Version);
        Assert.Equal(0, stages[StageNames.Discover].Calls);
        Assert.Equal(0, stages[StageNames.Acquire].Calls);
        Assert.Equal(1, stages[StageNames.Prepare].Calls);
        Assert.Equal(1, stages[StageNames.Package].Calls);
        Assert.Equal(0, stages[StageNames.Publish].Calls);
        Assert.Equal(StageStatus.Skipped, app.Stages[StageNames.Discover]);
        Assert.Contains(events, e => e.Stage == StageNames.Acquire && e.Kind == StageKind.Skip && e.Detail!.Contains("not requested"));
        Assert.NotNull(seen);
        Assert.Equal("1.0", seen!.Candidate!.Version);
        Assert.Equal("https://x/setup.msi", seen.Candidate.Uri);
        Assert.NotNull(seen.Artifact);
        Assert.Equal(seen.VersionState!.Sha256, seen.Artifact!.Sha256);
        Assert.True(seen.Options.Force);                        // the stages from Prepare on are redone
    }

    [Fact]
    public async Task Publishing_a_version_takes_its_bundle_from_disk_and_refuses_a_version_the_state_lacks()
    {
        var store = StateWithVersion();
        AppRunContext? seen = null;
        var (orch, stages, _) = Build(store, ctx => { seen ??= ctx; return StageOutcome.Ok(); });
        var run = await orch.RunAsync(new RunOptions { Names = new[] { "App" }, StartAt = StageNames.Publish, Version = "1.0" }, CancellationToken.None);
        Assert.Equal(AppOutcome.Succeeded, Assert.Single(run.Apps).Outcome);
        Assert.Equal(1, stages[StageNames.Publish].Calls);
        Assert.Equal(0, stages[StageNames.Package].Calls);
        Assert.Equal(Path.Combine(_cfg.Paths.WorkPath, "Bundles", "App", "1_0"), seen!.BundlePath);

        var unknown = await orch.RunAsync(new RunOptions { Names = new[] { "App" }, StartAt = StageNames.Publish, Version = "9.9" }, CancellationToken.None);
        var failed = Assert.Single(unknown.Apps);
        Assert.Equal(AppOutcome.Failed, failed.Outcome);
        Assert.Equal(ErrorCodes.ValidationCatalog, failed.ErrorCode);
        Assert.Contains("known: 1.0", failed.Error);
    }

    [Fact]
    public async Task A_download_that_changed_on_disk_stops_a_rebuild_and_a_missing_bundle_stops_a_publish()
    {
        var store = StateWithVersion(bundle: false);
        var (orch, _, _) = Build(store);
        var noBundle = await orch.RunAsync(new RunOptions { Names = new[] { "App" }, StartAt = StageNames.Package }, CancellationToken.None);
        Assert.Equal(ErrorCodes.ValidationBundle, Assert.Single(noBundle.Apps).ErrorCode);

        File.WriteAllText(store.GetApp("App").Versions["1.0"].DownloadPath!, "tampered");
        var changed = await orch.RunAsync(new RunOptions { Names = new[] { "App" }, StartAt = StageNames.Prepare }, CancellationToken.None);
        var app = Assert.Single(changed.Apps);
        Assert.Equal(ErrorCodes.IntegritySha256, app.ErrorCode);
        Assert.Contains("start at Acquire", app.Error);
    }

    [Fact]
    public async Task The_options_are_checked_before_anything_runs()
    {
        Assert.Contains("needs the app's name", new RunOptions { StartAt = StageNames.Prepare }.Problem());
        Assert.Contains("must be one of", new RunOptions { Names = new[] { "App" }, StartAt = StageNames.Discover }.Problem());
        Assert.Contains("comes before", new RunOptions { Names = new[] { "App" }, StartAt = StageNames.Package, StopAfter = StageNames.Acquire }.Problem());
        Assert.Contains("needs StartAt", new RunOptions { Names = new[] { "App" }, Version = "1.0" }.Problem());
        Assert.Null(new RunOptions { Names = new[] { "App" }, StartAt = StageNames.Acquire, StopAfter = StageNames.Acquire }.Problem());
        var (orch, stages, _) = Build(new JsonStateStore(_cfg.Paths.StatePath));
        var run = await orch.RunAsync(new RunOptions { StartAt = StageNames.Prepare }, CancellationToken.None);
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("needs the app's name", run.FatalError);
        Assert.All(stages.Values, s => Assert.Equal(0, s.Calls));
    }
}
