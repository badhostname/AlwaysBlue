// AlwaysBlue: the Catalog section - every manifest AlwaysBlue knows, and the
// packages of winget's index, read off the UI thread as a background job
// ("Load catalog"), filtered instantly and locally (Unwrapped's SearchMatcher
// style: every term must match the name or the application, case-insensitive).
// The pane on the right shows the selected app's details (description, links,
// its winget package) and its manifest.
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AlwaysBlue.Catalog;
using AlwaysBlue.Models;
using AlwaysBlue.Services;
using AlwaysBlue.Views.Dialogs;

namespace AlwaysBlue.ViewModels;

/// <summary>How the Catalog lists its apps.</summary>
public enum CatalogViewMode
{
    /// <summary>The table, one row per app.</summary>
    List,
    /// <summary>Cards with a 44 px icon, the name, the ID and the source.</summary>
    Cards,
    /// <summary>64 px icons with the name under them.</summary>
    Tiles,
}

/// <summary>What the Catalog is sorted by.</summary>
public enum CatalogOrder
{
    Name,
    Id,
    Source,
}

public sealed partial class CatalogViewModel : ObservableObject
{
    private readonly CatalogSource _source;
    private readonly BackgroundJobTracker _jobs;
    private readonly CorePipelineService _core;
    private readonly AppsViewModel _apps;
    private ObservableCollection<ManifestEntry> _entries = new();
    private IReadOnlyList<ManifestEntry> _snapshot = Array.Empty<ManifestEntry>();
    private int _generation;
    private int _detailsGeneration;
    private CancellationTokenSource? _detailsCts;

    public CatalogViewModel(CatalogSource source, BackgroundJobTracker jobs, CorePipelineService core, AppsViewModel apps)
    {
        _source = source;
        _jobs = jobs;
        _core = core;
        _apps = apps;
        _core.CatalogChanged += _ => MarkPolicies();
        _viewMode = ViewPrefs.GetEnum("Catalog.ViewMode", CatalogViewMode.List);
        _orderBy = ViewPrefs.GetEnum("Catalog.OrderBy", CatalogOrder.Name);
        Filter.Scope = ViewPrefs.GetEnum("Catalog.Scope", CatalogScope.All);
        _rows = NewView(_entries);
        Filter.Changed += () =>
        {
            ViewPrefs.Set("Catalog.Scope", Filter.Scope);
            OnPropertyChanged(nameof(IsFiltered));
            Refilter();
        };
        if (Metadata is not null)
        {
            Metadata.CrosswalkChanged += OnCrosswalkChanged;
            Metadata.DetailsChanged += OnCrosswalkChanged;
        }
    }

    /// <summary>The source bar and the column conditions (the Filter dialog; remembered).</summary>
    public CatalogFilter Filter { get; } = new("Catalog.Conditions");

    /// <summary>The source bar above the list: All, Evergreen, Custom, winget, each with how many apps match.</summary>
    public IReadOnlyList<ScopeOption> ScopeOptions { get; } = new[]
    {
        new ScopeOption(CatalogScope.All, "All"),
        new ScopeOption(CatalogScope.Evergreen, "Evergreen"),
        new ScopeOption(CatalogScope.Custom, "Custom"),
        new ScopeOption(CatalogScope.WinGet, "winget"),
    };

    /// <summary>Something in the pane is not at its default (the Filters button is highlighted).</summary>
    /// <summary>A column condition is in force (the Filter button shows how many).</summary>
    public bool IsFiltered => Filter.ByColumn.IsActive;

    /// <summary>
    /// The column filter dialog (Unwrapped's): conditions on any column, with "is one of" ticking from the values every
    /// catalog app holds (all sources, not only those shown). <paramref name="column"/> (a header's "Filter by ...") starts a condition on it.
    /// </summary>
    [RelayCommand]
    private async Task FilterByColumnAsync(string? column)
    {
        var columns = Filter.ByColumn.Columns.Select(c => new Views.ColumnFilterDialog.Column(c.Key, c.Header)).ToList();
        var rows = _snapshot;
        var result = await Views.ColumnFilterDialog.ShowAsync("Filter the catalog by column", columns, Filter.ByColumn.Conditions,
            key => Filter.ByColumn.Distinct(rows, key), column);
        if (result is not null) Filter.ByColumn.Set(result);
    }

    [RelayCommand]
    private void ClearColumnFilters() => Filter.ByColumn.Clear();


    public IReadOnlyList<Choice<CatalogViewMode>> ViewModeChoices { get; } = new[]
    {
        new Choice<CatalogViewMode>(CatalogViewMode.List, "List"),
        new Choice<CatalogViewMode>(CatalogViewMode.Cards, "Cards"),
        new Choice<CatalogViewMode>(CatalogViewMode.Tiles, "Tiles"),
    };

    public IReadOnlyList<Choice<CatalogOrder>> OrderChoices { get; } = new[]
    {
        new Choice<CatalogOrder>(CatalogOrder.Name, "Name"),
        new Choice<CatalogOrder>(CatalogOrder.Id, "ID"),
        new Choice<CatalogOrder>(CatalogOrder.Source, "Source"),
    };

    /// <summary>List, cards or tiles; remembered.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsListMode), nameof(IsCardsMode), nameof(IsTilesMode))]
    private CatalogViewMode _viewMode;
    partial void OnViewModeChanged(CatalogViewMode value) => ViewPrefs.Set("Catalog.ViewMode", value);

    public bool IsListMode => ViewMode == CatalogViewMode.List;
    public bool IsCardsMode => ViewMode == CatalogViewMode.Cards;
    public bool IsTilesMode => ViewMode == CatalogViewMode.Tiles;

    /// <summary>The order of every view mode; remembered. The table's column headers sort too.</summary>
    [ObservableProperty] private CatalogOrder _orderBy;
    partial void OnOrderByChanged(CatalogOrder value)
    {
        ViewPrefs.Set("Catalog.OrderBy", value);
        ApplyOrder(Rows);
    }

    private ICollectionView NewView(ObservableCollection<ManifestEntry> entries)
    {
        var view = CollectionViewSource.GetDefaultView(entries);
        view.Filter = Matches;
        ApplyOrder(view);
        return view;
    }

    /// <summary>
    /// The order, as a typed comparer (sorting by property name would reflect over thousands of winget rows on
    /// every keystroke). The rows are loaded in name order, so Name needs no sort at all.
    /// </summary>
    private void ApplyOrder(ICollectionView view)
    {
        if (view is not ListCollectionView list) return;
        list.SortDescriptions.Clear();
        list.CustomSort = OrderBy switch
        {
            CatalogOrder.Id => Comparer<ManifestEntry>.Create((a, b) => Compare(a.Application, b.Application, a, b)),
            CatalogOrder.Source => Comparer<ManifestEntry>.Create((a, b) => Compare(a.Source, b.Source, a, b)),
            _ => null,
        } is { } comparer ? new EntryComparer(comparer) : null;

        static int Compare(string x, string y, ManifestEntry a, ManifestEntry b)
        {
            var c = string.Compare(x, y, StringComparison.OrdinalIgnoreCase);
            return c != 0 ? c : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed class EntryComparer(IComparer<ManifestEntry> inner) : System.Collections.IComparer
    {
        public int Compare(object? x, object? y) => x is ManifestEntry a && y is ManifestEntry b ? inner.Compare(a, b) : 0;
    }

    /// <summary>The descriptions, icons and winget list; null when metadata is off (and in the test host).</summary>
    public CatalogMetadata? Metadata => _core.Metadata;

    /// <summary>The grid's rows: the manifests, filtered by the search box and the source.</summary>
    [ObservableProperty] private ICollectionView _rows;

    /// <summary>Every manifest as last loaded, unfiltered - Home counts from this.</summary>
    public IReadOnlyList<ManifestEntry> Snapshot => _snapshot;

    /// <summary>Raised on the UI thread after a load replaced the rows.</summary>
    public event Action? Loaded;

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private bool _isLoading;

    /// <summary>The header's line: counts with **bold** numbers and when the lists were read.</summary>
    [ObservableProperty] private string _subtitle = "";

    /// <summary>The subtitle as plain text (tests, the status of the load job).</summary>
    public string CountText => Subtitle.Replace("**", "");

    /// <summary>How many apps of each source match the search and the conditions (the source bar's numbers).</summary>
    public SourceCounts Counts { get; private set; } = new(0, 0, 0);

    // How many apps an app policy uses, for the subtitle (of every app, whatever the search).
    [ObservableProperty] private int _inAppsCount;

    /// <summary>When the lists were last read.</summary>
    private DateTime? _loadedAt;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyPropertyChangedFor(nameof(SelectedJson))]
    [NotifyPropertyChangedFor(nameof(SelectedTitle))]
    [NotifyPropertyChangedFor(nameof(EnableButtonText))]
    private ManifestEntry? _selectedEntry;

    public bool HasSelection => SelectedEntry is not null;
    public string SelectedJson => SelectedEntry?.Json ?? string.Empty;
    public string SelectedTitle => SelectedEntry is { } e ? $"{e.Name}  ·  {e.Application}" : string.Empty;

    /// <summary>Where the manifests come from, for the header line.</summary>
    public string PathsText => $"Evergreen: {_source.EvergreenAppsPath}   AlwaysBlue: {_source.AlwaysBlueAppsPath}";

    // ---------------- details of the selected app ----------------

    /// <summary>The selected app's description, links and winget package; null until loaded (or without metadata).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetails), nameof(ShowDetailsPlaceholder))]
    private CatalogDetails? _details;

    public bool HasDetails => Details is not null;

    /// <summary>The details are being read (the winget manifest, the icon).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowDetailsPlaceholder))]
    private bool _isLoadingDetails;

    /// <summary>"Loading..." rows: a read is running and nothing was kept to show meanwhile.</summary>
    public bool ShowDetailsPlaceholder => IsLoadingDetails && Details is null;

    /// <summary>Why the details could not be read, when they could not.</summary>
    [ObservableProperty] private string? _detailsError;

    /// <summary>The manifest's JSON card is open (it starts closed when there are details to show).</summary>
    [ObservableProperty] private bool _isManifestExpanded;

    partial void OnSelectedEntryChanged(ManifestEntry? value)
    {
        IsManifestExpanded = Metadata is null;
        LoadDetails(value, refresh: false);
    }

    private void LoadDetails(ManifestEntry? entry, bool refresh)
    {
        _detailsCts?.Cancel();
        var generation = ++_detailsGeneration;
        DetailsError = null;
        if (entry is null || Metadata is not { } metadata)
        {
            Details = null;
            IsLoadingDetails = false;
            return;
        }
        var app = entry.AsCatalogApp();
        // What was kept shows at once; the fresh read replaces it.
        Details = refresh ? Details : metadata.CachedDetails(app);
        IsLoadingDetails = true;
        var cts = _detailsCts = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try
            {
                // The text first; the icon follows when it has to be downloaded.
                var details = await metadata.LoadDetailsAsync(app, refresh, cts.Token).ConfigureAwait(false);
                Post(() =>
                {
                    if (generation != _detailsGeneration) return;
                    Details = details;
                    IsLoadingDetails = false;
                    if (details.HasIcon && entry.Visual is { HasIcon: false } v) v.Icon = details.Icon;
                    if (details.HasDescription && entry.Visual is { } visual) visual.Description = details.Description;
                });
                if (await metadata.WithIconAsync(details, cts.Token).ConfigureAwait(false) is { } withIcon)
                    Post(() =>
                    {
                        if (generation != _detailsGeneration) return;
                        Details = withIcon;
                        if (entry.Visual is { HasIcon: false } v) v.Icon = withIcon.Icon;
                    });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                AppLogger.Warn($"Catalog: details of {app.Source}/{app.App} could not be read ({ex.Message})");
                Post(() =>
                {
                    if (generation != _detailsGeneration) return;
                    IsLoadingDetails = false;
                    DetailsError = ex.Message;
                });
            }
        });
    }

    /// <summary>Read the selected app's details again (the winget manifest and the icon), ignoring what was kept.</summary>
    [RelayCommand]
    private void RefreshDetails() => LoadDetails(SelectedEntry, refresh: true);

    /// <summary>Confirms the suggested winget package as this app's.</summary>
    [RelayCommand]
    private void ConfirmWinGet()
    {
        if (SelectedEntry is null || Details?.Match.WinGetId is not { } id || Metadata is null) return;
        Record(() => Metadata.Confirm(SelectedEntry.AsCatalogApp(), id));
    }

    /// <summary>Records that this app has no winget package.</summary>
    [RelayCommand]
    private void NoWinGet()
    {
        if (SelectedEntry is null || Metadata is null) return;
        Record(() => Metadata.Confirm(SelectedEntry.AsCatalogApp(), null));
    }

    /// <summary>Forgets the confirmed answer, so the app is suggested again.</summary>
    [RelayCommand]
    private void ForgetWinGet()
    {
        if (SelectedEntry is null || Metadata is null) return;
        Record(() => Metadata.Forget(SelectedEntry.AsCatalogApp()));
    }

    /// <summary>Choose the winget package from a search of winget's index.</summary>
    [RelayCommand]
    private async Task ChooseWinGetAsync()
    {
        var entry = SelectedEntry;
        if (entry is null || Metadata is null) return;
        var index = Metadata.Service.Index.Current ?? await Metadata.EnsureIndexAsync();
        if (index is null)
        {
            await FluentDialog.ShowWarningAsync("No winget list yet",
                "winget's package list has not been downloaded yet, so there is nothing to choose from. Check the internet access, then press Refresh.");
            return;
        }
        var vm = new WinGetPickerViewModel(index, entry.Name, Details?.Match.Suggestions.Select(s => s.Package) ?? Enumerable.Empty<global::AlwaysBlue.Metadata.WinGetPackage>(),
            Details?.Match.WinGetId);
        var ok = await FluentDialog.ShowFormAsync($"Which winget package is {entry.Name}?", new WinGetPickerDialog { DataContext = vm }, "Use this package", "Cancel", 760);
        if (!ok || vm.Selected is null) return;
        Record(() => Metadata.Confirm(entry.AsCatalogApp(), vm.Selected.Id));
    }

    /// <summary>Set the app's publisher, description, homepage and icon by hand (the catalog folder's _metadata.json).</summary>
    [RelayCommand]
    private async Task EditDetailsAsync()
    {
        var entry = SelectedEntry;
        if (entry is null || Metadata is null) return;
        var app = entry.AsCatalogApp();
        var vm = new EditDetailsViewModel(app, entry.Name, Details?.Metadata, Metadata.ChosenDetails(app), Metadata, Details?.Icon ?? entry.Visual?.Icon);
        await ShowEditDetailsAsync(vm);
    }

    /// <summary>Shows the Edit details form until it is saved or cancelled (a save that fails keeps the form open with the error).</summary>
    public static async Task<bool> ShowEditDetailsAsync(EditDetailsViewModel vm)
    {
        var dialog = new EditDetailsDialog { DataContext = vm };
        while (await FluentDialog.ShowFormAsync(vm.Title, dialog, "Save", "Cancel", 720))
        {
            if (vm.Save()) return true;
        }
        return false;
    }

    private void Record(Action change)
    {
        try { change(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DetailsError = $"The answer could not be written to {Metadata?.Service.Crosswalk.Path}: {ex.Message}";
        }
    }

    private void OnCrosswalkChanged()
    {
        if (SelectedEntry is { } e)
        {
            if (e.Visual is { } v) { v.Reset(); e.Visual = Metadata?.Visual(e.AsCatalogApp()); }
            LoadDetails(e, refresh: false);
        }
    }

    // ---------------- list ----------------

    partial void OnSearchTextChanged(string value) => Refilter();

    private void Refilter()
    {
        Rows.Refresh();
        UpdateCount();
    }

    /// <summary>The conditions, the source bar and the search box decide (CatalogFilter, unit-tested).</summary>
    private bool Matches(object obj) => obj is ManifestEntry e && Filter.Matches(e, SearchText);

    /// <summary>The subtitle and the source bar's numbers.</summary>
    private void UpdateCount()
    {
        var total = _snapshot.Count;
        Counts = Filter.Count(_snapshot, SearchText);
        OnPropertyChanged(nameof(Counts));
        foreach (var o in ScopeOptions) o.Count = Counts[o.Value];
        var shown = Counts[Filter.Scope];
        InAppsCount = _snapshot.Count(e => e.InCatalog);
        var read = _loadedAt is { } at ? $" · read {at:HH:mm}" : "";
        var unfiltered = SearchText.Trim().Length == 0 && Filter.Scope == CatalogScope.All && !Filter.ByColumn.IsActive;
        Subtitle = total == 0
            ? (IsLoading ? "Loading the catalog..." : "No apps found")
            : unfiltered
                ? $"**{total:N0}** apps: **{Counts.Evergreen:N0}** Evergreen, **{Counts.Custom:N0}** custom, **{Counts.WinGet:N0}** winget · **{InAppsCount:N0}** in Apps" + read
                : $"**{shown:N0}** of {total:N0} apps match" + read;
        OnPropertyChanged(nameof(CountText));
    }

    /// <summary>Reads the manifests (and winget's index) again, as a background job; the newest load wins.</summary>
    [RelayCommand]
    public void Load()
    {
        if (IsLoading) return;
        IsLoading = true;
        UpdateCount();
        var generation = ++_generation;
        var handle = _jobs.BeginJob("Load catalog");
        handle.AllowStop();
        var job = handle.Job!;
        var metadata = Metadata;
        _ = Task.Run(async () =>
        {
            try
            {
                handle.SetStatus("Reading manifests...");
                var entries = _source.Load(job.ProgressReporter, job.Token).ToList();
                if (metadata is not null)
                {
                    handle.SetStatus("Reading winget's package list...");
                    var index = await metadata.EnsureIndexAsync(job.Token).ConfigureAwait(false);
                    if (index is not null)
                    {
                        entries.AddRange(CatalogSource.WinGetEntries(index));
                        entries.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
                        handle.SetDetail("winget packages", index.Packages.Count.ToString("N0"));
                    }
                    else handle.SetDetail("winget packages", $"none: {metadata.Service.Index.LastError ?? "the list could not be downloaded"}");
                    foreach (var e in entries) e.Visual = metadata.Visual(e.AsCatalogApp());
                }
                Post(() =>
                {
                    if (generation != _generation) return;
                    var selectedKey = SelectedEntry is { } s ? (s.Source, s.Application) : default;
                    _snapshot = entries;
                    // A new collection and view rather than thousands of Adds against a filtered view.
                    _entries = new ObservableCollection<ManifestEntry>(entries);
                    Rows = NewView(_entries);
                    _loadedAt = DateTime.Now;
                    SelectedEntry = selectedKey == default ? null
                        : entries.FirstOrDefault(e => e.Source == selectedKey.Source && e.Application == selectedKey.Application);
                    IsLoading = false;
                    UpdateCount();
                    Loaded?.Invoke();
                    MarkPolicies();
                });
                handle.SetDetail("Catalog apps", entries.Count(e => !e.IsWinGet).ToString("N0"));
                handle.SetDetail("Evergreen folder", _source.EvergreenAppsPath);
                handle.SetDetail("Custom apps folder", _source.AlwaysBlueAppsPath);
                handle.Complete($"{entries.Count(e => !e.IsWinGet):N0} catalog apps read" + (entries.Any(e => e.IsWinGet) ? $", {entries.Count(e => e.IsWinGet):N0} winget packages" : ""));
            }
            catch (OperationCanceledException)
            {
                Post(() => { if (generation == _generation) { IsLoading = false; UpdateCount(); } });
                handle.Stopped("Stopped before the catalog was read");
            }
            catch (Exception ex)
            {
                AppLogger.Exception("Catalog: load failed", ex);
                Post(() => { if (generation == _generation) { IsLoading = false; UpdateCount(); } });
                handle.Fail(ex.Message);
            }
        });
    }
    // ---------------- Catalog policies ----------------

    /// <summary>"Add to Apps…" for an app not set up yet, "Open in Apps" once an app policy uses it.</summary>
    public string EnableButtonText => SelectedEntry?.InCatalog == true ? "Open in Apps" : "Add to Apps…";

    /// <summary>
    /// Marks each manifest with the catalog policy that uses it (matched on
    /// provider and app function), off the UI thread. Runs after every load
    /// and every catalog change made through the GUI.
    /// </summary>
    private void MarkPolicies()
    {
        var entries = _snapshot;
        if (entries.Count == 0) return;
        _ = Task.Run(() =>
        {
            Dictionary<string, string> byApp;
            try
            {
                byApp = _core.CatalogStore.ReadAll()
                    .Where(f => f.Entry is not null)
                    .GroupBy(f => Key(f.Entry!.Source.Provider.ToString(), f.Entry!.Source.App), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => string.Join(", ", g.Select(f => f.Name)), StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Catalog: could not read the catalog policies ({ex.Message})");
                return;
            }
            Post(() =>
            {
                foreach (var e in entries)
                    e.PolicyName = byApp.TryGetValue(Key(e.Source, e.Application), out var name) ? name : null;
                OnPropertyChanged(nameof(EnableButtonText));
                // "In Apps only" and the counts depend on the marks.
                if (Filter.ByColumn.IsActive) Rows.Refresh();
                UpdateCount();
            });
        });

        static string Key(string provider, string app) => provider + "|" + app;
    }

    /// <summary>
    /// Enable: create a catalog policy for the selected manifest (a form with
    /// a live version check), then open it in Apps. When a policy already uses
    /// the manifest, open that one instead.
    /// </summary>
    [RelayCommand]
    private async Task EnableSelectedAsync()
    {
        var manifest = SelectedEntry;
        if (manifest is null) return;
        if (manifest.PolicyName is { } existing)
        {
            _apps.SelectByName(existing.Split(", ")[0]);
            NavigationRequests.Open(NavigationSection.Apps);
            return;
        }

        var names = await Task.Run(() => _core.CatalogStore.ReadAll().Select(f => f.Name).ToList());
        var vm = new EnableAppViewModel(_core, manifest, names);
        string? created = null;
        while (created is null)
        {
            // A fresh view each time: a closed dialog keeps its content as a logical child.
            var ok = await FluentDialog.ShowFormAsync($"Add {manifest.Name} to Apps", new EnableAppDialog { DataContext = vm }, "Add", "Cancel", 860);
            if (!ok) return;
            vm.Error = vm.Validate();
            if (vm.Error is not null) continue;

            var handle = _jobs.BeginJob($"Add {vm.Name} to Apps");
            try
            {
                handle.SetStatus("Writing the app policy...");
                var path = await vm.CreateAsync();
                handle.SetDetail("App policy", path);
                handle.Complete(vm.EnableNow
                    ? "Added to Apps and enabled: scheduled runs pick it up"
                    : "Added to Apps, not scheduled yet: turn on Enabled in Apps when it's ready");
                created = vm.Name.Trim();
            }
            catch (Exception ex)
            {
                handle.Fail(ex.Message);
                vm.Error = ex.Message;
            }
        }

        AppLogger.Info($"Catalog: added {manifest.Source} {manifest.Application} to Apps as {created} (enabled: {vm.EnableNow})");
        _core.NotifyCatalogChanged(created);
        _apps.SelectByName(created, vm.EnableNow
            ? $"Added to Apps and enabled: scheduled runs pick {created} up when it is due."
            : "Added to Apps, not scheduled yet: turn on Enabled below when it's ready, then Save.");
        NavigationRequests.Open(NavigationSection.Apps);
    }

    /// <summary>
    /// New app function: scaffold Get-&lt;Name&gt;.ps1 and its manifest from a
    /// pattern (New-AlwaysBlueApp), run it once, show what it found, then
    /// offer to enable it.
    /// </summary>
    [RelayCommand]
    private async Task NewAppFunctionAsync()
    {
        var vm = new NewAppFunctionViewModel(_core);
        SafeFireAndForget.Run(vm.LoadPatternsAsync, "catalog-patterns");
        NewAppResult? result = null;
        while (result is null)
        {
            var ok = await FluentDialog.ShowFormAsync("New custom app", new NewAppFunctionDialog { DataContext = vm }, "Create", "Cancel", 760);
            if (!ok) return;
            vm.Error = vm.Validate();
            if (vm.Error is not null) continue;

            var handle = _jobs.BeginJob($"New custom app {vm.Name}");
            try
            {
                handle.SetStatus("Writing the custom app, then trying it once...");
                result = await vm.CreateAsync();
                handle.SetDetail("Script", result.FunctionPath);
                handle.SetDetail("Manifest", result.ManifestPath);
                if (result.TestError is null) handle.Complete($"Created; a first check found {result.TestCandidates.Count} download(s)");
                else handle.Fail($"Created, but the first check failed: {result.TestError}");
            }
            catch (Exception ex)
            {
                handle.Fail(ex.Message);
                vm.Error = ex.Message;
            }
        }

        var application = vm.Name.Trim();
        var loaded = WaitForLoadAsync();
        Load();

        var md = new System.Text.StringBuilder();
        md.AppendLine($"The custom app **{application}** is written (a PowerShell script and its manifest):\n");
        md.AppendLine($"- `{result.FunctionPath}`");
        md.AppendLine($"- `{result.ManifestPath}`\n");
        if (result.TestError is null)
        {
            md.AppendLine($"A first check found **{result.TestCandidates.Count}** download(s):\n");
            md.AppendLine("| Version | Architecture | Type | URL |");
            md.AppendLine("|---|---|---|---|");
            foreach (var c in result.TestCandidates.Take(8))
                md.AppendLine($"| {c.Version} | {c.Architecture} | {c.Type} | {c.Uri} |");
            if (result.TestCandidates.Count > 8) md.AppendLine($"\n...and {result.TestCandidates.Count - 8} more.");
            md.AppendLine("\nAdd it to Apps to give it a schedule, a filter and a bundle.");
        }
        else
        {
            md.AppendLine($"> The first check did not work: {result.TestError}\n");
            md.AppendLine("Open the manifest and adjust the match patterns. Then select the app in the Catalog, press Add to Apps… and use Check versions there to try it again.");
        }

        var owner = System.Windows.Application.Current?.MainWindow;
        if (owner is null) return;
        var enable = await FluentDialog.ConfirmMarkdownAsync($"Custom app {application} created", md.ToString(), owner,
            result.TestError is null ? "Add to Apps…" : "Open the manifest", "Close");
        if (!enable) return;
        if (result.TestError is not null) { AppsViewModel.OpenFile(result.ManifestPath); return; }

        await loaded;
        var entry = _snapshot.FirstOrDefault(e => e.Source == CatalogSource.AlwaysBlueSource
                                                  && string.Equals(e.Application, application, StringComparison.OrdinalIgnoreCase));
        if (entry is null)
        {
            await FluentDialog.ShowWarningAsync("Not in the catalog yet",
                $"The catalog does not list {application} yet. Press Refresh, then select it and press Add to Apps…");
            return;
        }
        SearchText = "";
        SelectedEntry = entry;
        await EnableSelectedAsync();
    }

    /// <summary>Completes after the next load lands (or after 60 seconds, so a failed load never hangs a command).</summary>
    private Task WaitForLoadAsync()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler() { Loaded -= Handler; tcs.TrySetResult(); }
        Loaded += Handler;
        return Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(60)));
    }

    private static void Post(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }
}
