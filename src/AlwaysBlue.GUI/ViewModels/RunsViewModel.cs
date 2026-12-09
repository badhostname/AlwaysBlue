// AlwaysBlue: the Runs section. The background-jobs history (the same card as
// the status bar's popup), a real run of every due app through AlwaysBlue.Core
// (one card per app with its stage tree), a forced run of every enabled app,
// a health check, and the demo job kept from Phase 0 so the card can be seen
// without a catalog. A run that may publish passes the sign-in gate first
// (RunSignIn): the technician is signed in to every Interactive / DeviceCode
// tenant its apps publish to, or the run does not start.
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AlwaysBlue.Models;
using AlwaysBlue.Pipeline;
using AlwaysBlue.Services;

namespace AlwaysBlue.ViewModels;

public sealed partial class RunsViewModel : ObservableObject
{
    public BackgroundJobTracker JobTracker { get; }
    private readonly CorePipelineService _core;
    private readonly IAuthSession? _auth;
    private readonly KnownEnvironmentService? _known;

    /// <summary>The demo walks the real stage names, in the real order.</summary>
    private static readonly string[] DemoSteps = StageNames.Order.ToArray();

    /// <param name="auth">The technician's sign-in for the gate in front of runs that publish; null = no gate (the tests).</param>
    /// <param name="known">The known environment, so the gate counts the tenants a policy's bundle names; null = alwaysblue.json's alone.</param>
    public RunsViewModel(BackgroundJobTracker jobTracker, CorePipelineService core, IAuthSession? auth = null, KnownEnvironmentService? known = null)
    {
        JobTracker = jobTracker;
        _core = core;
        _auth = auth;
        _known = known;
        _isRunning = core.IsRunning;
        // One run goes at a time; one asked for meanwhile waits its turn (CorePipelineService's line), so the buttons stay on.
        _core.RunningChanged += running => AppsViewModel.Post(() => IsRunning = running);
        _core.QueueChanged += () => AppsViewModel.Post(UpdateSubtitle);
        // The header's counts follow the jobs.
        JobTracker.Jobs.CollectionChanged += (_, _) => UpdateSubtitle();
        History.CollectionChanged += (_, _) => UpdateSubtitle();
        JobTracker.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(BackgroundJobTracker.ActiveCount) or nameof(BackgroundJobTracker.SummaryStatus)) UpdateSubtitle(); };
        UpdateSubtitle();
    }

    /// <summary>The header's line: jobs running, finished and failed this session, with **bold** numbers.</summary>
    [ObservableProperty] private string _subtitle = "";

    // ---------------- history (every run, every host, from the state's history store) ----------------

    /// <summary>The history table instead of this session's job cards.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSession))]
    private bool _showHistory;
    public bool ShowSession => !ShowHistory;

    partial void OnShowHistoryChanged(bool value)
    {
        if (value) LoadHistory();
        UpdateSubtitle();
    }

    public System.Collections.ObjectModel.ObservableCollection<HistoryRow> History { get; } = new();

    [ObservableProperty] private bool _isLoadingHistory;

    /// <summary>Removes every line of the operation history, after a confirmation that says so. The job cards and the apps' state stay.</summary>
    [RelayCommand]
    private async Task ClearHistoryAsync()
    {
        if (!await FluentDialog.ConfirmAsync("Clear the run history",
                "Remove every line of the run history (what runs did, on this PC and the service)? The apps' versions, downloads and bundles are not touched; to forget those, use Forget in the app's More menu.",
                "Clear history", "Cancel")) return;
        var store = new State.HistoryStore(_core.Config.Paths.StatePath);
        try
        {
            var gone = await Task.Run(() => store.Clear());
            AppLogger.Info($"Runs: {Environment.UserName} cleared the run history ({gone} lines)");
        }
        catch (Exception ex) { AppLogger.Warn($"Runs: the history was not cleared ({ex.Message})"); }
        LoadHistory();
    }

    /// <summary>Reads the newest 500 lines of the history, off the UI thread.</summary>
    [RelayCommand]
    private void LoadHistory()
    {
        IsLoadingHistory = true;
        var store = new State.HistoryStore(_core.Config.Paths.StatePath);
        _ = Task.Run(() =>
        {
            IReadOnlyList<State.HistoryEntry> entries;
            try { entries = store.Read(500); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLogger.Warn($"Runs: the history could not be read ({ex.Message})");
                entries = Array.Empty<State.HistoryEntry>();
            }
            AppsViewModel.Post(() =>
            {
                History.Clear();
                foreach (var e in entries) History.Add(new HistoryRow(e));
                IsLoadingHistory = false;
                UpdateSubtitle();
            });
        });
    }

    private void UpdateSubtitle()
    {
        if (ShowHistory)
        {
            var failedRuns = History.Count(h => h.Entry.Outcome == State.AppOutcome.Failed);
            Subtitle = History.Count == 0 ? (IsLoadingHistory ? "Reading the history..." : "No history yet")
                : $"**{History.Count}** runs in the history, **{failedRuns}** failed" + (History.Count > 0 ? $" · newest {History[0].WhenText}" : "");
            return;
        }
        var jobs = JobTracker.Jobs.ToList();
        var running = jobs.Count(j => !j.IsCompleted);
        var failed = jobs.Count(j => j.IsFaulted);
        var finished = jobs.Count - running;
        var waiting = _core.Queue.WaitingCount;
        var line = waiting > 0 ? $", **{waiting}** waiting {(waiting == 1 ? "its" : "their")} turn" : "";
        Subtitle = jobs.Count == 0 && waiting == 0 ? "Nothing has run in this session yet"
            : $"**{running}** running, **{finished}** finished" + (failed > 0 ? $", **{failed}** failed" : "") + line + " this session";
    }

    /// <summary>A run is going somewhere in the GUI; a run asked for now waits its turn behind it.</summary>
    [ObservableProperty] private bool _isRunning;

    [RelayCommand]
    private void ClearCompleted() => JobTracker.ClearCompleted();

    /// <summary>The header's segmented switch: this session's job cards or the history.</summary>
    [RelayCommand]
    private void ShowSessionView() => ShowHistory = false;

    [RelayCommand]
    private void ShowHistoryView() => ShowHistory = true;

    /// <summary>Every due app, all stages that exist today. Each app is its own card.</summary>
    [RelayCommand]
    private Task RunDueApps() => RunCoreAsync(new RunOptions(), "Run scheduled apps now");

    /// <summary>
    /// Every enabled app regardless of schedule, redoing the stages for the current version
    /// (the same as <c>AlwaysBlueService run --force</c>), after a confirmation that names how many
    /// apps run and that those with Publish on publish to Intune.
    /// </summary>
    [RelayCommand]
    private async Task RunAllApps()
    {
        var options = new RunOptions { Force = true };
        IReadOnlyList<Catalog.CatalogEntry> apps;
        try { apps = await Task.Run(() => AppsIn(options)); }
        catch (Exception ex) { AppLogger.Warn($"Runs: could not read the app policies ({ex.Message})"); apps = Array.Empty<Catalog.CatalogEntry>(); }
        if (apps.Count == 0)
        {
            await FluentDialog.ShowInfoAsync("Run every app now", "No enabled app to run: every app policy is disabled, or there is none. Enable apps in Apps first.");
            return;
        }
        var publishing = _core.Config.Features.Publish ? apps.Count(a => a.Publish.Enabled && a.Packaging.Enabled) : 0;
        var message = $"{apps.Count} enabled app{(apps.Count == 1 ? "" : "s")} will run now, ignoring schedules and redoing every stage for the current version: "
                    + "check, download and verify, prepare, package."
                    + (publishing > 0
                        ? $" {publishing} of them {(publishing == 1 ? "has" : "have")} Publish on and will publish to Intune and assign"
                          + (_core.Config.Features.DryRun ? " (dry run is on in alwaysblue.json: it signs in and checks, but uploads nothing)." : ".")
                        : _core.Config.Features.Publish ? " None has Publish on, so nothing is published." : " Publishing is off in alwaysblue.json, so nothing is published.");
        if (!await FluentDialog.ConfirmAsync("Run every app now", message, publishing > 0 ? "Run and publish" : "Run", "Cancel")) return;
        await RunCoreAsync(options, "Run every app now", apps);
    }

    /// <summary>Every enabled app regardless of schedule, stopping after Acquire: discover, download, verify.</summary>
    [RelayCommand]
    private Task RunAcquireOnly() => RunCoreAsync(new RunOptions { Force = true, StopAfter = StageNames.Acquire }, "Download latest for all apps");

    /// <summary>The apps a run with these options takes, the orchestrator's way. Off the UI thread.</summary>
    private IReadOnlyList<Catalog.CatalogEntry> AppsIn(RunOptions options)
    {
        var entries = _core.CatalogStore.ReadAll().Where(f => f.Entry is not null).Select(f => f.Entry!);
        var state = _core.ReadOnlyState;
        return RunSignIn.AppsInRun(entries, options, state.GetApp, DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// The sign-in gate: true when the run may start. Silently when the cache allows, else the tenant's
    /// sign-in; a cancelled prompt cancels the run with a dialog that says why.
    /// </summary>
    private async Task<bool> SignedInForAsync(RunOptions options, IReadOnlyList<Catalog.CatalogEntry>? apps, string what)
    {
        if (_auth is null || !RunSignIn.ReachesPublish(options) || !_core.Config.Features.Publish) return true;
        try { apps ??= await Task.Run(() => AppsIn(options)); }
        catch (Exception ex) { AppLogger.Warn($"Runs: could not read the app policies for the sign-in check ({ex.Message})"); return true; }
        // The tenants each app's run meets: its policy's targets, else its bundles' own, else alwaysblue.json's.
        var tenants = _known is null
            ? RunSignIn.TenantsToSignIn(_core.Config, apps, options)
            : RunSignIn.TenantsToSignIn(_core.Config, _known.Current, apps, options);
        if (tenants.Count == 0) return true;
        var (ok, reason) = await RunSignIn.EnsureSignedInAsync(_auth, tenants);
        if (ok) return true;
        AppLogger.Info($"Runs: {what} not started - {reason}");
        await FluentDialog.ShowInfoAsync("Run cancelled", reason ?? "Sign-in was cancelled.");
        return false;
    }

    private async Task RunCoreAsync(RunOptions options, string what, IReadOnlyList<Catalog.CatalogEntry>? apps = null)
    {
        // A run that is going is not interrupted: this one waits its turn (RunAsync); the same run asked twice is not started again.
        if (!await SignedInForAsync(options, apps, what)) return;
        try
        {
            var run = await _core.RunAsync(options);
            if (run is null) { AppLogger.Info($"Runs: {what} not started - the same run is going or waiting its turn already"); return; }
            var idle = run.Notes.FirstOrDefault(n => n.StartsWith(RunOrchestrator.NothingDuePrefix, StringComparison.Ordinal));
            AppLogger.Info(idle is not null
                ? $"Runs: {what} finished - {idle}"
                : $"Runs: {what} finished - {run.Succeeded} succeeded, {run.NothingNew} nothing new, {run.Skipped} skipped, {run.Failed} failed");
        }
        catch (OperationCanceledException) { AppLogger.Info($"Runs: {what} stopped"); }
        catch (Exception ex)
        {
            AppLogger.Exception($"Runs: {what} failed", ex);
            await FluentDialog.ShowExceptionAsync(what, ex);
        }
    }

    /// <summary>The health check as a job: one detail row per check; fails when any check fails.</summary>
    [RelayCommand]
    private void RunHealthCheck()
    {
        var handle = JobTracker.BeginJob("Health check");
        _ = Task.Run(async () =>
        {
            try
            {
                var items = await _core.HealthAsync(handle.Job!.Token);
                foreach (var i in items)
                    DispatcherHelper.RunOnUi(() => handle.SetDetail((i.Ok ? "Passed: " : i.Warning ? "Warning: " : "Failed: ") + i.Check, i.Detail));
                var failed = items.Count(i => !i.Ok && !i.Warning);
                var warned = items.Count(i => !i.Ok && i.Warning);
                if (failed > 0) handle.Fail($"{failed} check(s) failed{(warned > 0 ? $", {warned} warning(s)" : "")}: open Details");
                else handle.Complete(warned > 0 ? $"All checks passed, {warned} warning(s)" : "All checks passed");
            }
            catch (OperationCanceledException) { handle.Stopped("Stopped"); }
            catch (Exception ex)
            {
                AppLogger.Exception("Health check failed", ex);
                handle.Fail(ex.Message);
            }
        });
    }

    /// <summary>A fake six-second run: one second a step, progress in tenths, stop honoured between tenths.</summary>
    [RelayCommand]
    private void RunDemoJob()
    {
        var tree = new JobStepTree();
        var steps = DemoSteps.Select(tree.Add).ToList();
        var handle = JobTracker.BeginJob("Demo run (test only): nothing is downloaded or published", context: tree);
        handle.AllowStop();
        var job = handle.Job!;
        handle.SetProgress(0);

        _ = Task.Run(async () =>
        {
            try
            {
                for (var i = 0; i < steps.Count; i++)
                {
                    var step = steps[i];
                    step.Start();
                    handle.SetStatus($"{step.Title}...");
                    for (var tick = 1; tick <= 10; tick++)
                    {
                        await Task.Delay(100, job.Token);
                        handle.SetProgress((i * 10 + tick) * 100 / (steps.Count * 10));
                    }
                    step.Finish(StepState.Succeeded, DemoDetail(step.Title));
                }
                handle.Complete("Demo run finished: nothing was changed");
            }
            catch (OperationCanceledException)
            {
                var running = steps.FirstOrDefault(s => s.State == StepState.Running);
                running?.Finish(StepState.Failed, "stopped");
                foreach (var s in steps.Where(s => s.State == StepState.Pending))
                    s.Finish(StepState.Skipped, "not reached");
                handle.Stopped(running is null ? "Stopped" : $"Stopped during {running.Title}");
            }
            catch (Exception ex)
            {
                AppLogger.Exception("Demo run failed", ex);
                handle.Fail(ex.Message);
            }
        });
    }

    private static string DemoDetail(string step) => step switch
    {
        StageNames.Discover => "1 new version (demo)",
        StageNames.Acquire => "installer downloaded and checked (demo)",
        StageNames.Prepare => "Wrapp bundle prepared (demo)",
        StageNames.Package => "package built (demo)",
        StageNames.Publish => "nothing published (demo)",
        StageNames.Notify => "not available yet",
        _ => "done",
    };
}

/// <summary>One history line, ready to bind.</summary>
public sealed class HistoryRow
{
    public HistoryRow(State.HistoryEntry entry) => Entry = entry;
    public State.HistoryEntry Entry { get; }
    public string WhenText => Entry.Utc.ToLocalTime().ToString("MMM d HH:mm");
    public string App => Entry.App;
    public string OutcomeText => Entry.Outcome == State.AppOutcome.Succeeded ? "Succeeded" : Entry.Outcome.ToString();
    public string VersionText => Entry.FromVersion is { } from && !string.Equals(from, Entry.Version, StringComparison.OrdinalIgnoreCase) && Entry.Version is not null
        ? $"{from} → {Entry.Version}" : Entry.Version ?? "";
    public string Stage => Entry.Stage ?? "";
    public string SummaryText => (Entry.ErrorCode is null ? "" : $"[{Entry.ErrorCode}] ") + (Entry.Summary ?? "");
    public string HowText => (Entry.Forced ? "Run now" : "Scheduled") + $" on {Entry.Host}" + (Entry.Elevated ? " (elevated)" : "") + $" · {Entry.Seconds:0.#} s";
}
