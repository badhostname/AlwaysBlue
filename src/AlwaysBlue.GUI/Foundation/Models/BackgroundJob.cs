// Ported from Unwrapped: src/Unwrapped.GUI/Foundation/Models/BackgroundJob.cs - keep near-verbatim; port fixes by diff.
// AlwaysBlue: the stopwatch is replaced by SystemClock.Timestamp readings (the clock its steps use too), the
// elapsed text is DurationText's (whole seconds while running) and is announced only when it changes, and a
// finished card says how long ago it ended (FinishedAgo, the exact time in FinishedAtText).
using CommunityToolkit.Mvvm.ComponentModel;
using AlwaysBlue.Services;

namespace AlwaysBlue.Models;

/// <summary>
/// Represents a single background operation tracked by BackgroundJobTracker.
/// Each job has its own status, progress, cancellation token, and elapsed timer.
/// ViewModels create jobs via the tracker and pass the reporters into service methods.
/// </summary>
public partial class BackgroundJob : ObservableObject
{
    public string Id { get; } = Guid.NewGuid().ToString("N");

    /// <summary>Short description shown in the status bar (e.g. "Downloading 1Password.intunewin").</summary>
    public string Title { get; init; } = "";

    /// <summary>
    /// Bundle this job belongs to (its BundleRootDir, usually from GeneralViewModel).
    /// Empty for app-wide jobs (inventory fetch, cross-bundle operations). Used by
    /// the job-history pop-up to scope visible jobs to the active bundle.
    /// </summary>
    public string BundleRootDir { get; init; } = "";

    /// <summary>
    /// Optional structured context (a typed POCO like <c>PackagingRunContext</c>,
    /// <c>JobStepTree</c>, or the general-purpose <c>JobDetails</c>). Rendered
    /// in the pop-up's expanded card by a type-specific renderer. Observable -
    /// jobs may attach details AFTER creation as they learn things
    /// (<see cref="JobHandle.SetDetail"/>), and the card re-renders.
    /// </summary>
    [ObservableProperty] private object? _context;

    /// <summary>
    /// Optional structured summary stamped on Complete. Lets a completed card show
    /// "3 packages uploaded, 2 skipped, 1 failed" kind of detail instead of just "done".
    /// </summary>
    [ObservableProperty] private object? _resultSummary;

    /// <summary>Current status message (e.g. "Fetching details..." or "3/12 keys tested").</summary>
    [ObservableProperty] private string _status = "";

    /// <summary>Progress percentage (0-100). -1 = indeterminate.</summary>
    [ObservableProperty] private int _progress = -1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowStop))]
    private bool _isCompleted;
    [ObservableProperty] private bool _isFaulted;

    /// <summary>Unwrapped: ended because it was asked to stop, not because it finished (the card says Stopped, not Done).</summary>
    [ObservableProperty] private bool _isStopped;

    /// <summary>
    /// Unwrapped: the card's link - where the job's result is ("Open the
    /// Breakdown"). Null for none. Set with <see cref="JobHandle.SetAction"/>;
    /// the jobs list closes as the link is followed.
    /// </summary>
    [ObservableProperty] private JobAction? _action;

    /// <summary>Unwrapped: the job stops when asked (its work watches <see cref="Token"/>); the card offers Stop while it runs.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowStop))]
    private bool _canStop;

    public bool ShowStop => CanStop && !IsCompleted;

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void RunAction() => Action?.Run();

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void Stop()
    {
        if (IsCompleted) return;
        try { Cts.Cancel(); }
        catch (ObjectDisposedException) { /* completed meanwhile */ }
    }

    /// <summary>Set when the job reaches a terminal state (Complete or Fail).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FinishedAgo))]
    [NotifyPropertyChangedFor(nameof(FinishedAtText))]
    private DateTimeOffset? _completedAt;

    /// <summary>AlwaysBlue: how long ago the job ended ("2 min ago"), empty while it runs.</summary>
    public string FinishedAgo => CompletedAt is { } at ? DurationText.Ago(at, SystemClock.OffsetNow) : "";

    /// <summary>AlwaysBlue: when the job ended, to the second (the hover text of <see cref="FinishedAgo"/>).</summary>
    public string FinishedAtText => CompletedAt is { } at ? "Finished " + at.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) : "";

    /// <summary>Cancellation source owned by this job. Cancel via Cts.Cancel().</summary>
    public CancellationTokenSource Cts { get; } = new();

    /// <summary>Shortcut to Cts.Token for passing into async methods.</summary>
    public CancellationToken Token => Cts.Token;

    /// <summary>Pass this into service methods that accept IProgress&lt;string&gt;.</summary>
    public IProgress<string> StatusReporter { get; }

    /// <summary>Pass this into service methods that accept IProgress&lt;int&gt;.</summary>
    public IProgress<int> ProgressReporter { get; }

    // AlwaysBlue: monotonic clock readings at creation and at the end (Complete or Fail), not a Stopwatch.
    private readonly long _startedAt = SystemClock.Timestamp;
    private long? _endedAt;
    private string? _shownElapsed;
    private string? _shownAgo;

    /// <summary>Time since the job was created, frozen once it ends.</summary>
    public TimeSpan Elapsed => SystemClock.Since(_startedAt, _endedAt);

    /// <summary>Stops the clock (the tracker calls it on Complete and Fail).</summary>
    public void StopClock() => _endedAt ??= SystemClock.Timestamp;

    /// <summary>Elapsed time as text: "12s", "1m 05s" while it runs; "4.3s" once it has finished.</summary>
    public string ElapsedDisplay => _endedAt is null ? DurationText.Running(Elapsed) : DurationText.Finished(Elapsed);

    /// <summary>Announces ElapsedDisplay (and FinishedAgo) when its text has changed since it was last announced.</summary>
    public void RefreshElapsed() => RefreshClocks();

    /// <summary>
    /// AlwaysBlue: announces the elapsed text, and that of every running step in the job's step tree, when it has
    /// changed. Returns how long until one of them changes next (null when nothing here is running).
    /// </summary>
    public TimeSpan? RefreshClocks()
    {
        var text = ElapsedDisplay;
        if (text != _shownElapsed)
        {
            _shownElapsed = text;
            OnPropertyChanged(nameof(ElapsedDisplay));
        }
        if (_endedAt is not null) return null;
        TimeSpan? next = DurationText.UntilChange(Elapsed);
        if (Context is JobStepTree tree && tree.RefreshRunning() is { } step && step < next) next = step;
        return next;
    }

    /// <summary>AlwaysBlue: announces FinishedAgo when its text has changed.</summary>
    public void RefreshAgo()
    {
        var text = FinishedAgo;
        if (text == _shownAgo) return;
        _shownAgo = text;
        OnPropertyChanged(nameof(FinishedAgo));
    }

    public BackgroundJob()
    {
        StatusReporter   = UiProgress.ForStatus(s => Status = s);
        ProgressReporter = UiProgress.ForProgress(p => Progress = p);
    }
}

/// <summary>Unwrapped: a job card's link: what it says, and what it does (on the UI thread).</summary>
public sealed record JobAction(string Text, Action Run);
