// AlwaysBlue: Settings > Tenants, ConfigMgr sites and Domains, the way Wrapp's
// TenantsViewModel and its Preferences tables do it (list + detail form, Add,
// Remove with a confirm, Test connection, Sign out, Sync add), over
// alwaysblue.json instead of Wrapp's settings.json. The rows are the known
// environment (BundleEnvironment.Collect): alwaysblue.json's entries are
// editable; an entry only a policy's bundle carries is listed read-only,
// marked "from bundle of <App>", with Add to settings. Save validates with
// Config.Validate(), edits the live configuration's lists in place (a running
// pipeline sees them) and writes alwaysblue.json, creating it next to the
// solution in dev or under %ProgramData%\AlwaysBlue otherwise. A tenant can
// also be added the MSAL way: sign in with no tenant pinned, take the tenant
// the account lands in, name it through Graph.
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AlwaysBlue.Config;
using AlwaysBlue.Models;
using AlwaysBlue.Services;

namespace AlwaysBlue.ViewModels;

/// <summary>What every editor row shares: its key, where it was found, and whether alwaysblue.json has it.</summary>
public abstract partial class EnvironmentRow : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayName))]
    private string _key = string.Empty;

    /// <summary>In alwaysblue.json (editable) rather than only in a bundle (read-only until added).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFromBundleOnly))]
    [NotifyPropertyChangedFor(nameof(SourceText))]
    private bool _inConfig = true;

    /// <summary>The policies whose bundles carry this entry (empty for one alwaysblue.json alone knows).</summary>
    public List<string> BundleApps { get; } = new();

    public bool IsFromBundleOnly => !InConfig;

    /// <summary>"alwaysblue.json", "alwaysblue.json and the bundle of Chrome", "from bundle of Chrome".</summary>
    public string SourceText
    {
        get
        {
            var apps = string.Join(", ", BundleApps);
            if (InConfig) return BundleApps.Count == 0 ? "alwaysblue.json" : $"alwaysblue.json and the bundle of {apps}";
            return $"from bundle of {apps}";
        }
    }

    public virtual string DisplayName => string.IsNullOrWhiteSpace(Key) ? "(new)" : Key;

    internal void NotifySourceChanged() => OnPropertyChanged(nameof(SourceText));

    /// <summary>Property names a change of which is not an edit (status, derived words).</summary>
    internal static readonly HashSet<string> NotEdits = new(StringComparer.Ordinal)
    {
        nameof(DisplayName), nameof(SourceText), nameof(IsFromBundleOnly), nameof(InConfig),
        nameof(TenantRow.StatusText), nameof(TenantRow.IsSignedIn), nameof(TenantRow.IsBusy), nameof(TenantRow.NeedsSignIn),
        nameof(TenantRow.FlowText), nameof(TenantRow.ShowClientSecret), nameof(TenantRow.ShowCertThumbprint), nameof(TenantRow.ShowTestConnection),
    };

    protected static List<string> Lines(string text)
        => text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).Where(l => l.Length > 0).ToList();

    protected static string Joined(IEnumerable<string> lines) => string.Join(Environment.NewLine, lines);

    protected static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>One tenant: the fields of TenantConfig (Wrapp's IntuneTenant entry) and its sign-in status.</summary>
public sealed partial class TenantRow : EnvironmentRow
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayName))]
    private string _name = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsSignIn))]
    [NotifyPropertyChangedFor(nameof(FlowText))]
    [NotifyPropertyChangedFor(nameof(ShowClientSecret))]
    [NotifyPropertyChangedFor(nameof(ShowCertThumbprint))]
    [NotifyPropertyChangedFor(nameof(ShowTestConnection))]
    private string _authFlow = "Interactive";

    [ObservableProperty] private string _clientId = string.Empty;
    [ObservableProperty] private string _certThumbprint = string.Empty;
    /// <summary>A secret:&lt;name&gt; reference, never a value.</summary>
    [ObservableProperty] private string _clientSecret = string.Empty;
    [ObservableProperty] private string _domain = string.Empty;
    [ObservableProperty] private string _architecture = string.Empty;
    [ObservableProperty] private string _minimumSupportedWindowsRelease = string.Empty;
    [ObservableProperty] private string _intuneWinPath = string.Empty;
    /// <summary>One scope tag per line.</summary>
    [ObservableProperty] private string _scopeTagsText = string.Empty;

    // Sign-in status (not edits).
    [ObservableProperty] private string _statusText = "Not signed in";
    [ObservableProperty] private bool _isSignedIn;
    [ObservableProperty] private bool _isBusy;

    public override string DisplayName => !string.IsNullOrWhiteSpace(Name) ? Name : base.DisplayName;
    public bool NeedsSignIn => AuthFlows.NeedsSignIn(AuthFlows.Parse(AuthFlow));
    public string FlowText => AuthFlows.Friendly(AuthFlows.Parse(AuthFlow));
    public bool ShowClientSecret => AuthFlows.Parse(AuthFlow) == Models.AuthFlow.ClientSecret;
    public bool ShowCertThumbprint => AuthFlows.Parse(AuthFlow) == Models.AuthFlow.ClientCert;
    public bool ShowTestConnection => NeedsSignIn;

    public static TenantRow From(TenantConfig t) => new()
    {
        Key = t.Key, Name = t.Name, AuthFlow = string.IsNullOrWhiteSpace(t.AuthFlow) ? "Interactive" : t.AuthFlow,
        ClientId = t.ClientId ?? "", CertThumbprint = t.CertThumbprint ?? "", ClientSecret = t.ClientSecret ?? "",
        Domain = t.Domain ?? "", Architecture = t.Architecture ?? "", MinimumSupportedWindowsRelease = t.MinimumSupportedWindowsRelease ?? "",
        IntuneWinPath = t.IntuneWinPath ?? "", ScopeTagsText = Joined(t.ScopeTags),
    };

    public TenantConfig ToConfig() => new()
    {
        Key = Key.Trim(), Name = Name.Trim(), AuthFlow = AuthFlow.Trim(),
        ClientId = NullIfEmpty(ClientId), CertThumbprint = NullIfEmpty(CertThumbprint), ClientSecret = NullIfEmpty(ClientSecret),
        Domain = NullIfEmpty(Domain), Architecture = NullIfEmpty(Architecture), MinimumSupportedWindowsRelease = NullIfEmpty(MinimumSupportedWindowsRelease),
        IntuneWinPath = NullIfEmpty(IntuneWinPath), ScopeTags = Lines(ScopeTagsText),
    };

    internal void Apply(TenantAuthStatus status)
    {
        StatusText = status.Text;
        IsSignedIn = status.IsSignedIn;
    }
}

/// <summary>One ConfigMgr site: the fields of SiteConfig (Wrapp's SCCMSite entry).</summary>
public sealed partial class SiteRow : EnvironmentRow
{
    [ObservableProperty] private string _smsProvider = string.Empty;
    [ObservableProperty] private string _appFolder = string.Empty;
    /// <summary>One distribution point group per line.</summary>
    [ObservableProperty] private string _deploymentGroupsText = string.Empty;
    /// <summary>One collection per line.</summary>
    [ObservableProperty] private string _evaluationCollectionsText = string.Empty;

    public static SiteRow From(SiteConfig s) => new()
    {
        Key = s.Key, SmsProvider = s.SmsProvider ?? "", AppFolder = s.AppFolder,
        DeploymentGroupsText = Joined(s.DeploymentGroups), EvaluationCollectionsText = Joined(s.EvaluationCollections),
    };

    public SiteConfig ToConfig() => new()
    {
        Key = Key.Trim(), SmsProvider = NullIfEmpty(SmsProvider), AppFolder = AppFolder.Trim(),
        DeploymentGroups = Lines(DeploymentGroupsText), EvaluationCollections = Lines(EvaluationCollectionsText),
    };
}

/// <summary>One domain: the fields of DomainConfig (Wrapp's Domain entry).</summary>
public sealed partial class DomainRow : EnvironmentRow
{
    [ObservableProperty] private string _isDistPath = string.Empty;
    [ObservableProperty] private string _appFolder = string.Empty;
    [ObservableProperty] private string _tagFolder = string.Empty;

    public static DomainRow From(DomainConfig d) => new() { Key = d.Key, IsDistPath = d.IsDistPath, AppFolder = d.AppFolder, TagFolder = d.TagFolder };

    public DomainConfig ToConfig() => new() { Key = Key.Trim(), IsDistPath = IsDistPath.Trim(), AppFolder = AppFolder.Trim(), TagFolder = TagFolder.Trim() };
}

public sealed partial class EnvironmentEditorViewModel : StatusViewModelBase
{
    private readonly AlwaysBlueConfig _config;
    private readonly IAuthSession? _auth;
    private readonly KnownEnvironmentService? _known;
    private readonly string? _savePathOverride;
    private bool _loading;
    private bool _reloadPending;

    /// <param name="config">The live configuration (CorePipelineService.Config): its lists are edited in place on Save.</param>
    /// <param name="auth">The technician's sign-in, for the status, Test connection and Add from sign-in; null shows no status.</param>
    /// <param name="known">The known environment (bundle-sourced rows); null lists alwaysblue.json alone.</param>
    /// <param name="savePathOverride">Where Save writes (the tests); null picks the configuration's own path, else the default.</param>
    public EnvironmentEditorViewModel(AlwaysBlueConfig config, IAuthSession? auth = null, KnownEnvironmentService? known = null, string? savePathOverride = null)
    {
        _config = config;
        _auth = auth;
        _known = known;
        _savePathOverride = savePathOverride;
        // Subscribed before the first listing, so a refresh that lands meanwhile is never missed; a refresh
        // that arrives while editing waits for the edits to be saved or discarded.
        // The events come from worker threads; the lists belong to the thread that made this view model (the UI
        // thread in the app). A thread with no dispatcher (a test) runs them at once, before the refresh it awaits ends.
        _owner = System.Windows.Threading.Dispatcher.FromThread(Thread.CurrentThread);
        if (auth is not null) auth.StatusChanged += () => OnOwnerThread(RefreshStatuses);
        if (known is not null) known.Changed += () => OnOwnerThread(() => { if (IsDirty) _reloadPending = true; else Reload(); });
        Reload();
    }

    private readonly System.Windows.Threading.Dispatcher? _owner;

    private void OnOwnerThread(Action action)
    {
        if (_owner is null || _owner.CheckAccess()) action();
        else _owner.BeginInvoke(action);
    }

    public static Choice[] AuthFlowChoices => Choices.AuthFlow;

    public ObservableCollection<TenantRow> Tenants { get; } = new();
    public ObservableCollection<SiteRow> Sites { get; } = new();
    public ObservableCollection<DomainRow> Domains { get; } = new();

    [ObservableProperty][NotifyPropertyChangedFor(nameof(HasSelectedTenant))] private TenantRow? _selectedTenant;
    [ObservableProperty][NotifyPropertyChangedFor(nameof(HasSelectedSite))] private SiteRow? _selectedSite;
    [ObservableProperty][NotifyPropertyChangedFor(nameof(HasSelectedDomain))] private DomainRow? _selectedDomain;

    public bool HasSelectedTenant => SelectedTenant is not null;
    public bool HasSelectedSite => SelectedSite is not null;
    public bool HasSelectedDomain => SelectedDomain is not null;
    public bool HasTenants => Tenants.Count > 0;
    public bool HasSites => Sites.Count > 0;
    public bool HasDomains => Domains.Count > 0;

    /// <summary>Unsaved edits (an added, removed or changed row). Save clears it; the known environment waits for it.</summary>
    [ObservableProperty][NotifyPropertyChangedFor(nameof(SaveHint))] private bool _isDirty;

    /// <summary>A refresh of the known environment that arrived while editing is applied once the edits are saved or discarded.</summary>
    partial void OnIsDirtyChanged(bool value)
    {
        if (!value && _reloadPending && !_loading) Reload();
    }

    /// <summary>The GUI can sign in (the MSAL session is there): Test connection and Add from sign-in have somewhere to go.</summary>
    public bool CanSignIn => _auth?.IsAvailable == true;

    /// <summary>Where Save writes: the file in use, or where a new one is created.</summary>
    public string SavePathText => SavePath();

    public string SaveHint => File.Exists(SavePath())
        ? (IsDirty ? $"Unsaved changes. Save writes {SavePath()}." : $"Saved in {SavePath()}. The CLI and the Windows service read the same file.")
        : $"No alwaysblue.json yet: Save creates {SavePath()}.";

    // -----------------------------------------------------------------------
    // Where the file goes
    // -----------------------------------------------------------------------

    /// <summary>The file in use, else &lt;repo&gt;\alwaysblue.json in dev, else %ProgramData%\AlwaysBlue\alwaysblue.json.</summary>
    public static string SavePath(string? configPath, string? repoRoot)
    {
        if (!string.IsNullOrWhiteSpace(configPath)) return configPath;
        if (!string.IsNullOrWhiteSpace(repoRoot)) return Path.Combine(repoRoot, "alwaysblue.json");
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AlwaysBlue", "alwaysblue.json");
    }

    private string SavePath() => _savePathOverride ?? SavePath(_config.ConfigPath, _config.Paths.RepoRoot);

    // -----------------------------------------------------------------------
    // Rows from the configuration and the known environment
    // -----------------------------------------------------------------------

    /// <summary>Lists alwaysblue.json's entries, then the bundle-only ones the known environment found; drops unsaved edits.</summary>
    public void Reload()
    {
        _loading = true;
        try
        {
            var selectedTenant = SelectedTenant?.Key; var selectedSite = SelectedSite?.Key; var selectedDomain = SelectedDomain?.Key;
            var known = _known?.Current;

            Replace(Tenants, Build(_config.Tenants, t => t.Key, TenantRow.From,
                known?.Tenants.Select(k => (k.Tenant.Key, k.Sources, (Func<TenantRow>)(() => TenantRow.From(k.Tenant))))));
            Replace(Sites, Build(_config.Sites, s => s.Key, SiteRow.From,
                known?.Sites.Select(k => (k.Site.Key, k.Sources, (Func<SiteRow>)(() => SiteRow.From(k.Site))))));
            Replace(Domains, Build(_config.Domains, d => d.Key, DomainRow.From,
                known?.Domains.Select(k => (k.Domain.Key, k.Sources, (Func<DomainRow>)(() => DomainRow.From(k.Domain))))));

            SelectedTenant = Tenants.FirstOrDefault(r => string.Equals(r.Key, selectedTenant, StringComparison.OrdinalIgnoreCase)) ?? Tenants.FirstOrDefault();
            SelectedSite = Sites.FirstOrDefault(r => string.Equals(r.Key, selectedSite, StringComparison.OrdinalIgnoreCase)) ?? Sites.FirstOrDefault();
            SelectedDomain = Domains.FirstOrDefault(r => string.Equals(r.Key, selectedDomain, StringComparison.OrdinalIgnoreCase)) ?? Domains.FirstOrDefault();
            RefreshStatuses();
            IsDirty = false;
            _reloadPending = false;
        }
        finally { _loading = false; }
        NotifyCounts();
    }

    /// <summary>Config rows first (InConfig), then known rows whose key the config lacks (bundle-only), one row per key.</summary>
    private static List<TRow> Build<TConfig, TRow>(IEnumerable<TConfig> configured, Func<TConfig, string> keyOf, Func<TConfig, TRow> from,
        IEnumerable<(string Key, List<EnvironmentSource> Sources, Func<TRow> From)>? known) where TRow : EnvironmentRow
    {
        var rows = new List<TRow>();
        foreach (var c in configured)
        {
            if (string.IsNullOrWhiteSpace(keyOf(c)) || rows.Any(r => string.Equals(r.Key, keyOf(c), StringComparison.OrdinalIgnoreCase))) continue;
            var row = from(c);
            row.InConfig = true;
            rows.Add(row);
        }
        if (known is null) return rows;
        foreach (var (key, sources, make) in known)
        {
            var apps = sources.Where(s => !s.IsConfig).Select(s => s.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var existing = rows.FirstOrDefault(r => string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase));
            if (existing is not null) { existing.BundleApps.AddRange(apps.Where(a => !existing.BundleApps.Contains(a, StringComparer.OrdinalIgnoreCase))); existing.NotifySourceChanged(); continue; }
            if (apps.Count == 0) continue;
            var row = make();
            row.InConfig = false;
            row.BundleApps.AddRange(apps);
            rows.Add(row);
        }
        return rows;
    }

    private void Replace<TRow>(ObservableCollection<TRow> target, IEnumerable<TRow> rows) where TRow : EnvironmentRow
    {
        foreach (var old in target) old.PropertyChanged -= OnRowChanged;
        target.Clear();
        foreach (var row in rows) { row.PropertyChanged += OnRowChanged; target.Add(row); }
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_loading || e.PropertyName is null || EnvironmentRow.NotEdits.Contains(e.PropertyName)) return;
        IsDirty = true;
    }

    private void NotifyCounts()
    {
        OnPropertyChanged(nameof(HasTenants));
        OnPropertyChanged(nameof(HasSites));
        OnPropertyChanged(nameof(HasDomains));
    }

    private void RefreshStatuses()
    {
        if (_auth is null) return;
        foreach (var row in Tenants)
        {
            if (string.IsNullOrWhiteSpace(row.Key)) { row.StatusText = "Not signed in"; row.IsSignedIn = false; continue; }
            row.Apply(_auth.Status(row.ToConfig()));
        }
    }

    /// <summary>True when alwaysblue.json (as edited here) has a tenant with this id.</summary>
    public bool IsInConfig(string tenantId) => Tenants.Any(r => r.InConfig && string.Equals(r.Key.Trim(), tenantId, StringComparison.OrdinalIgnoreCase));

    // -----------------------------------------------------------------------
    // Tenants
    // -----------------------------------------------------------------------

    [RelayCommand]
    private void AddTenant()
    {
        var row = new TenantRow { Name = "New tenant", InConfig = true };
        row.PropertyChanged += OnRowChanged;
        Tenants.Add(row);
        SelectedTenant = row;
        IsDirty = true;
        NotifyCounts();
    }

    [RelayCommand]
    private async Task RemoveTenantAsync()
    {
        if (SelectedTenant is not { } row) return;
        if (row.IsFromBundleOnly) { StatusText = $"{row.DisplayName} comes from the bundle of {string.Join(", ", row.BundleApps)}; it is not in alwaysblue.json, so there is nothing to remove here."; StatusIsError = false; return; }
        if (!await FluentDialog.ConfirmAsync("Remove tenant", $"Remove {row.DisplayName} from alwaysblue.json? Apps that publish to it will not be able to until it is back. The change is written when you Save.", "Remove", "Cancel") && FluentDialog.HasHost) return;
        Remove(Tenants, row, r => SelectedTenant = r);
        AppLogger.Info($"Settings: removed tenant {row.DisplayName} ({row.Key})");
    }

    /// <summary>Wrapp's "Sync add": a bundle-only row becomes one of alwaysblue.json's; Save writes it.</summary>
    [RelayCommand]
    private void AddToSettings(EnvironmentRow? row)
    {
        if (row is null || row.InConfig) return;
        row.InConfig = true;
        IsDirty = true;
        StatusText = $"{row.DisplayName} added from the bundle of {string.Join(", ", row.BundleApps)}. Save to keep it in alwaysblue.json.";
        StatusIsError = false;
    }

    /// <summary>Signs in pinned to the selected tenant, as Wrapp's Test connection does: proves access to THIS tenant.</summary>
    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        if (SelectedTenant is not { } row) return;
        if (_auth is null || !_auth.IsAvailable) { StatusText = "Sign-in is not available in this session."; StatusIsError = true; return; }
        if (string.IsNullOrWhiteSpace(row.Key)) { StatusText = "Tenant id (Key) is required."; StatusIsError = true; return; }
        if (!row.NeedsSignIn) { StatusText = $"{row.FlowText}: this tenant signs in on its own during a run; there is nothing to test from here."; StatusIsError = false; return; }
        row.IsBusy = true;
        try
        {
            await RunBusyAsync(async () =>
            {
                var token = await _auth.SignInAsync(row.ToConfig(), interactive: false);
                StatusText = $"Signed in as {token.UserPrincipalName} until {token.ExpiresOnUtc.ToLocalTime():HH:mm}.";
                row.Apply(_auth.Status(row.ToConfig()));
            }, "Tenant test connection");
        }
        finally { row.IsBusy = false; }
    }

    [RelayCommand]
    private async Task SignOutTenantAsync()
    {
        if (SelectedTenant is not { } row || _auth is null) return;
        try
        {
            await _auth.SignOutAsync(row.ToConfig());
            StatusText = $"Signed out of {row.DisplayName}.";
            StatusIsError = false;
            row.Apply(_auth.Status(row.ToConfig()));
        }
        catch (Exception ex) { StatusText = $"Sign-out failed: {ex.Message}"; StatusIsError = true; }
    }

    /// <summary>The MSAL way: sign in with no tenant pinned, take the tenant the account landed in, name it through Graph, add it, save.</summary>
    [RelayCommand]
    private async Task AddTenantFromSignInAsync()
    {
        if (_auth is null || !_auth.IsAvailable) { StatusText = "Sign-in is not available in this session."; StatusIsError = true; return; }
        await RunBusyAsync(async () =>
        {
            // The first configured sign-in tenant lends its client id and flow (Wrapp's way); the account picked decides the tenant.
            var settingsFrom = Tenants.FirstOrDefault(r => r.InConfig && r.NeedsSignIn && !string.IsNullOrWhiteSpace(r.Key))?.ToConfig();
            var found = await _auth.SignInDiscoverAsync(settingsFrom, interactive: true);
            StatusText = await AddDiscoveredTenantAsync(found);
        }, "Add tenant from sign-in");
    }

    /// <summary>
    /// Adds the tenant a sign-in found (Key = tenant id, Name = organisation name, your own account signs
    /// in) when alwaysblue.json lacks it - a bundle-only row is promoted, else a row is added - and saves.
    /// Returns the words for the status line.
    /// </summary>
    public async Task<string> AddDiscoveredTenantAsync(DiscoveredTenant found)
    {
        var row = Tenants.FirstOrDefault(r => string.Equals(r.Key.Trim(), found.TenantId, StringComparison.OrdinalIgnoreCase));
        if (row is { InConfig: true })
        {
            SelectedTenant = row;
            row.Apply(_auth?.Status(row.ToConfig()) ?? new TenantAuthStatus(row.ToConfig(), AuthFlows.Parse(row.AuthFlow), TenantAuthState.SignedIn, found.UserPrincipalName, found.Token.ExpiresOnUtc));
            return $"{row.DisplayName} is already in the settings. Signed in as {found.UserPrincipalName}.";
        }
        if (row is null)
        {
            row = TenantRow.From(found.ToTenantConfig());
            row.PropertyChanged += OnRowChanged;
            Tenants.Add(row);
        }
        else
        {
            row.InConfig = true;
            if (string.IsNullOrWhiteSpace(row.Name) || row.Name == row.Key) row.Name = found.DisplayName;
        }
        SelectedTenant = row;
        IsDirty = true;
        NotifyCounts();
        var saved = await SaveCoreAsync();
        if (!saved) return StatusText;
        row.Apply(_auth?.Status(row.ToConfig()) ?? new TenantAuthStatus(row.ToConfig(), Models.AuthFlow.Interactive, TenantAuthState.SignedIn, found.UserPrincipalName, found.Token.ExpiresOnUtc));
        return $"{found.DisplayName} ({found.TenantId}) added to the settings and saved. Signed in as {found.UserPrincipalName}.";
    }

    // -----------------------------------------------------------------------
    // Sites and domains
    // -----------------------------------------------------------------------

    [RelayCommand]
    private void AddSite()
    {
        var row = new SiteRow { InConfig = true };
        row.PropertyChanged += OnRowChanged;
        Sites.Add(row);
        SelectedSite = row;
        IsDirty = true;
        NotifyCounts();
    }

    [RelayCommand]
    private async Task RemoveSiteAsync()
    {
        if (SelectedSite is not { } row) return;
        if (row.IsFromBundleOnly) { StatusText = $"Site {row.DisplayName} comes from the bundle of {string.Join(", ", row.BundleApps)}; it is not in alwaysblue.json."; StatusIsError = false; return; }
        if (!await FluentDialog.ConfirmAsync("Remove site", $"Remove site {row.DisplayName} from alwaysblue.json? The change is written when you Save.", "Remove", "Cancel") && FluentDialog.HasHost) return;
        Remove(Sites, row, r => SelectedSite = r);
    }

    [RelayCommand]
    private void AddDomain()
    {
        var row = new DomainRow { InConfig = true };
        row.PropertyChanged += OnRowChanged;
        Domains.Add(row);
        SelectedDomain = row;
        IsDirty = true;
        NotifyCounts();
    }

    [RelayCommand]
    private async Task RemoveDomainAsync()
    {
        if (SelectedDomain is not { } row) return;
        if (row.IsFromBundleOnly) { StatusText = $"Domain {row.DisplayName} comes from the bundle of {string.Join(", ", row.BundleApps)}; it is not in alwaysblue.json."; StatusIsError = false; return; }
        if (!await FluentDialog.ConfirmAsync("Remove domain", $"Remove domain {row.DisplayName} from alwaysblue.json? The change is written when you Save.", "Remove", "Cancel") && FluentDialog.HasHost) return;
        Remove(Domains, row, r => SelectedDomain = r);
    }

    private void Remove<TRow>(ObservableCollection<TRow> rows, TRow row, Action<TRow?> select) where TRow : EnvironmentRow
    {
        // A row a bundle also carries stays listed, read-only, as the bundle's own.
        if (row.BundleApps.Count > 0) { row.InConfig = false; }
        else { row.PropertyChanged -= OnRowChanged; var i = rows.IndexOf(row); rows.Remove(row); select(rows.Count == 0 ? null : rows[Math.Min(Math.Max(i, 0), rows.Count - 1)]); }
        IsDirty = true;
        NotifyCounts();
    }

    // -----------------------------------------------------------------------
    // Save and discard
    // -----------------------------------------------------------------------

    /// <summary>The lists as Save would write them: alwaysblue.json's rows (bundle-only ones are left to the bundles).</summary>
    internal (List<TenantConfig> Tenants, List<SiteConfig> Sites, List<DomainConfig> Domains) BuildLists() => (
        Tenants.Where(r => r.InConfig).Select(r => r.ToConfig()).ToList(),
        Sites.Where(r => r.InConfig).Select(r => r.ToConfig()).ToList(),
        Domains.Where(r => r.InConfig).Select(r => r.ToConfig()).ToList());

    /// <summary>Problems Config.Validate() would report for the edited lists that it does not report for the file as it is now.</summary>
    internal IReadOnlyList<string> Validate()
    {
        var (tenants, sites, domains) = BuildLists();
        var issues = new List<string>();
        foreach (var dup in tenants.GroupBy(t => t.Key, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)) issues.Add($"Tenant {dup.Key} is listed twice");
        foreach (var dup in sites.GroupBy(s => s.Key, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)) issues.Add($"Site {dup.Key} is listed twice");
        foreach (var dup in domains.GroupBy(d => d.Key, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)) issues.Add($"Domain {dup.Key} is listed twice");
        foreach (var d in domains.Where(d => string.IsNullOrWhiteSpace(d.Key))) issues.Add("A domain has no Key (FQDN)");
        AlwaysBlueConfig probe;
        try { probe = JsonSerializer.Deserialize<AlwaysBlueConfig>(JsonSerializer.Serialize(_config, AlwaysBlueConfig.JsonOptions), AlwaysBlueConfig.JsonOptions) ?? new AlwaysBlueConfig(); }
        catch (Exception ex) { AppLogger.Warn($"Settings: could not copy the configuration for validation ({ex.Message})"); probe = new AlwaysBlueConfig(); }
        var baseline = probe.Validate();
        probe.Tenants = tenants; probe.Sites = sites; probe.Domains = domains;
        issues.AddRange(probe.Validate().Except(baseline));
        return issues;
    }

    [RelayCommand]
    private Task SaveAsync() => SaveCoreAsync();

    /// <summary>Validates, edits the live lists in place, writes the file. False (with the status set) when not saved.</summary>
    public async Task<bool> SaveCoreAsync()
    {
        var issues = Validate();
        if (issues.Count > 0)
        {
            StatusText = "Not saved: " + string.Join("; ", issues);
            StatusIsError = true;
            await FluentDialog.ShowWarningAsync("Not saved", "Fix these first:\n\n" + string.Join("\n", issues.Select(i => "- " + i)));
            return false;
        }
        var path = SavePath();
        var created = !File.Exists(path);
        try
        {
            var (tenants, sites, domains) = BuildLists();
            // In place: the pipeline keeps the same list instances.
            _config.Tenants.Clear(); _config.Tenants.AddRange(tenants);
            _config.Sites.Clear(); _config.Sites.AddRange(sites);
            _config.Domains.Clear(); _config.Domains.AddRange(domains);
            _config.Save(path);
        }
        catch (Exception ex)
        {
            StatusText = $"Not saved: {ex.Message}";
            StatusIsError = true;
            AppLogger.Exception("Settings: saving alwaysblue.json", ex);
            return false;
        }
        AppLogger.Info($"Settings: {(created ? "created" : "saved")} {path} ({_config.Tenants.Count} tenant(s), {_config.Sites.Count} site(s), {_config.Domains.Count} domain(s))");
        IsDirty = false;
        StatusText = created ? $"Created {path}. The CLI and the Windows service read the same file." : $"Saved {path}.";
        StatusIsError = false;
        OnPropertyChanged(nameof(SavePathText));
        OnPropertyChanged(nameof(SaveHint));
        if (_known is not null) await _known.RefreshAsync(); else Reload();
        return true;
    }

    [RelayCommand]
    private async Task DiscardAsync()
    {
        if (!IsDirty) return;
        if (!await FluentDialog.ConfirmAsync("Discard changes", "Throw away your unsaved changes to tenants, sites and domains?", "Discard changes", "Keep editing") && FluentDialog.HasHost) return;
        Reload();
        StatusText = "Changes discarded.";
        StatusIsError = false;
    }
}
