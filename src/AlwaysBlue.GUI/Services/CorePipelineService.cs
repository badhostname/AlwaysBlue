// AlwaysBlue: the GUI's door into AlwaysBlue.Core. One pipeline (runspace
// pool, catalog, state, orchestrator) built lazily on first use; every run
// and every app inside it becomes a card on the BackgroundJobTracker, the way
// Unwrapped's syncs do; Core's log lines land in AppLogger. The catalog
// tooling (previews, new entries, new app functions, bundle inspection) goes
// through the same runspace pool to the PowerShell cmdlets.
using AlwaysBlue.Catalog;
using AlwaysBlue.Config;
using AlwaysBlue.Logging;
using AlwaysBlue.Models;
using AlwaysBlue.Pipeline;
using AlwaysBlue.State;

namespace AlwaysBlue.Services;

/// <summary>Core's IAbLog over the app logger, so one Logs view shows everything.</summary>
public sealed class AppLoggerSink : IAbLog
{
    public void Info(string message, string? component = null) => AppLogger.Info(Prefix(component) + message);
    public void Warn(string message, string? component = null) => AppLogger.Warn(Prefix(component) + message);
    public void Error(string message, string? component = null) => AppLogger.Error(Prefix(component) + message);
    public void Exception(string context, Exception ex, string? component = null) => AppLogger.Exception(Prefix(component) + context, ex);
    private static string Prefix(string? component) => string.IsNullOrEmpty(component) ? "" : $"[{component}] ";
}

/// <summary>
/// Core's IJobSink over the BackgroundJobTracker. A run is one card; each app
/// is a card with a JobStepTree whose steps follow the orchestrator's stage
/// events (Begin's category is "App:&lt;catalog name&gt;").
/// </summary>
public sealed class GuiJobSink : IJobSink
{
    private readonly BackgroundJobTracker _tracker;
    private readonly Dictionary<string, (JobStepTree Tree, List<JobStep> Steps)> _trees = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    public GuiJobSink(BackgroundJobTracker tracker) => _tracker = tracker;

    public IJobHandle Begin(string title, string? category = null)
    {
        JobStepTree? tree = null;
        if (category is not null && category.StartsWith("App:", StringComparison.Ordinal))
        {
            tree = new JobStepTree();
            var steps = StageNames.Order.Select(tree.Add).ToList();
            lock (_gate) _trees[category[4..]] = (tree, steps);
        }
        var handle = _tracker.BeginJob(title, context: tree);
        handle.AllowStop();
        return new Handle(handle, this, category);
    }

    /// <summary>Wire to RunOrchestrator.StageEvent: moves the app's steps along.</summary>
    public void OnStageEvent(StageEvent e)
    {
        (JobStepTree Tree, List<JobStep> Steps) entry;
        lock (_gate) { if (!_trees.TryGetValue(e.App, out entry)) return; }
        var step = entry.Steps.FirstOrDefault(s => s.Title == e.Stage);
        if (step is null) return;
        DispatcherHelper.RunOnUi(() =>
        {
            switch (e.Kind)
            {
                case StageKind.Start: step.Start(); break;
                case StageKind.Progress: if (e.Detail is not null) step.StatusMessage = e.Detail; break;
                case StageKind.Success: step.Finish(StepState.Succeeded, e.Detail ?? "done"); break;
                case StageKind.Skip: step.Finish(StepState.Skipped, e.Detail ?? "skipped"); break;
                case StageKind.Fail: step.Finish(StepState.Failed, e.Detail ?? "failed"); break;
            }
        });
    }

    private void Forget(string? category)
    {
        if (category is null || !category.StartsWith("App:", StringComparison.Ordinal)) return;
        lock (_gate)
        {
            if (_trees.TryGetValue(category[4..], out var entry))
            {
                // Steps never reached stay Pending otherwise; close them so the card reads finished.
                DispatcherHelper.RunOnUi(() =>
                {
                    foreach (var s in entry.Steps.Where(s => s.State == StepState.Pending)) s.Finish(StepState.Skipped, "not reached");
                    foreach (var s in entry.Steps.Where(s => s.State == StepState.Running)) s.Finish(StepState.Failed, "stopped");
                });
                _trees.Remove(category[4..]);
            }
        }
    }

    private sealed class Handle : IJobHandle
    {
        private readonly JobHandle _h;
        private readonly GuiJobSink _owner;
        private readonly string? _category;

        public Handle(JobHandle h, GuiJobSink owner, string? category)
        {
            _h = h;
            _owner = owner;
            _category = category;
        }

        public CancellationToken Token => _h.Job?.Token ?? CancellationToken.None;
        public bool IsCompleted => _h.Job?.IsCompleted ?? true;
        public void SetStatus(string status) => _h.SetStatus(status);
        public void SetProgress(int percent) => _h.SetProgress(percent);
        public void SetDetail(string label, string value)
        {
            // Detail facts need the JobDetails card; an app card already carries its step tree.
            if (_h.Job?.Context is JobStepTree) { _h.SetStatus($"{label}: {value}"); return; }
            DispatcherHelper.RunOnUi(() => _h.SetDetail(label, value));
        }
        public void Complete(string? finalStatus = null) { _owner.Forget(_category); _h.Complete(finalStatus); }
        public void Fail(string error) { _owner.Forget(_category); _h.Fail(error); }
        public void Stopped(string status) { _owner.Forget(_category); _h.Stopped(status); }
    }
}

public sealed class CorePipelineService : IDisposable
{
    private readonly BackgroundJobTracker _tracker;
    private readonly object _gate = new();
    private Pipeline? _pipeline;
    private GuiJobSink? _sink;
    private int _running;
    // The line of runs: one goes at a time, the rest wait their turn (first come first served).
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly RunQueue _queue = new();

    public AlwaysBlueConfig Config { get; }
    public IAbLog Log { get; } = new AppLoggerSink();

    /// <summary>Raised (on a worker thread) after any run finished; Apps and Home refresh from it.</summary>
    public event Action<RunRecord>? RunFinished;

    /// <summary>Raised after the catalog changed through the GUI (an entry created, saved or deleted).</summary>
    public event Action<string>? CatalogChanged;

    public CorePipelineService(BackgroundJobTracker tracker)
    {
        _tracker = tracker;
        Config = AlwaysBlueConfig.Load();
        AppLogger.Info(Config.ConfigPath is null
            ? "Core: no alwaysblue.json found; defaults in effect"
            : $"Core: config {Config.ConfigPath}");
        AppLogger.Info($"Core: catalog {Config.Paths.ResolvedCatalogPath}; data {Config.Paths.ResolvedDataRoot}");
    }

    public bool IsRunning => Volatile.Read(ref _running) == 1;

    /// <summary>
    /// Raised (on any thread) when a run starts or ends, wherever it was
    /// started - Apps, Runs and Home refresh from it. One run goes at a time;
    /// a run asked for meanwhile waits its turn (<see cref="Queue"/>).
    /// </summary>
    public event Action<bool>? RunningChanged;

    /// <summary>Raised (on any thread) when a run joins the line, gets its turn, gives up or ends.</summary>
    public event Action? QueueChanged;

    /// <summary>The run going now and the ones waiting their turn.</summary>
    public RunQueue Queue => _queue;

    /// <summary>Whether a run naming this app goes now or waits its turn (its Run buttons are greyed out meanwhile).</summary>
    public bool IsActive(string app) => _queue.IsActive(app);

    /// <summary>
    /// Asked by the runspace host before every PowerShell call for the technician's tokens (one entry per
    /// signed-in tenant: AuthSession.BuildTokenMap). Settable before the pool opens; forwarded through a
    /// delegate so the pipeline's lazy build never races it.
    /// </summary>
    public Func<IReadOnlyList<System.Management.Automation.PSObject>?>? TokenMapProvider { get; set; }

    /// <summary>The pipeline, built on first use (opens the runspace pool; a second or two). Call off the UI thread.</summary>
    private Pipeline Pipeline
    {
        get
        {
            lock (_gate)
            {
                if (_pipeline is not null) return _pipeline;
                _sink = new GuiJobSink(_tracker);
                // The GUI's one cmdlet: Invoke-WrappTokenRefresh, which Wrapp.Packager calls mid-run (tier 1 of
                // Invoke-TokenRefreshIfNeeded) with the handle each token-map entry carries.
                _pipeline = PipelineBuilder.Build(Config, Log, _sink, host =>
                    host.Cmdlets.Add(new System.Management.Automation.Runspaces.SessionStateCmdletEntry(
                        "Invoke-WrappTokenRefresh", typeof(InvokeWrappTokenRefreshCommand), null)));
                _pipeline.Host.TokenMapProvider = () => TokenMapProvider?.Invoke();
                _pipeline.Orchestrator.StageEvent += _sink.OnStageEvent;
                return _pipeline;
            }
        }
    }

    /// <summary>
    /// The Catalog's descriptions, icons and winget list (App sets it at startup when Metadata.Enabled). Null in the
    /// test host and when metadata is off: views then show plain glyphs and no winget rows.
    /// </summary>
    public CatalogMetadata? Metadata { get; set; }

    /// <summary>The catalog folder's store. Cheap: no PowerShell involved.</summary>
    public CatalogStore CatalogStore => new(Config.Paths.ResolvedCatalogPath);

    /// <summary>The state store without opening the runspace pool (the Apps list reads it often).</summary>
    public IStateStore ReadOnlyState => new JsonStateStore(Config.Paths.StatePath);

    /// <summary>
    /// Opens the runspace pool in the background (App calls it once the window is up), so the first PowerShell action
    /// - Check versions, a run, a bundle preview - does not wait for the modules to load. A failure is only logged:
    /// the first real call opens the pool again and reports it there.
    /// </summary>
    public void WarmUp() => _ = Task.Run(() =>
    {
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Pipeline.Host.WarmUp();
            AppLogger.Info($"[PERF] PowerShell pool ready in the background in {sw.ElapsedMilliseconds}ms");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLogger.Warn($"PowerShell: the pool could not be opened ahead of time ({ex.Message}); the first action opens it");
        }
    });

    /// <summary>The PowerShell-backed catalog tooling; opens the runspace pool on first use. Call off the UI thread.</summary>
    public async Task<CatalogTooling> ToolingAsync() => await Task.Run(() => new CatalogTooling(Pipeline.Host) { CatalogDir = Config.Paths.ResolvedCatalogPath }).ConfigureAwait(false);

    public void NotifyCatalogChanged(string name) => CatalogChanged?.Invoke(name);

    /// <summary>
    /// Runs the orchestrator; every app becomes its own card. One run goes at a time: asked for while another goes,
    /// this one waits its turn (first come first served) and starts when the line reaches it. Returns null, and
    /// starts nothing, when the same run (the same apps and stages) is going or waiting already.
    /// </summary>
    public async Task<RunRecord?> RunAsync(RunOptions options, CancellationToken ct = default)
    {
        var request = RunRequest.For(options);
        if (!_queue.TryAdd(request))
        {
            AppLogger.Info($"Core: {request.Title} is going or waiting its turn already; not started again");
            return null;
        }
        QueueChanged?.Invoke();
        if (IsRunning) AppLogger.Info($"Core: {request.Title} waits its turn behind {_queue.Current?.Title ?? "the run that is going"}");
        try { await _turn.WaitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            _queue.Remove(request);
            QueueChanged?.Invoke();
            throw;
        }
        _queue.Start(request);
        Volatile.Write(ref _running, 1);
        RunningChanged?.Invoke(true);
        QueueChanged?.Invoke();
        try
        {
            var pipeline = await Task.Run(() => Pipeline, ct);
            var run = await pipeline.RunAsync(options, ct).ConfigureAwait(false);
            RunFinished?.Invoke(run);
            return run;
        }
        finally
        {
            // Ended before the next in line starts, so IsRunning never reads true for a run that is over.
            _queue.Finish();
            Volatile.Write(ref _running, 0);
            RunningChanged?.Invoke(false);
            QueueChanged?.Invoke();
            _turn.Release();
        }
    }

    public Task<IReadOnlyList<HealthItem>> HealthAsync(CancellationToken ct = default)
        => Services.HealthCheck.RunAsync(Config, Log, ct);

    public void Dispose()
    {
        lock (_gate) { _pipeline?.Dispose(); _pipeline = null; }
    }
}
