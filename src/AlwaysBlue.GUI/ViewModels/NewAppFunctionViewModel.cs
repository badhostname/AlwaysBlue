// AlwaysBlue: the "New app function" form over New-AlwaysBlueApp. The
// pattern list (and what each pattern needs) comes from
// Get-AlwaysBlueAppPattern, so the module stays the single source of truth.
using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using AlwaysBlue.Services;

namespace AlwaysBlue.ViewModels;

public sealed partial class NewAppFunctionViewModel : ObservableObject
{
    private static readonly Regex NameRx = new(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$", RegexOptions.Compiled);
    private readonly CorePipelineService _core;

    public NewAppFunctionViewModel(CorePipelineService core) => _core = core;

    public ObservableCollection<AppPattern> Patterns { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsRepository), nameof(NeedsUri), nameof(Description), nameof(RepositoryHelp), nameof(UriHelp), nameof(Example))]
    private AppPattern? _selectedPattern;

    public bool NeedsRepository => SelectedPattern?.NeedsRepository ?? false;
    public bool NeedsUri => SelectedPattern?.NeedsUri ?? false;
    public string Description => SelectedPattern?.Description ?? "";
    public string RepositoryHelp => SelectedPattern?.RepositoryHelp ?? "";
    public string UriHelp => SelectedPattern?.UriHelp ?? "";
    public string Example => SelectedPattern?.Example ?? "";

    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _application = "";
    [ObservableProperty] private string _source = "";
    [ObservableProperty] private string _repository = "";
    [ObservableProperty] private string _uri = "";
    [ObservableProperty] private string _matchFileTypes = "";
    [ObservableProperty] private string _matchVersion = "";
    [ObservableProperty] private bool _fragile;
    [ObservableProperty] private bool _force;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private bool _isLoading = true;

    partial void OnSelectedPatternChanged(AppPattern? oldValue, AppPattern? newValue)
    {
        // Defaults follow the pattern unless the technician already typed their own.
        if (newValue is null) return;
        if (string.IsNullOrWhiteSpace(MatchFileTypes) || MatchFileTypes == oldValue?.DefaultMatchFileTypes) MatchFileTypes = newValue.DefaultMatchFileTypes ?? "";
        if (string.IsNullOrWhiteSpace(MatchVersion) || MatchVersion == oldValue?.DefaultMatchVersion) MatchVersion = newValue.DefaultMatchVersion ?? "";
    }

    public async Task LoadPatternsAsync()
    {
        try
        {
            var tooling = await _core.ToolingAsync();
            var patterns = await Task.Run(() => tooling.GetAppPatternsAsync(CancellationToken.None));
            Patterns.Clear();
            foreach (var p in patterns) Patterns.Add(p);
            SelectedPattern ??= Patterns.FirstOrDefault();
        }
        catch (Exception ex) { Error = $"Could not read the list of ways to find downloads: {ex.Message}"; }
        finally { IsLoading = false; }
    }

    public string? Validate()
    {
        if (SelectedPattern is null) return "Pick how its downloads are found.";
        if (!NameRx.IsMatch(Name ?? "")) return "App ID: letters, digits, '.', '-' and '_' only, e.g. ContosoAgent. It names the custom app's script and manifest.";
        if (string.IsNullOrWhiteSpace(Application)) return "Display name: the app's name as the vendor writes it, e.g. 'PowerShell'.";
        if (NeedsRepository && string.IsNullOrWhiteSpace(Repository)) return $"GitHub repository: {RepositoryHelp}";
        if (NeedsUri && string.IsNullOrWhiteSpace(Uri)) return $"URL: {UriHelp}";
        foreach (var (label, rx) in new[] { ("File name must match", MatchFileTypes), ("Version is found by", MatchVersion) })
        {
            if (string.IsNullOrWhiteSpace(rx)) continue;
            try { _ = new Regex(rx); }
            catch (ArgumentException ex) { return $"{label} is not a valid regular expression: {ex.Message}"; }
        }
        return null;
    }

    public async Task<NewAppResult> CreateAsync()
    {
        var tooling = await _core.ToolingAsync();
        var request = new NewAppRequest(Name.Trim(), SelectedPattern!.Pattern, Application.Trim(), Blank(Source), Blank(Repository), Blank(Uri),
            Blank(MatchFileTypes), Blank(MatchVersion), Fragile, Force);
        return await Task.Run(() => tooling.NewAppFunctionAsync(request, CancellationToken.None));
    }

    private static string? Blank(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
