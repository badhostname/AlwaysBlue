// AlwaysBlue.Core: the run loop. One background job per due app; Discover and
// Acquire overlap across apps, the later stages queue through one gate
// because Wrapp.Packager holds its token in global state. An app's failure is
// recorded and the loop moves on; only lock, config or host failures end a run.
// Each app's LastRunUtc is saved before it runs and put back when it fails, so
// a failed slot is retried (twice, 15 minutes apart; an integrity or validation
// failure waits for the next slot instead); pins hold apps or versions back; every
// run that did something adds a line to the history. A run with no app due says
// which app is checked next.
using AlwaysBlue.Catalog;
using AlwaysBlue.Config;
using AlwaysBlue.Logging;
using AlwaysBlue.Scheduling;
using AlwaysBlue.State;

namespace AlwaysBlue.Pipeline;

public sealed class RunOrchestrator
{
    private readonly AlwaysBlueConfig _config;
    private readonly CatalogStore _catalog;
    private readonly IStateStore _store;
    private readonly IReadOnlyList<IStage> _stages;
    private readonly IJobSink _jobs;
    private readonly IAbLog _log;
    private readonly SemaphoreSlim _serialGate = new(1, 1);

    // While a run is on, everything also goes to Logs\<RunId>\AlwaysBlue.log; each app adds Logs\<RunId>\<App>.log.
    private IAbLog? _runLog;
    private string? _runLogFolder;
    private IAbLog Log => _runLog ?? _log;

    private sealed class RunLogScope : IDisposable
    {
        private readonly RunOrchestrator _owner;
        private readonly CmTraceFileLog? _file;
        public RunLogScope(RunOrchestrator owner, string runId)
        {
            _owner = owner;
            try
            {
                var folder = Path.Combine(owner._config.Paths.LogsPath, runId);
                _file = new CmTraceFileLog(Path.Combine(folder, "AlwaysBlue.log"), LogLevel.Verbose);
                owner._runLogFolder = folder;
                owner._runLog = new CompositeLog(new IAbLog[] { owner._log, _file });
            }
            catch (Exception ex) { owner._log.Warn($"Run log not opened: {ex.Message}", "Run"); }
        }
        public void Dispose()
        {
            _owner._runLog = null;
            _owner._runLogFolder = null;
            _file?.Dispose();
        }
    }

    private CmTraceFileLog? OpenAppLog(string app)
    {
        if (_runLogFolder is null) return null;
        try { return new CmTraceFileLog(Path.Combine(_runLogFolder, AcquireStage.SafeSegment(app) + ".log"), LogLevel.Verbose); }
        catch (Exception ex) { Log.Warn($"{app}: app log not opened: {ex.Message}", "Run"); return null; }
    }

    /// <summary>Raised for every stage event from every app (the GUI's run view and the host's console both listen).</summary>
    public event Action<StageEvent>? StageEvent;

    public RunOrchestrator(AlwaysBlueConfig config, CatalogStore catalog, IStateStore store, IReadOnlyList<IStage> stages, IJobSink jobs, IAbLog log)
    {
        _config = config;
        _catalog = catalog;
        _store = store;
        _stages = StageNames.Order.Select(n => stages.FirstOrDefault(s => s.Name == n) ?? throw new ArgumentException($"No stage named {n}", nameof(stages))).ToList();
        _jobs = jobs;
        _log = log;
    }

    public async Task<RunRecord> RunAsync(RunOptions options, CancellationToken ct)
    {
        // A run that starts at a stage redoes that stage and the ones after it.
        if (options.StartAt is not null) options = options.Forced();
        var run = new RunRecord { RunId = options.RunId, StartedUtc = DateTimeOffset.UtcNow, DryRun = options.DryRun || _config.Features.DryRun };
        if (options.Problem() is { } problem)
        {
            run.FatalError = $"Run options: {problem}";
            Log.Error(run.FatalError, "Run");
            run.EndedUtc = DateTimeOffset.UtcNow;
            return run;
        }
        var runJob = _jobs.Begin($"AlwaysBlue run {run.RunId}", "Run");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, runJob.Token);
        var token = linked.Token;

        using var runLock = _store.AcquireRunLock(TimeSpan.FromMinutes(_config.Scheduling.MaxRuntimeMinutes));
        if (!runLock.Acquired)
        {
            run.FatalError = $"Another run holds the lock ({runLock.HeldBy})";
            Log.Warn(run.FatalError, "Run");
            runJob.Fail(run.FatalError);
            run.EndedUtc = DateTimeOffset.UtcNow;
            return run;
        }
        using var runLog = new RunLogScope(this, run.RunId);
        _runAbort = linked;
        _fatal = null;

        var configIssues = _config.Validate();
        if (configIssues.Count > 0)
        {
            run.FatalError = "Invalid configuration: " + string.Join("; ", configIssues);
            Log.Error(run.FatalError, "Run");
            runJob.Fail(run.FatalError);
            run.EndedUtc = DateTimeOffset.UtcNow;
            _store.SaveRun(run);
            return run;
        }

        var loaded = _catalog.LoadAll();
        foreach (var issue in loaded.Issues)
        {
            if (issue.Severity == "Error") Log.Error($"Catalog {issue.Entry} {issue.FieldPath}: {issue.Message}", "Catalog");
            else Log.Warn($"Catalog {issue.Entry} {issue.FieldPath}: {issue.Message}", "Catalog");
        }
        foreach (var bad in loaded.Issues.Where(i => i.Severity == "Error").Select(i => i.Entry).Distinct())
            run.Notes.Add($"Catalog entry '{bad}' skipped: invalid");

        var now = Clock();
        // The lock is ours, so an app still marked as being run was left by a run that died: its slot is retried.
        RecoverCrashedRuns(loaded.Entries, options.RunId, now, run.Notes);
        var explicitNames = options.Names is { Length: > 0 };
        var selected = Due(loaded.Entries, options, now, run.Notes);

        if (explicitNames)
        {
            foreach (var n in options.Names!)
                if (!loaded.Entries.Any(e => string.Equals(e.Name, n, StringComparison.OrdinalIgnoreCase)))
                    run.Notes.Add($"No catalog entry named '{n}'");
        }

        Log.Info($"Run {run.RunId}: {selected.Count} app(s) due of {loaded.Entries.Count} in the catalog{(run.DryRun ? " (dry run)" : "")}", "Run");
        runJob.SetStatus($"{selected.Count} app(s) due");
        // A scheduled run with nothing to do says so, and when the next app is checked, instead of a bare "0 succeeded".
        var nothingDue = selected.Count == 0 && !explicitNames ? NothingDue(loaded.Entries, now) : null;
        if (nothingDue is not null) run.Notes.Add(nothingDue);

        var summaries = new System.Collections.Concurrent.ConcurrentBag<AppRunSummary>();
        var parallel = Math.Max(1, _config.Features.ParallelDiscovery);
        var done = 0;
        try
        {
            await Parallel.ForEachAsync(selected, new ParallelOptions { MaxDegreeOfParallelism = parallel, CancellationToken = token }, async (item, t) =>
            {
                var summary = await RunAppAsync(item.Entry, item.State, item.Decision, item.Pins, options, run.DryRun, t).ConfigureAwait(false);
                summaries.Add(summary);
                var n = Interlocked.Increment(ref done);
                runJob.SetProgress((int)(100L * n / Math.Max(1, selected.Count)));
                runJob.SetStatus($"{n} of {selected.Count} apps done");
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            run.Notes.Add(_fatal is null ? "Run stopped before every app finished" : "Run ended early after a fatal error");
        }
        _runAbort = null;

        run.Apps.AddRange(summaries.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase));
        // A fatal (AB9) failure of one app ends the run: the configuration or the host is broken for every app. Exit code 2.
        if (_fatal is { } fatal) run.FatalError = $"Fatal: {fatal.Message} [{fatal.Code}]";
        run.EndedUtc = DateTimeOffset.UtcNow;
        _store.SaveRun(run);
        // The run summary (only when something happened) and the evaluation reminders; never throws.
        if (Notifier is not null) await Notifier.AfterRunAsync(run, loaded.Entries, token).ConfigureAwait(false);

        var line = nothingDue is not null
            ? $"Run {run.RunId} finished: {nothingDue}"
            : $"Run {run.RunId} finished: {run.Succeeded} succeeded, {run.NothingNew} nothing new, {run.Skipped} skipped, {run.Failed} failed";
        if (run.FatalError is not null) { Log.Error($"{line}; {run.FatalError}", "Run"); runJob.Fail(run.FatalError); }
        else if (token.IsCancellationRequested) runJob.Stopped(line);
        else if (run.Failed > 0) { Log.Warn(line, "Run"); runJob.Complete(line); }
        else if (nothingDue is not null) { Log.Info(line, "Run"); runJob.Complete(nothingDue); }
        else { Log.Info(line, "Run"); runJob.Complete(line); }
        return run;
    }

    /// <summary>How the sentence for a run with no app due starts (the service's tick line finds it in RunRecord.Notes).</summary>
    public const string NothingDuePrefix = "No app is due.";

    /// <summary>
    /// Why a run took no app, and when the next one is looked at: "No app is due. Next check: App 2026-12-09 03:00"
    /// (the soonest next check among enabled apps, local time), or that no enabled app has one.
    /// </summary>
    internal string NothingDue(IReadOnlyList<CatalogEntry> entries, DateTimeOffset now)
    {
        string? app = null;
        DateTimeOffset? soonest = null;
        foreach (var e in entries.Where(e => e.Enabled).OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (ScheduleEvaluator.UpcomingCheck(e.Schedule, _store.GetApp(e.Name), now) is not { } next) continue;
            if (soonest is null || next < soonest) { soonest = next; app = e.Name; }
        }
        return soonest is { } at
            ? $"{NothingDuePrefix} Next check: {app} {at.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)}"
            : $"{NothingDuePrefix} Next check: no enabled app has a next check";
    }

    // The run in progress: its abort source (a fatal app failure cancels the others) and the fatal error, if one came.
    private CancellationTokenSource? _runAbort;
    private AlwaysBlueException? _fatal;

    /// <summary>How long one stage of one app may take before it is stopped and counted as a transient failure (Scheduling.StageTimeoutMinutes).</summary>
    public TimeSpan StageTimeout { get; init; } = TimeSpan.Zero;

    private TimeSpan EffectiveStageTimeout => StageTimeout > TimeSpan.Zero ? StageTimeout : TimeSpan.FromMinutes(_config.Scheduling.StageTimeoutMinutes);

    /// <summary>
    /// Puts right what a run that died mid-way left behind (the caller holds the run lock, so no live run owns these
    /// apps): the app's LastRunUtc goes back to what it was, the crash counts as a failure of its slot (AB9008, so a
    /// Daily or Weekly app is retried twice, 15 minutes apart, as a transient failure would be), and the marks are cleared.
    /// </summary>
    internal int RecoverCrashedRuns(IReadOnlyList<CatalogEntry> entries, string currentRunId, DateTimeOffset now, List<string>? notes)
    {
        var recovered = 0;
        foreach (var e in entries)
        {
            var seen = _store.GetApp(e.Name);
            if (seen.RunInProgress is null || string.Equals(seen.RunInProgress, currentRunId, StringComparison.Ordinal)) continue;
            var deadRun = seen.RunInProgress;
            _store.UpdateApp(e.Name, s =>
            {
                if (s.RunInProgress is null) return s;
                s.LastRunUtc = s.PreviousRunUtc;
                s.LastFailure = new FailureRecord { Utc = now, RunId = deadRun, Version = s.LastSeenVersion, Stage = s.LastErrorStage, Code = ErrorCodes.FatalInterrupted, Message = $"Run {deadRun} did not finish this app (a crash or a kill)" };
                ScheduleEvaluator.RecordFailure(e.Schedule, s, s.RunSlotUtc, now);
                s.RunInProgress = null;
                s.PreviousRunUtc = null;
                s.RunSlotUtc = null;
                return s;
            });
            recovered++;
            var line = $"{e.Name}: run {deadRun} did not finish it (a crash or a kill); its slot is retried";
            Log.Warn(line, "Run");
            notes?.Add(line);
        }
        return recovered;
    }

    /// <summary>The time the orchestrator lives by (tests set it).</summary>
    public Func<DateTimeOffset> Clock { get; init; } = () => DateTimeOffset.UtcNow;

    /// <summary>The technicians' pins (null: none apply).</summary>
    public PinStore? Pins { get; init; }

    /// <summary>The operation history (null: nothing is written).</summary>
    public HistoryStore? History { get; init; }

    private sealed record DueApp(CatalogEntry Entry, AppState State, ScheduleDecision Decision, PinVerdict Pins);

    /// <summary>
    /// The apps a run would take now, in order: enabled (or named), due by their schedule (or forced), not held by a
    /// pin (a named run ignores pins that hold the whole app; skipped versions still apply).
    /// </summary>
    private List<DueApp> Due(IReadOnlyList<CatalogEntry> entries, RunOptions options, DateTimeOffset now, List<string>? notes)
    {
        var explicitNames = options.Names is { Length: > 0 };
        var pins = Pins?.ReadAll();
        var due = new List<DueApp>();
        foreach (var e in entries)
        {
            if (!e.Enabled && !explicitNames) continue;
            if (explicitNames && !options.Names!.Any(n => string.Equals(n, e.Name, StringComparison.OrdinalIgnoreCase))) continue;
            var state = _store.GetApp(e.Name);
            var decision = ScheduleEvaluator.Evaluate(e.Schedule, state, now, options.Force || explicitNames);
            if (!decision.Due) continue;
            var verdict = pins is not null && pins.TryGetValue(e.Name, out var rules) ? PinRules.Evaluate(rules) : PinVerdict.None;
            if (!explicitNames && verdict.Holds(now))
            {
                notes?.Add($"{e.Name} is pinned: {verdict.Describe(now)}");
                continue;
            }
            due.Add(new DueApp(e, state, decision, verdict));
        }
        return due.OrderBy(x => x.Entry.Priority).ThenBy(x => x.Entry.Name, StringComparer.OrdinalIgnoreCase)
            .Take(_config.Scheduling.MaxAppsPerRun).ToList();
    }

    /// <summary>The names of the apps a scheduled run would take now (the service ticks with it: no run starts when it is empty).</summary>
    public IReadOnlyList<string> DueNow(RunOptions? options = null)
    {
        var loaded = _catalog.LoadAll();
        // A crashed run leaves apps marked as running, which would never be due again this slot: with no live run
        // (the lock is free), they are put right here, so the service's next tick retries them.
        using (var probe = _store.AcquireRunLock(TimeSpan.FromMinutes(_config.Scheduling.MaxRuntimeMinutes)))
        {
            if (probe.Acquired) RecoverCrashedRuns(loaded.Entries, options?.RunId ?? "", Clock(), null);
        }
        return Due(loaded.Entries, options ?? new RunOptions(), Clock(), null).Select(d => d.Entry.Name).ToList();
    }

    private async Task<AppRunSummary> RunAppAsync(CatalogEntry entry, AppState state, ScheduleDecision decision, PinVerdict pins, RunOptions options, bool dryRun, CancellationToken outer)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var startedUtc = Clock();
        var scheduled = !options.Force && options.Names is not { Length: > 0 };
        var fromVersion = state.CurrentVersion;
        // Written before the run: a crash mid-run does not fire the slot again. Put back when the run fails.
        var previousRun = state.LastRunUtc;
        state.LastRunUtc = startedUtc;
        // The marks a crash leaves behind (RecoverCrashedRuns reads them); cleared when this app's run ends.
        state.RunInProgress = options.RunId;
        state.PreviousRunUtc = previousRun;
        state.RunSlotUtc = decision.Slot;
        try { _store.SaveApp(state); }
        catch (Exception ex) { Log.Warn($"{entry.Name}: could not save the run start ({ex.Message})", "Run"); }
        var title = string.IsNullOrWhiteSpace(entry.DisplayName) ? entry.Name : entry.DisplayName;
        // Category carries the catalog name so a UI sink can key stage events to this job.
        var job = _jobs.Begin(title, "App:" + entry.Name);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(outer, job.Token);
        var ct = linked.Token;
        var summary = new AppRunSummary { Name = entry.Name };
        state.AlwaysBlueId = entry.AlwaysBlueId;
        state.LastRunId = options.RunId;

        using var appFile = OpenAppLog(entry.Name);
        var appLog = appFile is null ? Log : new CompositeLog(new IAbLog[] { Log, appFile });
        var ctx = new AppRunContext
        {
            Entry = entry,
            State = state,
            Config = _config,
            Options = options,
            Log = appLog,
            Job = job,
            RunLogFolder = _runLogFolder,
            SkippedVersions = PinRules.IgnorePatterns(pins).ToList(),
        };
        if (pins.SkippedVersions.Count > 0) appLog.Info($"{entry.Name}: pinned versions skipped: {string.Join(", ", pins.SkippedVersions)}", "Run");
        var progress = new Progress<StageEvent>(e => { StageEvent?.Invoke(e); if (e.Kind == StageKind.Progress && e.Detail is not null) job.SetStatus($"{e.Stage}: {e.Detail}"); });

        var outcome = AppOutcome.Succeeded;
        try
        {
            // Starting at a stage: the version and what earlier stages recorded come from the state, checked against the disk.
            if (options.StartAt is not null) RecordedVersionLoader.Load(ctx, options.StartAt, options.Version);
            foreach (var stage in _stages)
            {
                ct.ThrowIfCancellationRequested();
                if (options.StartAt is not null && Array.IndexOf(StageNames.Order, stage.Name) < Array.IndexOf(StageNames.Order, options.StartAt))
                {
                    summary.Stages[stage.Name] = StageStatus.Skipped;
                    Emit(entry.Name, stage.Name, StageKind.Skip, $"not requested (starting at {options.StartAt})");
                    continue;
                }
                summary.Stages[stage.Name] = StageStatus.Pending;
                Emit(entry.Name, stage.Name, StageKind.Start);
                job.SetStatus($"{stage.Name}…");

                var serial = !StageNames.IsParallel(stage.Name);
                if (serial) await _serialGate.WaitAsync(ct).ConfigureAwait(false);
                StageOutcome result;
                try
                {
                    result = await ExecuteWithRetryAsync(stage, ctx, progress, ct).ConfigureAwait(false);
                }
                finally
                {
                    if (serial) _serialGate.Release();
                }

                switch (result.Status)
                {
                    case StageOutcomeStatus.Succeeded:
                        summary.Stages[stage.Name] = StageStatus.Succeeded;
                        Emit(entry.Name, stage.Name, StageKind.Success, result.Detail);
                        appLog.Info($"{entry.Name} {stage.Name}: {result.Detail}", stage.Name);
                        break;
                    case StageOutcomeStatus.Skipped:
                        summary.Stages[stage.Name] = StageStatus.Skipped;
                        Emit(entry.Name, stage.Name, StageKind.Skip, result.Detail);
                        appLog.Info($"{entry.Name} {stage.Name} skipped: {result.Detail}", stage.Name);
                        break;
                    case StageOutcomeStatus.Failed:
                        throw result.Error ?? new AlwaysBlueException(ErrorClass.Transient, ErrorCodes.TransientPowerShell, result.Detail ?? "Stage failed");
                }

                if (result.StopsPipeline)
                {
                    // A vendor rollback is worth a mail (Notify.On "Downgrade").
                    if (Notifier is not null && stage.Name == StageNames.Discover && (result.IsDowngrade || Services.NotifyService.IsDowngrade(result.Detail)))
                        await Notifier.NotifyDowngradeAsync(ctx, result.Detail, dryRun, ct).ConfigureAwait(false);
                    outcome = AppOutcome.NothingNew;
                    summary.Detail = result.Detail;
                    break;
                }
                if (options.StopAfter is not null && string.Equals(options.StopAfter, stage.Name, StringComparison.OrdinalIgnoreCase))
                {
                    summary.Detail = $"Stopped after {stage.Name} as requested";
                    break;
                }
            }

            state.ConsecutiveFailures = 0;
            state.Degraded = false;
            state.LastError = state.LastErrorCode = state.LastErrorStage = null;
            ScheduleEvaluator.RecordSuccess(state, Clock());
            summary.Version = ctx.Candidate?.Version;
            if (outcome == AppOutcome.Succeeded && ctx.Candidate is null) outcome = AppOutcome.NothingNew;
        }
        catch (OperationCanceledException)
        {
            outcome = AppOutcome.Stopped;
            summary.Detail = "Stopped";
            // A stopped run did not use its slot.
            if (scheduled) state.LastRunUtc = previousRun;
            var running = summary.Stages.FirstOrDefault(s => s.Value == StageStatus.Pending).Key;
            if (running is not null) summary.Stages[running] = StageStatus.Skipped;
        }
        catch (Exception ex)
        {
            var abx = ex as AlwaysBlueException ?? new AlwaysBlueException(ErrorClass.Transient, ErrorCodes.TransientPowerShell, ex.Message, ex);
            var failedStage = summary.Stages.FirstOrDefault(s => s.Value == StageStatus.Pending).Key ?? "?";
            summary.Stages[failedStage] = StageStatus.Failed;
            summary.FailedStage = failedStage;
            summary.ErrorCode = abx.Code;
            summary.Error = abx.Message;
            summary.Version = ctx.Candidate?.Version;
            outcome = AppOutcome.Failed;
            Emit(entry.Name, failedStage, StageKind.Fail, abx.Message);

            state.ConsecutiveFailures++;
            state.LastErrorStage = failedStage;
            state.LastErrorCode = abx.Code;
            state.LastError = abx.Message;
            state.LastFailure = new FailureRecord
            {
                Utc = Clock(), RunId = options.RunId, Version = ctx.Candidate?.Version, Stage = failedStage, Code = abx.Code, Message = abx.Message,
            };
            if (scheduled)
            {
                // Put the run start back so the slot stays open, and count the failure against it (two retries, 15 minutes
                // apart; none after an integrity or validation failure, which fails the same way until a person fixes it).
                state.LastRunUtc = previousRun;
                ScheduleEvaluator.RecordFailure(entry.Schedule, state, decision.Slot ?? state.NextCheckUtc, Clock());
                var nextAt = state.NextCheckUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
                appLog.Info(!ScheduleEvaluator.RetriedInSlot(abx.Code)
                    ? $"{entry.Name}: [{abx.Code}] is an {(ErrorCodes.ClassOf(abx.Code) == ErrorClass.Integrity ? "integrity" : "validation")} failure, which a retry would not fix; no retry in this slot, next check at {nextAt}"
                    : state.SlotFailures <= ScheduleEvaluator.RetriesPerSlot
                        ? $"{entry.Name}: will try again at {state.NextCheckUtc?.ToLocalTime():HH:mm} (retry {state.SlotFailures} of {ScheduleEvaluator.RetriesPerSlot})"
                        : $"{entry.Name}: failed {state.SlotFailures} times; next try at its next check", "Run");
            }
            var wasDegraded = state.Degraded;
            if (abx.Class == ErrorClass.Provider && state.ConsecutiveFailures >= 3 && !state.Degraded)
            {
                state.Degraded = true;
                appLog.Warn($"{entry.Name} is now Degraded after {state.ConsecutiveFailures} consecutive provider failures", "Run");
            }
            if (abx.Class == ErrorClass.Fatal)
            {
                appLog.Error($"{entry.Name}: fatal [{abx.Code}]: {abx.Message}; the run ends", failedStage);
                _fatal ??= abx;
                try { _runAbort?.Cancel(); } catch (ObjectDisposedException) { }
            }
            else appLog.Error($"{entry.Name} {failedStage} failed [{abx.Code}]: {abx.Message}", failedStage);
            if (ex is not AlwaysBlueException) appLog.Exception($"{entry.Name} {failedStage}", ex, failedStage);
            // Failure, IntegrityFailure or ProviderDegraded to the app's people and the owners; a mail problem is a Warn line, never a second failure.
            if (Notifier is not null)
                await Notifier.NotifyAppFailureAsync(ctx, abx, failedStage, becameDegraded: state.Degraded && !wasDegraded, dryRun, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            summary.Outcome = outcome;
            summary.Duration = sw.Elapsed;
            summary.DownloadPath = ctx.Artifact?.Path;
            summary.BundlePath = ctx.BundlePath;
            summary.PackagePath = ctx.IntunewinPath;
            // State is always written; a dry run only avoids writes outside AlwaysBlue (Intune, ConfigMgr, mail).
            // A failed scheduled run already set its retry time.
            if (!(outcome == AppOutcome.Failed && scheduled)) state.NextCheckUtc = ScheduleEvaluator.NextCheck(entry.Schedule, Clock());
            state.RunInProgress = null;
            state.PreviousRunUtc = null;
            state.RunSlotUtc = null;
            // Saved under the state lock, keeping what a technician wrote meanwhile (an evaluation): a run never sets those fields.
            try { _store.UpdateApp(entry.Name, disk => StateMerge.RunOverTechnician(state, disk)); }
            catch (Exception ex) { appLog.Exception($"{entry.Name}: could not save state", ex, "Run"); }
            if (History is not null && HistoryStore.Records(outcome))
            {
                try
                {
                    History.Append(new HistoryEntry
                    {
                        Utc = startedUtc, RunId = options.RunId, App = entry.Name, FromVersion = fromVersion,
                        Version = summary.Version ?? ctx.Candidate?.Version, Outcome = outcome,
                        Stage = summary.FailedStage ?? summary.Stages.LastOrDefault(s => s.Value == StageStatus.Succeeded).Key,
                        ErrorCode = summary.ErrorCode, Summary = summary.Error ?? summary.Detail,
                        Seconds = Math.Round(sw.Elapsed.TotalSeconds, 1), Forced = !scheduled, Elevated = Environment.IsPrivilegedProcess,
                        Sha256 = ctx.Artifact?.Sha256, Size = ctx.Artifact?.Size,
                    });
                }
                catch (Exception ex) { appLog.Warn($"{entry.Name}: could not write the history ({ex.Message})", "Run"); }
            }

            var elapsed = $"{sw.Elapsed.TotalSeconds:F1}s";
            switch (outcome)
            {
                case AppOutcome.Succeeded: job.Complete($"{title} -- {summary.Version} ({elapsed})"); break;
                case AppOutcome.NothingNew: job.Complete($"{title} -- {summary.Detail ?? "nothing new"} ({elapsed})"); break;
                case AppOutcome.Stopped: job.Stopped($"{title} -- stopped"); break;
                case AppOutcome.Failed: job.Fail($"{summary.FailedStage}: {summary.Error}"); break;
                default: job.Complete(); break;
            }
        }
        return summary;
    }

    /// <summary>Sends failure, downgrade, reminder and run-summary mails; null (tests, no SMTP) means none of those go out.</summary>
    public Services.NotifyService? Notifier { get; init; }

    /// <summary>Waits before each retry of Discover or Acquire after a network-type (AB1xxx) error. Two retries by default.</summary>
    public IReadOnlyList<TimeSpan> TransientRetryDelays { get; init; } = new[] { TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(60) };

    private async Task<StageOutcome> ExecuteWithRetryAsync(IStage stage, AppRunContext ctx, IProgress<StageEvent> progress, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            // A stage that hangs (a stalled download, a wrap that never returns) is stopped after StageTimeout and
            // counts as transient: the slot retries it, and the run moves on instead of waiting forever.
            using var timeout = new CancellationTokenSource(EffectiveStageTimeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            try
            {
                return await stage.ExecuteAsync(ctx, progress, linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                throw new AlwaysBlueException(ErrorClass.Transient, ErrorCodes.TransientTimeout,
                    $"{stage.Name} did not finish within {EffectiveStageTimeout.TotalMinutes:0} minutes and was stopped (Scheduling.StageTimeoutMinutes)");
            }
            catch (AlwaysBlueException ex) when (ex.Class == ErrorClass.Transient
                                                 && stage.Name is StageNames.Discover or StageNames.Acquire
                                                 && attempt < TransientRetryDelays.Count && !ct.IsCancellationRequested)
            {
                var wait = TransientRetryDelays[attempt];
                ctx.Log.Warn($"{ctx.Entry.Name} {stage.Name}: {ex.Message} [{ex.Code}]; trying again in {wait.TotalSeconds:F0}s (attempt {attempt + 2} of {TransientRetryDelays.Count + 1})", stage.Name);
                ctx.Job.SetStatus($"{stage.Name}: {(ex.Code == ErrorCodes.TransientTimeout ? "timed out" : "network error")}, trying again in {wait.TotalSeconds:F0}s");
                await Task.Delay(wait, ct).ConfigureAwait(false);
            }
        }
    }

    private void Emit(string app, string stage, StageKind kind, string? detail = null)
        => StageEvent?.Invoke(new StageEvent(app, stage, kind, detail));
}
