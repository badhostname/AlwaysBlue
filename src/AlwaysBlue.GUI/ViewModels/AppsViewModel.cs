// AlwaysBlue: the Apps section - every catalog policy (catalog\<Name>.json),
// with what the state store remembers about it, and the policy editor for the
// selected one. Files are read off the UI thread; the list refreshes after
// every run and every catalog change made through the GUI.
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AlwaysBlue.Catalog;
using AlwaysBlue.Models;
using AlwaysBlue.Pipeline;
using AlwaysBlue.Services;
using AlwaysBlue.State;
using AlwaysBlue.Views.Dialogs;

namespace AlwaysBlue.ViewModels;

/// <summary>One catalog policy in the list.</summary>
public sealed class AppRow
{
    public required string Name { get; init; }
    public required string Path { get; init; }
    public CatalogEntry? Entry { get; init; }
    public IReadOnlyList<CatalogIssue> Issues { get; init; } = Array.Empty<CatalogIssue>();
    public AppState? State { get; init; }

    /// <summary>The app's icon and description (null when metadata is off or the file does not parse).</summary>
    public AppVisual? Visual { get; init; }

    public string DisplayName => Entry is { DisplayName.Length: > 0 } e ? e.DisplayName : Name;
    public string SourceText => Entry is null ? "" : $"{Entry.Source.Provider} · {Entry.Source.App}";
    public bool Enabled => Entry?.Enabled ?? false;
    public string CurrentVersion => State?.CurrentVersion ?? "";
    // Short enough for the list's narrow columns ("Oct 22 16:05").
    public string LastCheckText => State?.LastCheckUtc is { } d ? d.ToLocalTime().ToString("MMM d HH:mm") : "never";
    public string NextCheckText => State?.NextCheckUtc is { } d ? d.ToLocalTime().ToString("MMM d HH:mm") : "next run";
    public int ErrorCount => Issues.Count(i => i.Severity == "Error");

    /// <summary>The technicians' pins on this app (PinStore), read with the list.</summary>
    public PinVerdict Pin { get; init; } = PinVerdict.None;

    /// <summary>
    /// The last check found a newer version that is not taken yet: too young for the release age, held by a pin,
    /// paused, or its run did not reach the end. The rule Home's status counts ("new versions not taken",
    /// StatusSummary), so the nav bubble, the filter and Home agree.
    /// </summary>
    public bool HasNewVersion =>
        Entry is { Enabled: true } && State is { LastErrorCode: null, LastSeenVersion: { } seen }
        && !string.Equals(seen, State.CurrentVersion, StringComparison.OrdinalIgnoreCase);

    /// <summary>Invalid, Disabled, Paused, Degraded, Failed, Pinned, Never run, New version or Succeeded, in that order of precedence.</summary>
    public string Status =>
        Entry is null || ErrorCount > 0 ? "Invalid"
        : !Entry.Enabled ? "Disabled"
        : Entry.Schedule.Paused ? "Paused"
        : State?.Degraded == true ? "Degraded"
        : State?.LastErrorCode is not null ? "Failed"
        : Pin.Any(DateTimeOffset.UtcNow) ? "Pinned"
        : State?.LastCheckUtc is null ? "Never run"
        : HasNewVersion ? "New version"
        : "Succeeded";

    public string StatusDetail =>
        Entry is null ? Issues.FirstOrDefault()?.Message ?? "The file is not valid JSON"
        : ErrorCount > 0 ? string.Join("; ", Issues.Where(i => i.Severity == "Error").Select(i => $"{i.FieldPath}: {i.Message}"))
        : State?.Degraded == true ? "The version check failed three times in a row; it is still tried each run."
            + (State.LastErrorCode is not null ? " Last error: " + RunWords.Failure(State.LastErrorStage, State.LastError, State.LastErrorCode) : "")
        : State?.LastErrorCode is not null ? RunWords.Failure(State.LastErrorStage, State.LastError, State.LastErrorCode)
        : !Entry.Enabled ? "Turned off: scheduled runs skip it. Turn on Enabled to run it."
        : Entry.Schedule.Paused ? "Paused: only checked for new versions; nothing is downloaded, packaged or published."
        : Pin.Any(DateTimeOffset.UtcNow) ? $"Pinned: {Pin.Describe(DateTimeOffset.UtcNow)}. Remove the pin in the editor's Schedule card."
        : State?.LastCheckUtc is null ? "Not checked yet: the next scheduled run picks it up."
        : HasNewVersion ? $"The last check found {State!.LastSeenVersion}, not taken yet: it is too young for the release age, or its run did not reach the end. Run now takes it."
        : "The last check worked.";
}

public sealed partial class AppsViewModel : ObservableObject
{
    private readonly CorePipelineService _core;
    private readonly ObservableCollection<AppRow> _rows = new();
    private string? _pendingSelection;
    private bool _reverting;
    private int _generation;

    public AppsViewModel(CorePipelineService core)
    {
        _core = core;
        Rows = CollectionViewSource.GetDefaultView(_rows);
        Rows.Filter = o => o is AppRow r && Filter.Matches(r, SearchText);
        Filter.Changed += () =>
         {
             OnPropertyChanged(nameof(IsFiltered));
             Rows.Refresh();
             UpdateCount();
         };
        _core.RunFinished += _ => Post(Load);
        _core.CatalogChanged += name => Post(() => { _pendingSelection ??= name; Load(); });
        _core.RunningChanged += _ => Post(() => Editor?.NotifyRunStateChanged());
        _core.QueueChanged += () => Post(() => { Editor?.NotifyRunStateChanged(); RunSelectedCommand.NotifyCanExecuteChanged(); });
    }

    public ICollectionView Rows { get; }

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private bool _isLoading;

    /// <summary>"8 apps, 3 of them shown", plain (the header's subtitle has the same with bold numbers).</summary>
    [ObservableProperty] private string _countText = "";

    /// <summary>The header's line: counts with **bold** numbers and the last check.</summary>
    [ObservableProperty] private string _subtitle = "";

    /// <summary>Apps that are Failed, Degraded or Invalid (the nav rail's bubble).</summary>
    public int NeedingAttention { get; private set; }

    /// <summary>Apps whose last check found a newer version not taken yet (the nav rail's other bubble, Home's "new versions not taken").</summary>
    public int NewVersions { get; private set; }

    /// <summary>Only the apps with a newer version found and not taken yet.</summary>
    [RelayCommand]
    private void ShowNewVersions() => Filter.NewVersions();

    // ---------------- the table's selection: one row drives the editor, several the Run selected button ----------------

    /// <summary>Every selected row (Ctrl+click, Shift+click, Ctrl+A); the view keeps it in step with the table.</summary>
    public ObservableCollection<AppRow> SelectedRows { get; } = new();

    /// <summary>More than one row is selected: the selection bar shows, with Run selected.</summary>
    public bool HasMultiSelection => SelectedRows.Count > 1;

    /// <summary>"3 apps selected".</summary>
    public string SelectionText => $"{SelectedRows.Count} apps selected";

    /// <summary>The view calls this on every selection change of the table.</summary>
    internal void SetSelectedRows(IEnumerable<AppRow> rows)
    {
        SelectedRows.Clear();
        foreach (var r in rows) SelectedRows.Add(r);
        OnPropertyChanged(nameof(HasMultiSelection));
        OnPropertyChanged(nameof(SelectionText));
        RunSelectedCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Drops the selection (the table follows SelectedRow).</summary>
    [RelayCommand]
    private void ClearSelection()
    {
        SelectedRow = null;
        SetSelectedRows(Array.Empty<AppRow>());
    }

    private bool CanRunSelected => SelectedRows.Any(r => r.Entry is not null && !_core.IsActive(r.Name));

    /// <summary>
    /// Runs every selected app now as one run, whether or not it is enabled and whatever its schedule says (the
    /// same as Run now on each). A run that would publish, or that includes disabled apps, is confirmed first;
    /// a run that is going is not interrupted: this one waits its turn.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRunSelected))]
    private async Task RunSelectedAsync()
    {
        var rows = SelectedRows.Where(r => r.Entry is not null).ToList();
        var invalid = SelectedRows.Count - rows.Count;
        var active = rows.Where(r => _core.IsActive(r.Name)).Select(r => r.Name).ToList();
        rows.RemoveAll(r => active.Contains(r.Name));
        if (rows.Count == 0) return;
        if (Editor is { IsDirty: true } && rows.Any(r => string.Equals(r.Name, Editor.Name, StringComparison.OrdinalIgnoreCase)))
        {
            if (!await FluentDialog.ConfirmAsync("Run selected apps", $"{Editor.Name} has unsaved changes. Save them and run?", "Save and run", "Cancel")) return;
            await Editor.SaveCommand.ExecuteAsync(null);
            if (Editor.IsDirty) return;
        }
        var entries = rows.Select(r => r.Entry!).ToList();
        var names = rows.Select(r => r.Name).ToArray();
        var disabled = entries.Count(e => !e.Enabled);
        var publishing = _core.Config.Features.Publish ? entries.Count(e => e.Publish.Enabled && e.Packaging.Enabled) : 0;
        if (disabled > 0 || publishing > 0 || invalid > 0 || active.Count > 0)
        {
            var message = $"{names.Length} app{(names.Length == 1 ? "" : "s")} will run now, ignoring schedules: check, download and verify, prepare, package."
                + (disabled > 0 ? $" {disabled} of them {(disabled == 1 ? "is" : "are")} disabled and run{(disabled == 1 ? "s" : "")} anyway." : "")
                + (publishing > 0
                    ? $" {publishing} of them {(publishing == 1 ? "has" : "have")} Publish on and will publish to Intune and assign"
                      + (_core.Config.Features.DryRun ? " (dry run is on in alwaysblue.json: it signs in and checks, but uploads nothing)." : ".")
                    : "")
                + (invalid > 0 ? $" {invalid} selected polic{(invalid == 1 ? "y is" : "ies are")} invalid and left out." : "")
                + (active.Count > 0 ? $" Already running or waiting, so left out: {string.Join(", ", active)}." : "")
                + (_core.IsRunning ? " A run is going: this one waits its turn." : "");
            if (!await FluentDialog.ConfirmAsync("Run selected apps", message, publishing > 0 ? "Run and publish" : "Run", "Cancel")) return;
        }
        var options = new RunOptions { Names = names };
        if (publishing > 0 && global::AlwaysBlue.App.TryGetService<IAuthSession>() is { } auth)
        {
            var tenants = RunSignIn.TenantsToSignIn(_core.Config, entries, options);
            var (ok, reason) = await RunSignIn.EnsureSignedInAsync(auth, tenants);
            if (!ok) { Say(reason ?? "The run was cancelled: sign-in was cancelled."); AppLogger.Info($"Apps: Run selected not started - {reason}"); return; }
        }
        var what = names.Length == 1 ? names[0] : $"{names.Length} apps";
        Say((_core.IsRunning ? "Waiting its turn behind the run that is going (see Runs). Then: " : "") + $"Running {what}: follow them in Runs.");
        AppLogger.Info($"Apps: Run selected - {string.Join(", ", names)}");
        try
        {
            var run = await _core.RunAsync(options);
            Say(run is null ? "That run is going or waiting its turn already (see Runs)."
                : run.FatalError ?? $"{what} ran: {run.Succeeded} succeeded, {run.NothingNew} nothing new, {run.Skipped} skipped, {run.Failed} failed (see Runs).");
        }
        catch (Exception ex) { Say($"Run failed: {ex.Message}"); }

        void Say(string text) { if (Editor is not null) Editor.Status = text; }
    }

    /// <summary>The column conditions (the Filter dialog; remembered) and the search over every column.</summary>
    public AppsFilter Filter { get; } = new("Apps.Conditions");


    /// <summary>A column condition is in force (the Filter button shows how many).</summary>
    public bool IsFiltered => Filter.ByColumn.IsActive;

    /// <summary>
    /// The column filter dialog (Unwrapped's): conditions on any column, with "is one of" ticking from the values every
    /// app holds. <paramref name="column"/> (a header's "Filter by ...") starts a condition on that column.
    /// </summary>
    [RelayCommand]
    private async Task FilterByColumnAsync(string? column)
    {
        var columns = Filter.ByColumn.Columns.Select(c => new Views.ColumnFilterDialog.Column(c.Key, c.Header)).ToList();
        var rows = _rows.ToList();
        var result = await Views.ColumnFilterDialog.ShowAsync("Filter apps by column", columns, Filter.ByColumn.Conditions,
            key => Filter.ByColumn.Distinct(rows, key), column);
        if (result is not null) Filter.ByColumn.Set(result);
    }

    [RelayCommand]
    private void ClearColumnFilters() => Filter.ByColumn.Clear();


    /// <summary>Only the apps that need a technician (Failed, Degraded, Invalid).</summary>
    [RelayCommand]
    private void ShowNeedsAttention() => Filter.NeedsAttention();

    /// <summary>The list is empty because nothing is set up yet (not because the search hides everything).</summary>
    [ObservableProperty] private bool _showNoAppsYet;

    /// <summary>The search hides every app.</summary>
    [ObservableProperty] private bool _showNoMatches;

    /// <summary>A message for the editor of the app selected next (e.g. after Add to Apps).</summary>
    private (string Name, string Message)? _pendingMessage;
    [ObservableProperty] private PolicyEditorViewModel? _editor;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private AppRow? _selectedRow;

    public bool HasSelection => SelectedRow is not null;
    public string CatalogPath => _core.Config.Paths.ResolvedCatalogPath;

    /// <summary>Policy names currently in the catalog (Enable uses it to refuse duplicates).</summary>
    public IReadOnlyList<string> Names => _rows.Select(r => r.Name).ToList();

    partial void OnSearchTextChanged(string value) { Rows.Refresh(); UpdateCount(); }

    private void UpdateCount()
    {
        var shown = Rows.Cast<object>().Count();
        var failing = _rows.Count(r => r.Status is "Failed" or "Degraded" or "Invalid");
        NeedingAttention = failing;
        var fresh = _rows.Count(r => r.HasNewVersion);
        NewVersions = fresh;
        var enabled = _rows.Count(r => r.Enabled);

        var last = _rows.Select(r => r.State?.LastCheckUtc).Where(d => d is not null).Max();
        var lastText = last is { } l ? $" · last check {l.ToLocalTime():MMM d HH:mm}" : "";
        Subtitle = _rows.Count == 0 ? (IsLoading ? "Loading the app policies..." : "")
            : (shown == _rows.Count ? $"**{_rows.Count}** apps, **{enabled}** enabled" : $"**{shown}** of {_rows.Count} apps match")
              + (failing > 0 ? $", **{failing}** need attention" : "")
              + (fresh > 0 ? $", **{fresh}** new version{(fresh == 1 ? "" : "s")} waiting" : "") + lastText;
        CountText = Subtitle.Replace("**", "");
        ShowNoAppsYet = !IsLoading && _rows.Count == 0;
        ShowNoMatches = !IsLoading && _rows.Count > 0 && shown == 0;
    }

    /// <summary>Selects this app policy once the list has (re)loaded; <paramref name="message"/> shows in its editor.</summary>
    public void SelectByName(string name, string? message)
    {
        if (message is not null) _pendingMessage = (name, message);
        SelectByName(name);
    }

    /// <summary>Selects this app policy once the list has (re)loaded.</summary>
    public void SelectByName(string name)
    {
        var row = _rows.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
        if (row is not null && !IsLoading) SelectedRow = row;
        else _pendingSelection = name;
    }

    [RelayCommand]
    public void Load()
    {
        var generation = ++_generation;
        IsLoading = true;
        UpdateCount();
        var keep = _pendingSelection ?? SelectedRow?.Name;
        _ = Task.Run(() =>
        {
            try
            {
                var files = _core.CatalogStore.ReadAll();
                var state = _core.ReadOnlyState;
                var pins = new PinStore(_core.Config.Paths.StatePath).ReadAll();
                var rows = files.Select(f => new AppRow
                {
                    Name = f.Name, Path = f.Path, Entry = f.Entry, Issues = f.Issues,
                    State = f.Entry is null ? null : state.GetApp(f.Name),
                    Pin = pins.TryGetValue(f.Name, out var rules) ? PinRules.Evaluate(rules) : PinVerdict.None,
                    Visual = f.Entry is null || _core.Metadata is not { } metadata ? null
                        : metadata.Visual(global::AlwaysBlue.Metadata.CatalogApps.FromPolicy(_core.Config, f.Entry), withDetails: true),
                }).ToList();
                Post(() =>
                {
                    if (generation != _generation) return;
                    var editorName = Editor?.Name;
                    var dirty = Editor?.IsDirty == true;
                    _reverting = true;
                    _rows.Clear();
                    foreach (var r in rows) _rows.Add(r);
                    var target = keep is null ? null : _rows.FirstOrDefault(r => string.Equals(r.Name, keep, StringComparison.OrdinalIgnoreCase));
                    SelectedRow = target;
                    _reverting = false;
                    // A reload must never throw away unsaved edits of the open policy.
                    if (!(dirty && string.Equals(editorName, target?.Name, StringComparison.OrdinalIgnoreCase))) OpenEditor(target);
                    else if (Editor is not null && target is not null) Editor.Row = target;
                    _pendingSelection = null;
                    IsLoading = false;
                    UpdateCount();
                });
            }
            catch (Exception ex)
            {
                AppLogger.Exception("Apps: load failed", ex);
                Post(() => { if (generation == _generation) { IsLoading = false; UpdateCount(); } });
            }
        });
    }

    partial void OnSelectedRowChanged(AppRow? oldValue, AppRow? newValue)
    {
        if (_reverting) return;
        if (Editor is { IsDirty: true } && !ReferenceEquals(oldValue, newValue))
        {
            var back = oldValue;
            SafeFireAndForget.Run(async () =>
            {
                var discard = await FluentDialog.ConfirmAsync("Unsaved changes",
                    $"{Editor?.Name} has changes that are not saved. Discard them?", "Discard changes", "Keep editing");
                Post(() =>
                {
                    if (discard) OpenEditor(SelectedRow);
                    else { _reverting = true; SelectedRow = back; _reverting = false; }
                });
            }, "apps-discard-prompt");
            return;
        }
        OpenEditor(newValue);
    }

    private void OpenEditor(AppRow? row)
    {
        Editor = row?.Entry is null ? null : new PolicyEditorViewModel(row, _core, this);
        if (Editor is not null && _pendingMessage is { } m && string.Equals(m.Name, row!.Name, StringComparison.OrdinalIgnoreCase))
        {
            Editor.Status = m.Message;
            _pendingMessage = null;
        }
    }

    [RelayCommand]
    private void AddFromCatalog() => NavigationRequests.Open(NavigationSection.Catalog);

    [RelayCommand]
    private void OpenCatalogFolder() => FluentDialog.OpenInExplorer(CatalogPath);

    /// <summary>The editor saved or deleted: reload, keeping (or dropping) the selection.</summary>
    internal void AfterChange(string name, bool deleted)
    {
        if (!deleted) _pendingSelection = name;
        _core.NotifyCatalogChanged(name);
    }

    internal static void Post(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }

    internal static void OpenFile(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex)
        {
            AppLogger.Warn($"Apps: could not open {path} ({ex.Message}); opening the folder instead");
            FluentDialog.OpenInExplorer(Path.GetDirectoryName(path) ?? path);
        }
    }
}
