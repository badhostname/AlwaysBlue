// AlwaysBlue: the Activity view - a dashboard of what the runs did. Tiles count
// a period (runs, app checks, versions found, downloaded, bundled, packaged,
// published, failures); three lists under them: every app with the version it
// is on, since when, the newest one found and how far each version went; the
// timeline of those steps across apps; and the runs. Computed by
// ActivityReport (Core) off the UI thread from the state files and the run
// records, again after every run, when an app policy changes and on Refresh.
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AlwaysBlue.Models;
using AlwaysBlue.Services;
using AlwaysBlue.State;

namespace AlwaysBlue.ViewModels;

/// <summary>Which list the Activity view shows under its tiles.</summary>
public enum ActivityTab { Apps, Timeline, Runs }

/// <summary>Short, readable times for the dashboard: "Today 14:05", "Yesterday 09:12", "Nov 18 22:40", "Nov 18 2025".</summary>
public static class ActivityText
{
    public static string When(DateTimeOffset? utc, DateTimeOffset nowUtc)
    {
        if (utc is not { } u || u == default) return "";
        var local = u.ToLocalTime();
        var today = nowUtc.ToLocalTime().Date;
        if (local.Date == today) return "Today " + local.ToString("HH:mm");
        if (local.Date == today.AddDays(-1)) return "Yesterday " + local.ToString("HH:mm");
        return local.Year == today.Year ? local.ToString("MMM d HH:mm") : local.ToString("MMM d yyyy");
    }

    /// <summary>"2 h ago", "3 days ago", for a glance; "" for none.</summary>
    public static string Ago(DateTimeOffset? utc, DateTimeOffset nowUtc)
    {
        if (utc is not { } u || u == default) return "";
        var span = nowUtc - u;
        if (span < TimeSpan.FromMinutes(1)) return "just now";
        if (span < TimeSpan.FromHours(1)) return $"{(int)span.TotalMinutes} min ago";
        if (span < TimeSpan.FromDays(1)) return $"{(int)span.TotalHours} h ago";
        var days = (int)span.TotalDays;
        return days == 1 ? "1 day ago" : $"{days} days ago";
    }

    public static string Label(Milestone m) => m switch
    {
        Milestone.Found => "Found",
        Milestone.Downloaded => "Downloaded",
        Milestone.Bundled => "Bundled",
        Milestone.Packaged => "Packaged",
        Milestone.Published => "Published",
        _ => m.ToString(),
    };

    public static string Period(ActivityPeriod p) => p switch
    {
        ActivityPeriod.Day => "the last 24 hours",
        ActivityPeriod.Week => "the last 7 days",
        ActivityPeriod.Month => "the last 30 days",
        ActivityPeriod.Quarter => "the last 90 days",
        _ => "all the history kept",
    };
}

/// <summary>One milestone of one version, ready to bind: a square in the track, or a pill in the version list.</summary>
public sealed class MarkView
{
    /// <param name="open">The version can still go further (it is the app's newest or current): a step not reached reads "not yet", else a dash.</param>
    public MarkView(MilestoneMark mark, DateTimeOffset nowUtc, bool open = true)
    {
        Mark = mark;
        Label = ActivityText.Label(mark.Milestone);
        WhenText = ActivityText.When(mark.Utc, nowUtc);
        StateText = mark.State switch
        {
            MarkState.Done => WhenText,
            MarkState.Failed => "failed " + WhenText,
            MarkState.Off => "not set up",
            _ => open ? "not yet" : "—",
        };
        ToolTip = mark.State switch
        {
            MarkState.Done => $"{Label} {WhenText}" + (string.IsNullOrWhiteSpace(mark.Detail) ? "" : $": {mark.Detail}"),
            MarkState.Failed => $"{Label} failed {WhenText}: {mark.Detail}",
            MarkState.Off => $"{Label}: skipped (the policy does not do this step, or the app was paused)",
            _ => open ? $"{Label}: not reached yet" : $"{Label}: never reached (a newer version came after it)",
        };
    }

    public MilestoneMark Mark { get; }
    public string State => Mark.State.ToString();
    public string Label { get; }
    public string WhenText { get; }
    public string StateText { get; }
    public string ToolTip { get; }
}

/// <summary>One version in the selected app's list.</summary>
public sealed class ActivityVersionRow
{
    public ActivityVersionRow(VersionActivity v, DateTimeOffset nowUtc, bool newest)
    {
        Version = v;
        Marks = v.Marks.Select(m => new MarkView(m, nowUtc, open: newest || v.IsCurrent)).ToList();
        FoundText = "found " + ActivityText.When(v.FoundUtc, nowUtc);
        var tags = new List<string>();
        if (v.IsCurrent) tags.Add("Current");
        if (v.Skipped) tags.Add("Passed over");
        if (v.Held) tags.Add("Pinned");
        if (v.Failure is not null) tags.Add("Failed");
        if (v.Evaluation is { } e) tags.Add(Choices.EvaluationLabel(e));
        Tags = tags;
    }

    public VersionActivity Version { get; }
    public string VersionText => Version.Version;
    public string FoundText { get; }
    public IReadOnlyList<MarkView> Marks { get; }
    public IReadOnlyList<string> Tags { get; }
    public string FailureText => Version.Failure is { } f ? $"{ActivityText.Label(f.Milestone)} failed: {f.Detail}" : "";
    public bool HasFailure => Version.Failure is not null;
}

/// <summary>One app in the Activity table.</summary>
public sealed class ActivityAppRow
{
    public ActivityAppRow(AppActivity a, DateTimeOffset nowUtc, AppVisual? visual)
    {
        App = a;
        Visual = visual;
        var current = a.Current;
        Track = (current?.Marks ?? Enumerable.Range(0, 5).Select(i => new MilestoneMark((Milestone)i, MarkState.None, null, null)).ToList())
            .Select(m => new MarkView(m, nowUtc)).ToList();
        UpdatedText = ActivityText.When(a.UpdatedUtc, nowUtc);
        UpdatedAgo = ActivityText.Ago(a.UpdatedUtc, nowUtc);
        LatestFoundText = ActivityText.When(a.LatestFoundUtc, nowUtc);
        LastCheckText = ActivityText.When(a.LastCheckUtc, nowUtc);
        ReachedText = current is null ? "" : current.Failure is { } f ? $"{ActivityText.Label(f.Milestone)} failed" : ActivityText.Label(current.Furthest);
        var skipped = a.SkippedVersions;
        SkippedText = skipped.Count == 0 ? "" : string.Join(", ", skipped.Select(v => v.Version));
        Versions = a.Versions.Select((v, i) => new ActivityVersionRow(v, nowUtc, newest: i == 0)).ToList();
        Summary = a.CurrentVersion is null
            ? (a.HasRun ? "No version downloaded yet." : "No run has checked this app yet.")
            : $"On {a.CurrentVersion}" + (a.UpdatedUtc is null ? "" : $" since {UpdatedText} ({UpdatedAgo})")
              + (a.NewVersionWaiting && a.LatestVersion is { } latest ? $". Newer: {latest}, found {LatestFoundText}, not taken yet." : ".");
    }

    public AppActivity App { get; }
    public AppVisual? Visual { get; }
    public string Name => App.Name;
    public string DisplayName => App.DisplayName;
    public string Status => App.Status;
    public string CurrentText => App.CurrentVersion ?? "";
    public string UpdatedText { get; }
    public string UpdatedAgo { get; }
    public string LatestText => App.LatestVersion is { } l && !string.Equals(l, App.CurrentVersion, StringComparison.OrdinalIgnoreCase) ? l : "";
    public string LatestFoundText { get; }
    public string LastCheckText { get; }
    public string ReachedText { get; }
    public IReadOnlyList<MarkView> Track { get; }
    public string SkippedText { get; }
    public bool HasSkipped => SkippedText.Length > 0;
    public string SkippedLine => HasSkipped ? $"Passed over (found, never downloaded, a newer one taken): {SkippedText}" : "";
    public string? HoldText => App.HoldText;
    public bool HasHold => App.HoldText is not null;
    public string FailureText => App.Failing && App.LastFailure is { } f
        ? $"Last run failed {ActivityText.When(f.Utc, DateTimeOffset.UtcNow)} at {f.Stage}{(f.Version is null ? "" : $" ({f.Version})")}: {(f.Code is null ? "" : $"[{f.Code}] ")}{f.Message}"
        : "";
    public bool HasFailure => FailureText.Length > 0;
    public string Summary { get; }
    public IReadOnlyList<ActivityVersionRow> Versions { get; }

    /// <summary>The text the search box matches (every word against every column).</summary>
    public IEnumerable<string?> SearchFields() => new[] { Name, DisplayName, Status, CurrentText, UpdatedText, LatestText, ReachedText };
}

/// <summary>One step in the timeline.</summary>
public sealed class ActivityEventRow
{
    public ActivityEventRow(ActivityEvent e, DateTimeOffset nowUtc)
    {
        Event = e;
        WhenText = ActivityText.When(e.Utc, nowUtc);
    }

    public ActivityEvent Event { get; }
    public string WhenText { get; }
    public string App => Event.DisplayName;
    public string Version => Event.Version;
    public string StepText => Event.Failed ? $"{ActivityText.Label(Event.Milestone)} failed" : ActivityText.Label(Event.Milestone);
    /// <summary>The badge's word, so its tone follows (Failed in red, the rest by step).</summary>
    public string BadgeText => Event.Failed ? "Failed" : StepText;
    public string Detail => Event.Detail ?? "";
    public IEnumerable<string?> SearchFields() => new[] { WhenText, App, Event.App, Version, StepText, Detail };
}

/// <summary>One run in the runs list.</summary>
public sealed class ActivityRunRow
{
    public ActivityRunRow(RunDigest d, DateTimeOffset nowUtc)
    {
        Run = d;
        WhenText = ActivityText.When(d.StartedUtc, nowUtc);
    }

    public RunDigest Run { get; }
    public string WhenText { get; }
    public string DurationText => Run.Duration is { } t ? (t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min {t.Seconds} s" : $"{t.TotalSeconds:0} s") : "did not end";
    public string Outcome => Run.FatalError is not null ? "Failed" : Run.Failed > 0 ? "Failed" : Run.NewVersions > 0 ? "Succeeded" : "Nothing new";
    public int Apps => Run.Apps;
    public int NewVersions => Run.NewVersions;
    public int Failed => Run.Failed;
    public string WhatText => Run.FatalError is { } fatal ? fatal
        : string.Join("; ", new[]
        {
            Run.Updated.Count > 0 ? "took " + string.Join(", ", Run.Updated) : null,
            Run.FailedApps.Count > 0 ? "failed: " + string.Join(", ", Run.FailedApps) : null,
            Run.NothingNew > 0 ? $"{Run.NothingNew} with nothing new" : null,
            Run.Apps == 0 ? "no app was due" : null,
        }.Where(s => s is not null));
    public string HowText => $"{Run.User} on {Run.Host}" + (Run.DryRun ? " (dry run)" : "");
    public IEnumerable<string?> SearchFields() => new[] { WhenText, Outcome, WhatText, HowText, Run.RunId };
}

/// <summary>A number at the top of the view; pressing it opens the list behind it.</summary>
public sealed record ActivityTile(string Key, string Label, string Value, string Hint, ActivityTab Tab, Milestone? Step, bool FailuresOnly);

public sealed partial class ActivityViewModel : ObservableObject
{
    private readonly CorePipelineService _core;
    private int _generation;
    private readonly List<ActivityAppRow> _apps = new();
    private readonly List<ActivityEventRow> _events = new();
    private readonly List<ActivityRunRow> _runs = new();

    public ActivityViewModel(CorePipelineService core)
    {
        _core = core;
        _period = ViewPrefs.GetEnum("Activity.Period", ActivityPeriod.Week);
        _tab = ViewPrefs.GetEnum("Activity.Tab", ActivityTab.Apps);
        AppRows = new ListCollectionView(_apps) { Filter = o => o is ActivityAppRow r && SearchMatcher.MatchesAny(SearchText, r.SearchFields()) };
        EventRows = new ListCollectionView(_events) { Filter = o => o is ActivityEventRow r && KeepEvent(r) };
        RunRows = new ListCollectionView(_runs) { Filter = o => o is ActivityRunRow r && SearchMatcher.MatchesAny(SearchText, r.SearchFields()) };
        _core.RunFinished += _ => Post(Refresh);
        _core.CatalogChanged += _ => Post(Refresh);
        Refresh();
    }

    public static IReadOnlyList<FilterOption> PeriodOptions { get; } = new[]
    {
        new FilterOption(nameof(ActivityPeriod.Day), "Last 24 hours", false),
        new FilterOption(nameof(ActivityPeriod.Week), "Last 7 days", false),
        new FilterOption(nameof(ActivityPeriod.Month), "Last 30 days", false),
        new FilterOption(nameof(ActivityPeriod.Quarter), "Last 90 days", false),
        new FilterOption(nameof(ActivityPeriod.All), "All history", false),
    };

    [ObservableProperty] private ActivityPeriod _period;

    /// <summary>The period as the dropdown's value (its options are <see cref="PeriodOptions"/>).</summary>
    public string PeriodKey
    {
        get => Period.ToString();
        set { if (Enum.TryParse<ActivityPeriod>(value, out var p)) Period = p; }
    }

    partial void OnPeriodChanged(ActivityPeriod value)
    {
        ViewPrefs.Set("Activity.Period", value);
        OnPropertyChanged(nameof(PeriodKey));
        Refresh();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAppsTab), nameof(IsTimelineTab), nameof(IsRunsTab))]
    private ActivityTab _tab;

    public bool IsAppsTab => Tab == ActivityTab.Apps;
    public bool IsTimelineTab => Tab == ActivityTab.Timeline;
    public bool IsRunsTab => Tab == ActivityTab.Runs;

    partial void OnTabChanged(ActivityTab value) => ViewPrefs.Set("Activity.Tab", value);

    [RelayCommand] private void ShowApps() => Tab = ActivityTab.Apps;
    [RelayCommand] private void ShowTimeline() => Tab = ActivityTab.Timeline;
    [RelayCommand] private void ShowRuns() => Tab = ActivityTab.Runs;

    [ObservableProperty] private string _searchText = "";
    partial void OnSearchTextChanged(string value) => Refilter();

    public ListCollectionView AppRows { get; }
    public ListCollectionView EventRows { get; }
    public ListCollectionView RunRows { get; }
    public ObservableCollection<ActivityTile> Tiles { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private ActivityAppRow? _selectedApp;
    public bool HasSelection => SelectedApp is not null;

    /// <summary>The timeline shows one step only (a tile was pressed); null shows every step.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStepFilter), nameof(StepFilterText))]
    private Milestone? _stepFilter;

    /// <summary>The timeline shows failures only (the Failures tile).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStepFilter), nameof(StepFilterText))]
    private bool _failuresOnly;

    public bool HasStepFilter => StepFilter is not null || FailuresOnly;
    public string StepFilterText => FailuresOnly ? "Showing failures only." : StepFilter is { } s ? $"Showing only versions {ActivityText.Label(s).ToLowerInvariant()}." : "";
    partial void OnStepFilterChanged(Milestone? value) => Refilter();
    partial void OnFailuresOnlyChanged(bool value) => Refilter();

    [RelayCommand]
    private void ClearStepFilter()
    {
        StepFilter = null;
        FailuresOnly = false;
    }

    /// <summary>A tile opens the list behind its number: the runs, or the timeline of that step.</summary>
    [RelayCommand]
    private void OpenTile(ActivityTile? tile)
    {
        if (tile is null) return;
        StepFilter = tile.Step;
        FailuresOnly = tile.FailuresOnly;
        Tab = tile.Tab;
    }

    private bool KeepEvent(ActivityEventRow r)
        => (StepFilter is not { } step || (r.Event.Milestone == step && !r.Event.Failed))
           && (!FailuresOnly || r.Event.Failed)
           && SearchMatcher.MatchesAny(SearchText, r.SearchFields());

    [ObservableProperty] private string _subtitle = "Reading the state...";
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string? _error;

    /// <summary>"No apps set up yet", "No runs in the last 7 days" ... for an empty list.</summary>
    [ObservableProperty] private string _appsEmptyText = "";
    [ObservableProperty] private string _eventsEmptyText = "";
    [ObservableProperty] private string _runsEmptyText = "";

    private void Refilter()
    {
        AppRows.Refresh();
        EventRows.Refresh();
        RunRows.Refresh();
        UpdateEmptyTexts();
    }

    private void UpdateEmptyTexts()
    {
        var period = ActivityText.Period(Period);
        AppsEmptyText = AppRows.Count > 0 ? "" : _apps.Count == 0 ? "No apps set up yet: add one from the Catalog." : "No app matches the search.";
        EventsEmptyText = EventRows.Count > 0 ? "" : _events.Count == 0 ? $"Nothing happened in {period}: no version was found, downloaded or packaged." : "Nothing matches the search or the step shown.";
        RunsEmptyText = RunRows.Count > 0 ? "" : _runs.Count == 0 ? $"No runs in {period}." : "No run matches the search.";
    }

    [RelayCommand]
    public void Refresh()
    {
        var generation = ++_generation;
        var period = Period;
        IsLoading = true;
        _ = Task.Run(() =>
        {
            try
            {
                var report = Compute(_core, period, DateTimeOffset.UtcNow);
                Post(() =>
                {
                    if (generation != _generation) return;
                    Apply(report);
                    IsLoading = false;
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
            {
                AppLogger.Warn($"Activity: the state could not be read ({ex.Message})");
                Post(() =>
                {
                    if (generation != _generation) return;
                    Error = $"The run state could not be read: {ex.Message}";
                    IsLoading = false;
                });
            }
        });
    }

    /// <summary>The report over the policies, the states, the run records and the pins as they are on disk now.</summary>
    public static ActivityReport Compute(CorePipelineService core, ActivityPeriod period, DateTimeOffset nowUtc)
    {
        // Every policy file that parses, as Apps lists them: one with a validation error still has its history (shown Invalid).
        var files = core.CatalogStore.ReadAll().Where(f => f.Entry is not null).ToList();
        var policies = files.Select(f => f.Entry!).ToList();
        var invalid = new HashSet<string>(files.Where(f => f.HasErrors).Select(f => f.Entry!.Name), StringComparer.OrdinalIgnoreCase);
        var store = core.ReadOnlyState;
        var states = store.ListApps().ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
        // Run records are kept for Logging.RetentionDays; a few hundred cover any period they can hold.
        var runs = store.ListRuns(period == ActivityPeriod.All ? 2000 : 500);
        var pins = new PinStore(core.Config.Paths.StatePath).ReadAll();
        return ActivityReport.Compute(policies, states, runs, pins, nowUtc, period, invalid);
    }

    private void Apply(ActivityReport report)
    {
        Error = null;
        var now = report.NowUtc;
        var selected = SelectedApp?.Name;
        var metadata = _core.Metadata;
        var policies = metadata is null ? null : _core.CatalogStore.ReadAll().Where(f => f.Entry is not null)
            .GroupBy(f => f.Entry!.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Entry!, StringComparer.OrdinalIgnoreCase);
        _apps.Clear();
        foreach (var a in report.Apps)
        {
            AppVisual? visual = null;
            if (metadata is not null && policies is not null && policies.TryGetValue(a.Name, out var entry))
                visual = metadata.Visual(global::AlwaysBlue.Metadata.CatalogApps.FromPolicy(_core.Config, entry));
            _apps.Add(new ActivityAppRow(a, now, visual));
        }
        _events.Clear();
        foreach (var e in report.Events) _events.Add(new ActivityEventRow(e, now));
        _runs.Clear();
        foreach (var r in report.Runs) _runs.Add(new ActivityRunRow(r, now));

        var t = report.Totals;
        var period = ActivityText.Period(report.Period);
        Tiles.Clear();
        Tiles.Add(new ActivityTile("Runs", "Runs", t.Runs.ToString("N0"), $"Runs in {period}, scheduled or started by hand. Press to list them.", ActivityTab.Runs, null, false));
        Tiles.Add(new ActivityTile("Checks", "App checks", t.AppChecks.ToString("N0"), $"How many times an app was checked in {period}, counting every app of every run.", ActivityTab.Runs, null, false));
        Tiles.Add(new ActivityTile("Found", "Versions found", t.Found.ToString("N0"), $"New versions the sources reported for the first time in {period}. Press to list them.", ActivityTab.Timeline, Milestone.Found, false));
        Tiles.Add(new ActivityTile("Downloaded", "Downloaded", t.Downloaded.ToString("N0"), $"Versions downloaded and verified in {period}: an app updated. Press to list them.", ActivityTab.Timeline, Milestone.Downloaded, false));
        Tiles.Add(new ActivityTile("Bundled", "Bundled", t.Bundled.ToString("N0"), $"Versions whose Wrapp bundle was built in {period}. Press to list them.", ActivityTab.Timeline, Milestone.Bundled, false));
        Tiles.Add(new ActivityTile("Packaged", "Packaged", t.Packaged.ToString("N0"), $"Versions wrapped into an .intunewin in {period}. Press to list them.", ActivityTab.Timeline, Milestone.Packaged, false));
        Tiles.Add(new ActivityTile("Published", "Published", t.Published.ToString("N0"), $"Versions published to Intune in {period}. Press to list them.", ActivityTab.Timeline, Milestone.Published, false));
        Tiles.Add(new ActivityTile("Failures", "Failures", t.Failures.ToString("N0"), $"Steps that failed in {period}, and runs that could not start. Press to list them.", ActivityTab.Timeline, null, true));

        Refilter();
        SelectedApp = _apps.FirstOrDefault(a => string.Equals(a.Name, selected, StringComparison.OrdinalIgnoreCase));
        var lastRun = report.Runs.FirstOrDefault();
        var waiting = report.Apps.Count(a => a.NewVersionWaiting);
        Subtitle = $"**{report.Apps.Count}** apps · **{t.AppsUpdated}** updated in {period}"
                   + (waiting > 0 ? $" · **{waiting}** with a new version waiting" : "")
                   + (lastRun is null ? "" : $" · last run {ActivityText.When(lastRun.StartedUtc, now)}");
    }

    /// <summary>Opens the selected app in Apps (its settings, files and run variants).</summary>
    [RelayCommand]
    private void OpenInApps()
    {
        if (SelectedApp is not { } row) return;
        global::AlwaysBlue.App.TryGetService<AppsViewModel>()?.SelectByName(row.Name);
        NavigationRequests.Open(NavigationSection.Apps);
    }

    private static void Post(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }
}
