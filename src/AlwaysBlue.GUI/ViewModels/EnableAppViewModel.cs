// AlwaysBlue: the "Enable" form for one app function's manifest. Check
// versions runs the app function (nothing is downloaded); pointing at one
// candidate fills Select with the properties that set it apart; Create
// writes catalog\<Name>.json through New-AlwaysBlueCatalogEntry.
using System.Collections.ObjectModel;
using System.IO;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AlwaysBlue.Catalog;
using AlwaysBlue.Services;

namespace AlwaysBlue.ViewModels;

public sealed partial class EnableAppViewModel : ObservableObject
{
    private static readonly Regex NameRx = new(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$", RegexOptions.Compiled);
    private readonly CorePipelineService _core;
    private readonly HashSet<string> _existingNames;

    public EnableAppViewModel(CorePipelineService core, ManifestEntry manifest, IEnumerable<string> existingNames)
    {
        _core = core;
        Manifest = manifest;
        _existingNames = new HashSet<string>(existingNames, StringComparer.OrdinalIgnoreCase);
        _name = SuggestName(manifest.Application);
        _displayName = manifest.Name;
        SelectRows.CollectionChanged += (_, _) => RemarkCandidates();
    }

    public ManifestEntry Manifest { get; }
    public ProviderKind Provider => Manifest.Source switch
    {
        CatalogSource.AlwaysBlueSource => ProviderKind.AlwaysBlue,
        CatalogSource.WinGetSource => ProviderKind.WinGet,
        _ => ProviderKind.Evergreen,
    };
    public string ProviderLine => $"Source: {Sources.SourceKinds.For(Provider).DisplayName}   ·   {Manifest.IdLabel}: {Manifest.Application}";

    [ObservableProperty] private string _name;
    [ObservableProperty] private string _displayName;
    [ObservableProperty] private string _company = "";
    [ObservableProperty] private string _templateBundle = "";
    [ObservableProperty] private bool _enableNow;

    public ObservableCollection<FilterRow> SelectRows { get; } = new();
    public ObservableCollection<CandidateRow> Candidates { get; } = new();

    [ObservableProperty][NotifyCanExecuteChangedFor(nameof(CheckVersionsCommand))] private bool _isBusy;
    [ObservableProperty] private string _status = "Press Check versions to see what the vendor offers today, then press Use on the download this app should take.";
    [ObservableProperty] private string? _error;

    private bool CanCheck => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanCheck))]
    private async Task CheckVersionsAsync()
    {
        IsBusy = true;
        Error = null;
        Status = $"Asking {PolicyEditorViewModel.AskingWhom(Provider)} what {Manifest.Application} offers today...";
        try
        {
            var tooling = await _core.ToolingAsync();
            var preview = await Task.Run(() => tooling.PreviewAsync(new SourceSpec { Provider = Provider, App = Manifest.Application }, new VersionSpec(), null, CancellationToken.None));
            Candidates.Clear();
            foreach (var c in preview.Candidates.OrderByDescending(c => c.Version, VersionTextComparer.Instance)) Candidates.Add(new CandidateRow(c));
            RemarkCandidates();
            Status = Candidates.Count == 1
                ? "One download on offer: no filter needed."
                : $"{Candidates.Count} downloads on offer. Press Use on the one this app should take; what sets it apart becomes the filter.";
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            Status = "The version check failed.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void UseCandidate(CandidateRow? row)
    {
        if (row is null) return;
        var select = CatalogTooling.DistinguishingSelect(Candidates.Select(c => c.View).ToList(), row.View);
        SelectRows.Clear();
        foreach (var (k, v) in select) SelectRows.Add(new FilterRow(k, v));
        var (sel, where) = CurrentFilter();
        CandidateRow.Mark(Candidates, sel, row, where);
        var kept = Candidates.Count(c => c.IsMatch);
        Status = select.Count == 0
            ? Candidates.Count == 1 ? "Only one download is on offer, so no filter is needed: each run takes it." : "No filter needed: each run takes the newest version."
            : $"The filter keeps {kept} of {Candidates.Count}; the newest version among them is taken each run.";
    }

    [RelayCommand]
    private void AddSelectRow()
    {
        // A line to fill in; after Check versions, it starts from what the newest download really has, so it
        // matches something (iZArc offers x86 only: an assumed x64 matched nothing).
        var newest = Candidates.FirstOrDefault()?.View;
        var row = newest?.Architecture is { Length: > 0 } arch ? new FilterRow("Architecture", arch) : new FilterRow();
        row.PropertyChanged += (_, _) => RemarkCandidates();
        SelectRows.Add(row);
    }

    [RelayCommand]
    private void RemoveSelectRow(FilterRow? row)
    {
        if (row is not null) SelectRows.Remove(row);
    }

    [RelayCommand]
    private void BrowseTemplate()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose the Wrapp bundle that seeds the first version" };
        if (Directory.Exists(TemplateBundle)) dialog.InitialDirectory = TemplateBundle;
        if (dialog.ShowDialog() == true) TemplateBundle = dialog.FolderName;
    }

    private void RemarkCandidates()
    {
        foreach (var r in SelectRows) { r.PropertyChanged -= RowChanged; r.PropertyChanged += RowChanged; }
        Remark();
    }

    private void RowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Remark();

    private void Remark()
    {
        if (Candidates.Count == 0) return;
        var (select, where) = CurrentFilter();
        CandidateRow.Mark(Candidates, select, where: where);
    }

    /// <summary>The lines as the policy will store them: "is" lines as Select, other operators as Where.</summary>
    private (Dictionary<string, string?> Select, List<SelectCondition>? Where) CurrentFilter() => FilterRow.ToFilter(SelectRows);

    /// <summary>Null when the form is ready; otherwise what to fix.</summary>
    public string? Validate()
    {
        if (!NameRx.IsMatch(Name ?? "")) return "Policy name: letters, digits, '.', '-' and '_' only, starting with a letter or digit. It becomes the file name catalog\\<Name>.json.";
        if (_existingNames.Contains(Name!)) return $"An app policy named '{Name}' already exists. Pick another name (for example {Name}-x86).";
        if (!string.IsNullOrWhiteSpace(TemplateBundle) && !File.Exists(Path.Combine(TemplateBundle, "Script", "Config.json")))
            return "Template bundle: that folder has no Script\\Config.json, so it is not a Wrapp bundle.";
        return null;
    }

    public async Task<string> CreateAsync()
    {
        var tooling = await _core.ToolingAsync();
        var (select, where) = CurrentFilter();
        var request = new NewCatalogEntryRequest(Name.Trim(), DisplayName.Trim(), Company.Trim(), Provider, Manifest.Application,
            select, string.IsNullOrWhiteSpace(TemplateBundle) ? null : TemplateBundle.Trim(), EnableNow, where);
        return await Task.Run(() => tooling.CreateCatalogEntryAsync(request, _core.Config.Paths.ResolvedCatalogPath, CancellationToken.None));
    }

    private string SuggestName(string application)
    {
        var name = Regex.Replace(application, @"[^A-Za-z0-9._-]", "");
        if (name.Length == 0) name = "App";
        var candidate = name;
        for (var i = 2; _existingNames.Contains(candidate); i++) candidate = $"{name}{i}";
        return candidate;
    }
}
