// AlwaysBlue: the Bundles section - look inside a Wrapp bundle (a template
// authored in the Wrapp GUI, or one AlwaysBlue prepared) and preview what the
// next version would change in it. Inspection is Test-AlwaysBlueBundle; the
// preview runs Update-AlwaysBlueBundleVersion on a temporary copy of the
// bundle's Config.json and scripts, never on the bundle.
using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AlwaysBlue.Services;

namespace AlwaysBlue.ViewModels;

/// <summary>A bundle the catalog or the state store knows about.</summary>
public sealed record KnownBundle(string Label, string Path, string Kind);

/// <summary>A placeholder still literal in the bundle, what kind it is and where it appears.</summary>
public sealed record PlaceholderRow(string Name, string Kind, string Files)
{
    public string Token => "{{" + Name + "}}";
}

public sealed partial class BundlesViewModel : ObservableObject
{
    private readonly CorePipelineService _core;
    private IReadOnlyList<PlaceholderName>? _names;

    public BundlesViewModel(CorePipelineService core)
    {
        _core = core;
        _core.CatalogChanged += _ => AppsViewModel.Post(RefreshKnown);
        _core.RunFinished += _ => AppsViewModel.Post(RefreshKnown);
        // The list is ready on the first visit (reading it is cheap: policy files and the state store, off the UI thread).
        RefreshKnown();
    }

    public ObservableCollection<KnownBundle> KnownBundles { get; } = new();
    public ObservableCollection<PlaceholderRow> Placeholders { get; } = new();
    public ObservableCollection<string> Binaries { get; } = new();
    public ObservableCollection<JsonChange> ConfigChanges { get; } = new();
    public ObservableCollection<ScriptChange> ScriptChanges { get; } = new();

    [ObservableProperty] private string _bundlePath = "";
    [ObservableProperty] private KnownBundle? _selectedKnown;
    [ObservableProperty][NotifyCanExecuteChangedFor(nameof(InspectCommand), nameof(PreviewFillCommand))] private bool _isBusy;
    [ObservableProperty] private string? _error;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInspection), nameof(VerdictText), nameof(VerdictKind), nameof(AppLine), nameof(MarkerLine), nameof(HasMarker), nameof(HasStaleVersions), nameof(StaleVersionText))]
    private BundleInspection? _inspection;

    public bool HasInspection => Inspection is not null;
    public bool HasMarker => Inspection?.Marker is not null;
    public bool HasStaleVersions => Inspection?.StaleVersions is { Count: > 0 };

    /// <summary>Names that still carry an older version: each release would keep them as they are.</summary>
    public string StaleVersionText => !HasStaleVersions ? "" :
        $"{Inspection!.StaleVersions!.Count} name(s) still carry an older version. Every release replaces only "
        + $"{Inspection.App.GetValueOrDefault("DotVersion")}, so these would keep the old number. Fix them once in this bundle "
        + "(in the Wrapp GUI or Config.json) and make each pair of package and assignment names match:"
        + string.Concat(Inspection.StaleVersions!.Select(s => $"{Environment.NewLine}  •  {s.Field}: \"{s.Value}\""));

    [ObservableProperty] private string _previewVersion = "";
    [ObservableProperty] private string _previewSetupFile = "";
    [ObservableProperty] private string _previewSummary = "";
    [ObservableProperty] private bool _hasPreview;

    partial void OnSelectedKnownChanged(KnownBundle? value)
    {
        if (value is null) return;
        Open(value.Path);
    }

    /// <summary>Shows this bundle (from Apps' "Inspect bundle", or a pick in the list).</summary>
    public void Open(string path)
    {
        BundlePath = path;
        if (KnownBundles.Count == 0) RefreshKnown();
        SafeFireAndForget.Run(InspectAsync, "bundles-inspect");
    }

    [RelayCommand]
    public void RefreshKnown()
    {
        _ = Task.Run(() =>
        {
            var list = new List<KnownBundle>();
            try
            {
                var state = _core.ReadOnlyState;
                foreach (var f in _core.CatalogStore.ReadAll().Where(f => f.Entry is not null))
                {
                    var e = f.Entry!;
                    if (!string.IsNullOrWhiteSpace(e.Packaging.TemplateBundle))
                        list.Add(new KnownBundle($"{e.Name} · template", Environment.ExpandEnvironmentVariables(e.Packaging.TemplateBundle), "Template bundle"));
                    foreach (var v in state.GetApp(f.Name).Versions.Values.Where(v => v.BundlePath is not null).OrderByDescending(v => v.DiscoveredUtc).Take(3))
                        list.Add(new KnownBundle($"{e.Name} · {v.Version}", v.BundlePath!, "Prepared bundle"));
                }
            }
            catch (Exception ex) { AppLogger.Warn($"Bundles: could not list known bundles ({ex.Message})"); }
            AppsViewModel.Post(() =>
            {
                KnownBundles.Clear();
                foreach (var k in list) KnownBundles.Add(k);
            });
        });
    }

    private bool CanWork => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanWork))]
    private async Task InspectAsync()
    {
        var path = BundlePath.Trim().Trim('"');
        if (path.Length == 0) return;
        IsBusy = true;
        Error = null;
        HasPreview = false;
        ConfigChanges.Clear();
        ScriptChanges.Clear();
        try
        {
            var tooling = await _core.ToolingAsync();
            _names ??= await Task.Run(() => tooling.GetPlaceholderNamesAsync(CancellationToken.None));
            var inspection = await Task.Run(() => tooling.InspectBundleAsync(path, CancellationToken.None));
            Inspection = inspection;
            Placeholders.Clear();
            foreach (var name in inspection.AllPlaceholders)
            {
                var kind = _names.FirstOrDefault(n => string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase))?.Kind switch
                {
                    "BuiltIn" => "Wrapp (automatic)",
                    "AlwaysBlue" => "AlwaysBlue (automatic)",
                    _ => "Custom: in Apps, Open file and add it under Packaging, Placeholders",
                };
                var files = string.Join(", ", inspection.Files.Where(f => f.Placeholders.Contains(name, StringComparer.OrdinalIgnoreCase)).Select(f => f.RelativePath));
                Placeholders.Add(new PlaceholderRow(name, kind, files));
            }
            Binaries.Clear();
            foreach (var b in inspection.Binaries) Binaries.Add(b);
            if (string.IsNullOrWhiteSpace(PreviewSetupFile)) PreviewSetupFile = inspection.App.TryGetValue("MSIFile", out var msi) && !string.IsNullOrWhiteSpace(msi) ? msi! : inspection.App.GetValueOrDefault("EXEFile") ?? "";
        }
        catch (Exception ex)
        {
            Inspection = null;
            Error = ex.Message;
        }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanWork))]
    private async Task PreviewFillAsync()
    {
        if (Inspection is not { IsBundle: true }) { Error = "Inspect a Wrapp bundle first."; return; }
        if (string.IsNullOrWhiteSpace(PreviewVersion)) { Error = "Type the version to preview, e.g. 157.0.8103.6."; return; }
        IsBusy = true;
        Error = null;
        try
        {
            var tooling = await _core.ToolingAsync();
            var preview = await Task.Run(() => tooling.PreviewFillAsync(Inspection.Path, PreviewVersion.Trim(),
                string.IsNullOrWhiteSpace(PreviewSetupFile) ? null : PreviewSetupFile.Trim(), null, CancellationToken.None));
            ConfigChanges.Clear();
            foreach (var c in preview.ConfigChanges) ConfigChanges.Add(c);
            ScriptChanges.Clear();
            foreach (var c in preview.ScriptChanges) ScriptChanges.Add(c);
            PreviewSummary = $"{preview.Replaced} version field(s) updated, {preview.Filled} placeholder(s) filled"
                             + (preview.LeftUnknown.Count > 0 ? $"; still literal: {string.Join(", ", preview.LeftUnknown)}" : "")
                             + ". Nothing was written to the bundle.";
            HasPreview = true;
        }
        catch (Exception ex) { Error = ex.Message; }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void Browse()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a Wrapp bundle (the folder that holds Script\\Config.json)" };
        if (Directory.Exists(BundlePath)) dialog.InitialDirectory = BundlePath;
        if (dialog.ShowDialog() == true) Open(dialog.FolderName);
    }

    [RelayCommand]
    private void OpenFolder()
    {
        if (Directory.Exists(BundlePath)) FluentDialog.OpenInExplorer(BundlePath);
    }

    public string VerdictKind => Inspection switch
    {
        null => "",
        { IsBundle: false } => "Error",
        { IsFillable: true } => "Ok",
        { Marker: not null } => "Ok",
        _ => "Info",
    };

    public string VerdictText => Inspection switch
    {
        null => "",
        { IsBundle: false } => "Not a Wrapp bundle: there is no Script\\Config.json in this folder.",
        { IsFillable: true } => "A template: the version stays a literal placeholder, and AlwaysBlue fills it (and the installer name) for every release.",
        { Marker: not null } => "Prepared by AlwaysBlue. The next release upgrades this bundle to a new version folder, the way Wrapp's Upgrade Installer does.",
        _ => "A finished bundle without placeholders. AlwaysBlue can still start from it: the next version replaces the current version wherever it appears and swaps the installer, the way Wrapp's Upgrade Installer does.",
    };

    public string AppLine => Inspection is null ? "" :
        $"{Inspection.App.GetValueOrDefault("Company")} {Inspection.App.GetValueOrDefault("Name")}  ·  {Inspection.App.GetValueOrDefault("DotVersion")} ({Inspection.App.GetValueOrDefault("Version")})  ·  {Inspection.Framework}, installer in {Inspection.BinaryFolder}\\";

    public string MarkerLine => Inspection?.Marker is not { } m ? "" :
        $"Version {m.GetValueOrDefault("Version")}  ·  installer {m.GetValueOrDefault("Installer")}  ·  started from the {m.GetValueOrDefault("SourceKind")}  ·  prepared {m.GetValueOrDefault("PreparedUtc")}  ·  SHA256 {m.GetValueOrDefault("Sha256")}";
}
