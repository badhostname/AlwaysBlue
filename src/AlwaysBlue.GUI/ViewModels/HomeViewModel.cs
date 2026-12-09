// AlwaysBlue: Home as the launch pad - what the product is, one status for
// everything (StatusSummary: running, failed, awaiting evaluation, new
// versions, up to date), a few counts off the catalog, and the versions
// awaiting evaluation. The counts are computed off the UI thread, Unwrapped's
// HomeViewModel.Refresh way: a generation counter so the newest request wins,
// the result posted back.
using System.IO;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AlwaysBlue.Models;
using AlwaysBlue.Services;
using AlwaysBlue.State;

namespace AlwaysBlue.ViewModels;

/// <summary>One version waiting for its evaluation (Pending or In progress), for the Home list.</summary>
public sealed record AwaitingRow(string App, string Version, string StatusText, string AssignedText, string SinceText)
{
    public static AwaitingRow From(AppState state, VersionState vs)
    {
        var since = vs.AssignedAt ?? (vs.Notified.TryGetValue(Pipeline.NotifyEvents.NewVersion, out var told) ? told : vs.DiscoveredUtc);
        return new AwaitingRow(state.Name, vs.Version, Choices.EvaluationLabel(vs.EvaluationStatus),
            vs.AssignedTo.Count > 0 ? string.Join(", ", vs.AssignedTo) : "nobody yet",
            $"since {since.ToLocalTime():MMM d}");
    }

    /// <summary>"GoogleChrome 141.0.7390.66" for the list.</summary>
    public string Title => $"{App} {Version}";
    public string Detail => $"{StatusText}, {AssignedText}, {SinceText}";
}

/// <summary>One recent update for Home: an app's version and the furthest step it reached (or the step that failed), and when.</summary>
public sealed record RecentUpdateRow(string App, string Version, string Step, string BadgeText, string WhenText, string AgoText)
{
    public string Title => $"{App} {Version}";
    public string Detail => $"{Step} {WhenText} ({AgoText})";

    /// <summary>The newest step of each app version in the report, newest first, at most <paramref name="take"/>.</summary>
    public static List<RecentUpdateRow> From(Services.ActivityReport report, int take)
        => report.Events
            .GroupBy(e => (e.App, e.Version))
            .Select(g => g.First())   // events are newest first: the latest step of that version
            .Take(take)
            .Select(e =>
            {
                var step = ActivityText.Label(e.Milestone);
                return new RecentUpdateRow(e.DisplayName, e.Version, e.Failed ? step + " failed" : step, e.Failed ? "Failed" : step,
                    ActivityText.When(e.Utc, report.NowUtc), ActivityText.Ago(e.Utc, report.NowUtc));
            })
            .ToList();
}

public sealed partial class HomeViewModel : ObservableObject
{
    private readonly CatalogViewModel _catalog;
    private readonly CorePipelineService _core;
    private int _generation;

    public HomeViewModel(CatalogViewModel catalog, CorePipelineService core)
    {
        _catalog = catalog;
        _core = core;
        _catalog.Loaded += () => Post(Refresh);
        // An app added, saved or deleted, or a run that changed its history: the counts follow.
        _core.CatalogChanged += _ => Post(Refresh);
        _core.RunFinished += _ => Post(Refresh);
        _core.RunningChanged += _ => Post(Refresh);
        Refresh();
    }

    /// <summary>The one status for everything (Running, Failed, Awaiting evaluation, New version, Up to date) and its counts.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OverallActionText), nameof(HasOverallAction))]
    private Services.StatusSummary _overall = new(Services.OverallStatus.Idle, "Reading the app policies...", "", 0, 0, 0, 0, 0, 0);

    /// <summary>The button beside the status: where to look next.</summary>
    public string OverallActionText => Overall.Status switch
    {
        Services.OverallStatus.Running => "Open Runs",
        Services.OverallStatus.Failed => "Show the apps that need attention",
        Services.OverallStatus.AwaitingEvaluation => "See them below",
        Services.OverallStatus.NewVersion => "Show the apps with a new version waiting",
        _ => "",
    };

    public bool HasOverallAction => OverallActionText.Length > 0 && Overall.Status != Services.OverallStatus.AwaitingEvaluation;

    [RelayCommand]
    private void OverallAction()
    {
        switch (Overall.Status)
        {
            case Services.OverallStatus.Running: NavigationRequests.Open(NavigationSection.Runs); break;
            case Services.OverallStatus.Failed:
                global::AlwaysBlue.App.GetService<AppsViewModel>().Filter.NeedsAttention();
                NavigationRequests.Open(NavigationSection.Apps);
                break;
            case Services.OverallStatus.NewVersion:
                // The same rule as the count (AppRow.HasNewVersion), so the list shows exactly the apps counted.
                global::AlwaysBlue.App.GetService<AppsViewModel>().Filter.NewVersions();
                NavigationRequests.Open(NavigationSection.Apps);
                break;
            default: NavigationRequests.Open(NavigationSection.Apps); break;
        }
    }

    /// <summary>"596", or "—" before the catalog has loaded.</summary>
    [ObservableProperty] private string _evergreenCount = "—";
    [ObservableProperty] private string _alwaysBlueCount = "—";
    [ObservableProperty] private string _enabledCount = "—";

    /// <summary>Versions still Pending or In progress across every app, newest first; "—" until the state has been read.</summary>
    [ObservableProperty] private string _awaitingCount = "—";
    public ObservableCollection<AwaitingRow> Awaiting { get; } = new();
    public bool HasAwaiting => Awaiting.Count > 0;

    /// <summary>One line under the cards: where the counts come from.</summary>
    [ObservableProperty] private string _catalogLine = "Reading the catalog...";

    /// <summary>"Last run Today 15:16: 17 apps checked, 6 new versions, none failed" (or that no run has happened yet).</summary>
    [ObservableProperty] private string _lastRunLine = "Reading the runs...";

    /// <summary>"3 apps updated in the last 7 days".</summary>
    [ObservableProperty] private string _updatedLine = "";

    /// <summary>The latest step of the newest app versions this week (Activity has the rest).</summary>
    public ObservableCollection<RecentUpdateRow> RecentUpdates { get; } = new();
    public bool HasRecentUpdates => RecentUpdates.Count > 0;

    /// <summary>Reads the counts off the UI thread; the newest request wins.</summary>
    public void Refresh()
    {
        var snapshot = _catalog.Snapshot;
        var generation = ++_generation;
        _ = Task.Run(() =>
        {
            var evergreen = snapshot.Count(e => e.Source == CatalogSource.EvergreenSource);
            var alwaysBlue = snapshot.Count(e => e.Source == CatalogSource.AlwaysBlueSource);
            var winget = snapshot.Count(e => e.Source == CatalogSource.WinGetSource);
            // Enabled apps are the policy files in catalog/ (AlwaysBlue.Core), not a manifest flag.
            int enabled;
            string policyLine;
            Services.StatusSummary? overall = null;
            try
            {
                var policies = _core.CatalogStore.LoadAll();
                enabled = policies.Entries.Count(e => e.Enabled);
                try
                {
                    var states = _core.ReadOnlyState.ListApps().ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
                    var pins = new State.PinStore(_core.Config.Paths.StatePath).ReadAll();
                    overall = Services.StatusSummary.Compute(policies.Entries, states, _core.IsRunning ? 1 : 0, pins, DateTimeOffset.UtcNow);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
                {
                    AppLogger.Warn($"Home: the state could not be read for the status ({ex.Message})");
                }
                var errors = policies.Issues.Count(i => i.Severity == "Error");
                policyLine = $"{policies.Entries.Count:N0} app{(policies.Entries.Count == 1 ? "" : "s")} set up in Apps, {enabled:N0} enabled{(errors > 0 ? $" ({errors} problem(s): see Apps)" : "")}";
            }
            catch (Exception ex)
            {
                enabled = 0;
                policyLine = $"the app policies could not be read: {ex.Message}";
            }
            var line = snapshot.Count == 0
                ? (_catalog.IsLoading ? "Reading the catalog..." : "No catalog apps found. The Load catalog card in Runs shows the folders it reads.")
                : $"{evergreen + alwaysBlue:N0} apps in the catalog{(winget > 0 ? $" and {winget:N0} winget packages" : "")} · {policyLine}";
            // Versions waiting for a technician: a cheap read of the state files, no PowerShell.
            List<AwaitingRow> awaiting;
            try
            {
                awaiting = _core.ReadOnlyState.ListApps()
                    .SelectMany(a => a.Versions.Values.Where(v => v.EvaluationStatus is EvaluationStatus.Pending or EvaluationStatus.InProgress)
                        .OrderByDescending(v => v.DiscoveredUtc).Select(v => AwaitingRow.From(a, v)))
                    .ToList();
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Home: the run history could not be read ({ex.Message})");
                awaiting = new List<AwaitingRow>();
            }
            // The week's activity: the last run and the latest updates (the Activity view's numbers, same report).
            List<RecentUpdateRow> recent;
            string lastRunLine, updatedLine;
            try
            {
                var report = ActivityViewModel.Compute(_core, Services.ActivityPeriod.Week, DateTimeOffset.UtcNow);
                recent = RecentUpdateRow.From(report, 6);
                // The last run, even when it is older than the week.
                var last = report.Runs.FirstOrDefault() ?? _core.ReadOnlyState.ListRuns(1).Select(Services.ActivityReport.Digest).FirstOrDefault();
                lastRunLine = last is null ? "No run yet: Runs starts one, or the service runs apps on their schedules."
                    : $"Last run {ActivityText.When(last.StartedUtc, report.NowUtc)}: {last.Apps} app{(last.Apps == 1 ? "" : "s")} checked, "
                      + $"{(last.NewVersions == 0 ? "nothing new" : $"{last.NewVersions} new version{(last.NewVersions == 1 ? "" : "s")}")}, "
                      + $"{(last.Failed == 0 && last.FatalError is null ? "none failed" : $"{Math.Max(last.Failed, 1)} failed")}";
                updatedLine = $"{report.Totals.AppsUpdated} app{(report.Totals.AppsUpdated == 1 ? "" : "s")} updated, {report.Totals.Runs} run{(report.Totals.Runs == 1 ? "" : "s")} in the last 7 days";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
            {
                AppLogger.Warn($"Home: the activity could not be read ({ex.Message})");
                recent = new List<RecentUpdateRow>();
                lastRunLine = "The runs could not be read: " + ex.Message;
                updatedLine = "";
            }
            Post(() =>
            {
                if (generation != _generation) return;
                LastRunLine = lastRunLine;
                UpdatedLine = updatedLine;
                RecentUpdates.Clear();
                foreach (var r in recent) RecentUpdates.Add(r);
                OnPropertyChanged(nameof(HasRecentUpdates));
                EvergreenCount = evergreen.ToString("N0");
                AlwaysBlueCount = alwaysBlue.ToString("N0");
                EnabledCount = enabled.ToString("N0");
                CatalogLine = line;
                Awaiting.Clear();
                foreach (var a in awaiting) Awaiting.Add(a);
                AwaitingCount = awaiting.Count.ToString("N0");
                OnPropertyChanged(nameof(HasAwaiting));
                if (overall is not null) Overall = overall;
            });
        });
    }

    /// <summary>Opens the app in Apps, so the Evaluation action is one click away.</summary>
    [RelayCommand]
    private void OpenAwaiting(AwaitingRow? row)
    {
        if (row is null) return;
        global::AlwaysBlue.App.GetService<AppsViewModel>().SelectByName(row.App);
        NavigationRequests.Open(NavigationSection.Apps);
    }

    [RelayCommand]
    private void OpenCatalog() => NavigationRequests.Open(NavigationSection.Catalog);

    [RelayCommand]
    private void OpenApps() => NavigationRequests.Open(NavigationSection.Apps);

    [RelayCommand]
    private void OpenRuns() => NavigationRequests.Open(NavigationSection.Runs);

    [RelayCommand]
    private void OpenActivity() => NavigationRequests.Open(NavigationSection.Activity);

    private static void Post(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }
}
