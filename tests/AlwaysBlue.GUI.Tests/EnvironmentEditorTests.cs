// Settings > Tenants, ConfigMgr sites and Domains over a fake sign-in and a
// temp Wrapp bundle: the editors render with alwaysblue.json's rows and the
// bundle-sourced ones (marked, read-only, Add to settings), Add to settings
// merges by key and Save writes the file in place, a tenant found by a
// sign-in is added and saved, the run gate counts bundle-sourced tenants,
// and the save path falls back from the file in use to the repo to
// ProgramData. Nothing of the user's is written: every save goes to a temp
// path, and no MSAL type is constructed.
using System.IO;
using System.Windows;
using System.Windows.Controls;
using AlwaysBlue.Catalog;
using AlwaysBlue.Config;
using AlwaysBlue.Models;
using AlwaysBlue.Pipeline;
using AlwaysBlue.Services;
using AlwaysBlue.ViewModels;
using AlwaysBlue.Views;
using Xunit;
using Xunit.Abstractions;

namespace AlwaysBlue.GUI.Tests;

public class EnvironmentEditorTests : IDisposable
{
    private readonly ITestOutputHelper _out;
    private readonly string _temp;

    public EnvironmentEditorTests(ITestOutputHelper output)
    {
        _out = output;
        _temp = Path.Combine(Path.GetTempPath(), "AlwaysBlue.GUI.Tests", "env-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_temp);
    }

    public void Dispose()
    {
        try { Directory.Delete(_temp, recursive: true); } catch (Exception) { }
    }

    private const string TenantA = "11111111-2222-3333-4444-555555555555";
    private const string TenantB = "22222222-2222-3333-4444-555555555555";
    private const string TenantDev = "aaaaaaaa-2222-3333-4444-555555555555";
    private const string TenantProd = "bbbbbbbb-2222-3333-4444-555555555555";
    private const string TenantFound = "cccccccc-2222-3333-4444-555555555555";

    /// <summary>A Wrapp bundle's Script\Config.json with keyed IntuneTenant, SCCMSite and Domain sections.</summary>
    private string WriteBundle(string name, params (string Id, string Name)[] tenants)
    {
        var bundle = Path.Combine(_temp, name);
        Directory.CreateDirectory(Path.Combine(bundle, "Script"));
        var tenantJson = string.Join(",\n", tenants.Select(t => $$"""
                "{{t.Id}}": { "Name": "{{t.Name}}", "AuthFlow": "Interactive", "ClientID": "", "Domain": "corp.contoso.com", "Architecture": "x64", "ScopeTags": ["Packaging"] }
            """));
        File.WriteAllText(Path.Combine(bundle, "Script", "Config.json"), $$"""
            {
              "IntuneTenant": {
            {{tenantJson}}
              },
              "SCCMSite": { "CB1": { "AppFolder": "Applications\\AlwaysBlue", "DeploymentGroups": ["All distribution points"] } },
              "Domain": { "corp.contoso.com": { "IsDistPath": "\\\\dist\\share", "AppFolder": "Apps", "TagFolder": "Tag" } }
            }
            """);
        return bundle;
    }

    /// <summary>alwaysblue.json's two tenants (one sign-in, one app-only) and a Chrome policy whose template bundle names more.</summary>
    private (AlwaysBlueConfig Config, CatalogEntry Chrome, KnownEnvironmentService Known) Build(params (string Id, string Name)[] bundleTenants)
    {
        var cfg = AlwaysBlueConfig.Load();
        cfg.Features.Publish = true;
        cfg.Tenants = new List<TenantConfig>
        {
            new() { Key = TenantA, Name = "Contoso", AuthFlow = "Interactive" },
            new() { Key = TenantB, Name = "Northwind", AuthFlow = "ClientCert", ClientId = "app", CertThumbprint = new string('A', 40) },
        };
        cfg.Sites = new List<SiteConfig>();
        cfg.Domains = new List<DomainConfig>();
        var chrome = new CatalogEntry { Name = "GoogleChrome", Enabled = true };
        chrome.Publish.Enabled = true;
        chrome.Packaging.TemplateBundle = WriteBundle("chrome", bundleTenants);
        var known = new KnownEnvironmentService(cfg, () => BundleEnvironment.Collect(cfg, new[] { chrome }, null));
        return (cfg, chrome, known);
    }

    private string SavePath => Path.Combine(_temp, "out", "alwaysblue.json");

    /// <summary>A session that never signs in for real: statuses only, and a canned answer to the discover sign-in.</summary>
    private sealed class FakeAuth : IAuthSession
    {
        public Func<IReadOnlyList<TenantConfig>> TenantsProvider { get; init; } = () => Array.Empty<TenantConfig>();
        public DiscoveredTenant? Discover { get; set; }
        public readonly List<string> Calls = new();
        public IReadOnlyList<TenantConfig> Tenants => TenantsProvider();
        public bool IsAvailable => true;
        public string CachePath => @"C:\fake\msal_cache.bin";
        public event Action? StatusChanged { add { } remove { } }
        public event Action<DeviceCodePrompt>? DeviceCodeRequested { add { } remove { } }
        public TenantAuthStatus Status(TenantConfig tenant)
        {
            var flow = AuthFlows.Parse(tenant.AuthFlow);
            if (!AuthFlows.NeedsSignIn(flow)) return new(tenant, flow, TenantAuthState.NotNeeded, null, null);
            return new(tenant, flow, TenantAuthState.SignedOut, null, null);
        }
        public IReadOnlyList<TenantAuthStatus> AllStatuses() => Tenants.Select(Status).ToList();
        public Task<MsalTokenResult?> TryGetTokenAsync(TenantConfig tenant, CancellationToken ct = default) => Task.FromResult<MsalTokenResult?>(null);
        public Task<MsalTokenResult> SignInAsync(TenantConfig tenant, bool interactive, CancellationToken ct = default)
        {
            Calls.Add("signin:" + tenant.Key);
            return Task.FromResult(Token(tenant.Key));
        }
        public Task<DiscoveredTenant> SignInDiscoverAsync(TenantConfig? settingsFrom = null, bool interactive = true, CancellationToken ct = default)
        {
            Calls.Add((interactive ? "discover" : "discover-silent") + (settingsFrom is null ? "" : ":" + settingsFrom.Key));
            return Task.FromResult(Discover ?? throw new InvalidOperationException("no discover answer"));
        }
        public Task SignOutAsync(TenantConfig tenant) => Task.CompletedTask;
        public Task<IReadOnlyList<CachedAccountInfo>> CachedAccountsAsync() => Task.FromResult<IReadOnlyList<CachedAccountInfo>>(Array.Empty<CachedAccountInfo>());
        public Task<DiscoveredTenant> SwitchAccountAsync(CachedAccountInfo account, TenantConfig? settingsFrom = null) => Task.FromResult(Discover ?? throw new InvalidOperationException("no discover answer"));
        public Task ForgetAccountAsync(CachedAccountInfo account) => Task.CompletedTask;
        public static MsalTokenResult Token(string tenantId) => new("at", DateTime.UtcNow.AddHours(1), Array.Empty<string>(), tenantId, MsalAuthService.WellKnownClientId, "tech@contoso.com");
    }

    // -----------------------------------------------------------------------
    // The editors rendered: alwaysblue.json's rows and the bundle's
    // -----------------------------------------------------------------------

    [Fact]
    public void Editors_render_with_config_rows_and_a_bundle_sourced_row()
    {
        UiThread.Run(() =>
        {
            var (cfg, _, known) = Build((TenantA, "Contoso DEV"), (TenantDev, "DEV"));
            var fake = new FakeAuth { TenantsProvider = () => known.AllTenants };
            var env = new EnvironmentEditorViewModel(cfg, fake, known, SavePath);
            var vm = new SettingsViewModel(new AppSettings(), cfg, fake, env);
            Assert.Same(env, vm.Environment);
            Assert.True(vm.HasEnvironment);

            // Two from the file, one from the bundle; the tenant both have is one row that says so.
            Assert.Equal(new[] { TenantA, TenantB, TenantDev }, env.Tenants.Select(t => t.Key));
            var a = env.Tenants[0];
            Assert.True(a.InConfig);
            Assert.Equal("Contoso", a.Name);
            Assert.Equal("alwaysblue.json and the bundle of GoogleChrome", a.SourceText);
            var dev = env.Tenants[2];
            Assert.True(dev.IsFromBundleOnly);
            Assert.Equal("from bundle of GoogleChrome", dev.SourceText);
            Assert.Equal("DEV", dev.Name);
            Assert.Equal("Packaging", dev.ScopeTagsText);
            Assert.True(dev.NeedsSignIn);
            Assert.Equal("App-only: no sign-in needed", env.Tenants[1].StatusText);
            Assert.Equal("Not signed in", a.StatusText);
            // The bundle's site and domain are listed the same way.
            Assert.Single(env.Sites); Assert.True(env.Sites[0].IsFromBundleOnly); Assert.Equal("CB1", env.Sites[0].Key);
            Assert.Equal("All distribution points", env.Sites[0].DeploymentGroupsText);
            Assert.Single(env.Domains); Assert.Equal("corp.contoso.com", env.Domains[0].Key); Assert.Equal(@"\\dist\share", env.Domains[0].IsDistPath);
            Assert.False(env.IsDirty, "Listing must not mark the editor dirty.");
            Assert.Contains("creates", env.SaveHint);

            var errors = UiThread.Render(new SettingsView(vm), "settings-environment", height: 2400, whileShown: v =>
            {
                env.SelectedTenant = dev;
                UiThread.Pump(TimeSpan.FromMilliseconds(150));
                v.UpdateLayout();
                var texts = Descendants<TextBlock>(v).Where(t => t.IsVisible).Select(t => t.Text).ToList();
                Assert.Contains("from bundle of GoogleChrome", texts);
                Assert.Contains("Contoso", texts);
                Assert.Contains("DEV", texts);
                Assert.Contains("CB1", texts);
                var add = Descendants<Button>(v).Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "TenantsAddToSettings");
                Assert.True(add.IsVisible && add.IsEnabled, "a bundle-only tenant offers Add to settings");
                var key = Descendants<TextBox>(v).Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "TenantKey");
                Assert.False(key.IsEnabled, "a bundle-only tenant is read-only until added");
                Assert.Equal(TenantDev, key.Text);
                // The render shows the Tenants card (the page is taller than any window).
                var card = Descendants<Border>(v).Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "SettingsTenants");
                var viewer = Descendants<ScrollViewer>(v).First(s => s.ScrollableHeight > 0);
                var top = card.TransformToAncestor((FrameworkElement)viewer.Content).Transform(new Point(0, 0)).Y;
                viewer.ScrollToVerticalOffset(top - 8);
            });
            foreach (var e in errors) _out.WriteLine(e);
            Assert.True(UiThread.PathErrors(errors).Count == 0, "settings-environment: binding path errors:\n" + string.Join("\n", UiThread.PathErrors(errors)));
            Assert.False(env.IsDirty, "Showing the editors must not mark them dirty.");

            // Every AuthFlow the configuration accepts has a label, so the dropdown never shows blank.
            foreach (var flow in Enum.GetValues<AuthFlow>())
                Assert.True(Choices.AuthFlow.Any(c => (string)c.Value == flow.ToString()), $"{flow} has no label");
        });
    }

    // -----------------------------------------------------------------------
    // Add to settings, Save (in place, to the chosen file)
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Add_to_settings_merges_by_key_and_save_writes_the_file_in_place()
    {
        var (cfg, _, known) = Build((TenantA, "Contoso DEV"), (TenantDev, "DEV"));
        var tenantsList = cfg.Tenants; var sitesList = cfg.Sites;
        var env = new EnvironmentEditorViewModel(cfg, null, known, SavePath);

        // Before: the file would hold the two configured tenants only; the bundle's are left to the bundle.
        var lists = env.BuildLists();
        Assert.Equal(new[] { TenantA, TenantB }, lists.Tenants.Select(t => t.Key));
        Assert.Empty(lists.Sites); Assert.Empty(lists.Domains);

        var dev = env.Tenants.Single(t => t.Key == TenantDev);
        env.AddToSettingsCommand.Execute(dev);
        env.AddToSettingsCommand.Execute(env.Sites[0]);
        Assert.True(dev.InConfig);
        Assert.True(env.IsDirty);
        Assert.Equal(3, env.Tenants.Count);
        lists = env.BuildLists();
        Assert.Equal(new[] { TenantA, TenantB, TenantDev }, lists.Tenants.Select(t => t.Key));
        Assert.Equal("DEV", lists.Tenants[2].Name);
        Assert.Equal(new[] { "Packaging" }, lists.Tenants[2].ScopeTags);
        Assert.Equal("CB1", Assert.Single(lists.Sites).Key);
        // Adding the same row twice is a no-op.
        env.AddToSettingsCommand.Execute(dev);
        Assert.Equal(3, env.BuildLists().Tenants.Count);

        Assert.Empty(env.Validate());
        Assert.False(File.Exists(SavePath));
        Assert.True(await env.SaveCoreAsync(), env.StatusText);
        Assert.False(env.IsDirty);
        Assert.Contains("Created", env.StatusText);
        Assert.Contains(SavePath, env.StatusText);
        Assert.True(File.Exists(SavePath));
        // In place: the pipeline's list instances are the same objects, now with the bundle's tenant and site.
        Assert.Same(tenantsList, cfg.Tenants); Assert.Same(sitesList, cfg.Sites);
        Assert.Equal(new[] { TenantA, TenantB, TenantDev }, cfg.Tenants.Select(t => t.Key));
        Assert.Equal(SavePath, cfg.ConfigPath);
        var reread = AlwaysBlueConfig.Load(SavePath);
        Assert.Equal(new[] { TenantA, TenantB, TenantDev }, reread.Tenants.Select(t => t.Key));
        Assert.Equal("Interactive", reread.Tenants[2].AuthFlow);
        Assert.Equal("CB1", Assert.Single(reread.Sites).Key);
        Assert.Contains("Saved in", env.SaveHint);

        // Validation stops a save: a ClientSecret tenant without its reference, and an empty key.
        var a = env.Tenants[0];
        a.AuthFlow = "ClientSecret";
        Assert.True(env.IsDirty, "An edit marks the editor dirty.");
        var issues = env.Validate();
        Assert.Contains(issues, i => i.Contains("ClientSecret reference is required"));
        Assert.Contains(issues, i => i.Contains("ClientId is required"));
        a.AuthFlow = "Interactive";
        a.Key = "";
        Assert.Contains(env.Validate(), i => i.Contains("no Key"));
        Assert.False(await env.SaveCoreAsync());
        Assert.True(env.StatusIsError);
        Assert.StartsWith("Not saved", env.StatusText);
        Assert.Equal(3, AlwaysBlueConfig.Load(SavePath).Tenants.Count);
    }

    // -----------------------------------------------------------------------
    // Add tenant from sign-in (the MSAL way)
    // -----------------------------------------------------------------------

    [Fact]
    public async Task A_tenant_found_by_signing_in_is_added_named_and_saved()
    {
        var (cfg, _, known) = Build((TenantDev, "DEV"));
        var fake = new FakeAuth { TenantsProvider = () => known.AllTenants, Discover = new DiscoveredTenant(TenantFound, "Fabrikam Ltd", FakeAuth.Token(TenantFound)) };
        var env = new EnvironmentEditorViewModel(cfg, fake, known, SavePath);
        Assert.False(env.IsInConfig(TenantFound));

        var found = new DiscoveredTenant(TenantFound, "Fabrikam Ltd", FakeAuth.Token(TenantFound));
        Assert.Equal("Fabrikam Ltd", found.DisplayName);
        Assert.Equal("Interactive", found.ToTenantConfig().AuthFlow);
        var message = await env.AddDiscoveredTenantAsync(found);
        Assert.Contains("added", message);
        Assert.Contains("tech@contoso.com", message);
        var row = env.Tenants.Single(t => t.Key == TenantFound);
        Assert.True(row.InConfig);
        Assert.Equal("Fabrikam Ltd", row.Name);
        Assert.Equal("Interactive", row.AuthFlow);
        Assert.Same(row, env.SelectedTenant);
        Assert.True(env.IsInConfig(TenantFound));
        Assert.False(env.IsDirty, "the tenant is saved at once");
        Assert.Contains(TenantFound, AlwaysBlueConfig.Load(SavePath).Tenants.Select(t => t.Key));

        // Again: nothing is added twice.
        message = await env.AddDiscoveredTenantAsync(found);
        Assert.Contains("already in the settings", message);
        Assert.Single(env.Tenants, t => t.Key == TenantFound);

        // A tenant a bundle carries is promoted, not duplicated, and keeps the bundle's name.
        var devFound = new DiscoveredTenant(TenantDev, "Contoso Dev Org", FakeAuth.Token(TenantDev));
        await env.AddDiscoveredTenantAsync(devFound);
        var dev = env.Tenants.Single(t => t.Key == TenantDev);
        Assert.True(dev.InConfig);
        Assert.Equal("DEV", dev.Name);
        Assert.Equal(4, AlwaysBlueConfig.Load(SavePath).Tenants.Count);

        // The account flyout's button goes through the same path and leaves nothing to offer.
        var nothing = new AccountViewModel(fake);
        Assert.False(nothing.CanAddTenant, "no editor, nothing to add to");
        var account = new AccountViewModel(fake, env);
        Assert.True(account.CanAddTenant);
        Assert.False(account.DiscoveredNotInSettings);
        fake.Discover = new DiscoveredTenant(TenantProd, "Prod Org", FakeAuth.Token(TenantProd));
        await account.AddTenantFromSignInCommand.ExecuteAsync(null);
        Assert.Contains(fake.Calls, c => c.StartsWith("discover:", StringComparison.Ordinal));
        Assert.True(env.IsInConfig(TenantProd));
        Assert.False(account.DiscoveredNotInSettings);
        Assert.Contains("Prod Org", account.StatusText);
        Assert.True(account.IsSignedIn, "the button shows the account the discover sign-in landed as");
        Assert.Equal("Prod Org", account.TenantDisplayName);
    }

    [Fact]
    public async Task The_account_button_signs_in_with_no_tenant_pinned_and_offers_a_tenant_the_settings_lack()
    {
        var (cfg, _, known) = Build((TenantDev, "DEV"));
        var fake = new FakeAuth { TenantsProvider = () => known.AllTenants };
        var env = new EnvironmentEditorViewModel(cfg, fake, known, SavePath);
        var account = new AccountViewModel(fake, env);
        Assert.True(account.CanSignIn, "the button needs no configured tenant: the account decides the tenant");
        Assert.False(account.NoSignInTenant, "Contoso signs in from this window");

        // Sign in: silent first, the first sign-in tenant lending its client settings; the account lands in a tenant nobody lists.
        fake.Discover = new DiscoveredTenant(TenantFound, "Fabrikam Ltd", FakeAuth.Token(TenantFound));
        await account.SignInCommand.ExecuteAsync(null);
        Assert.Equal(new[] { "discover-silent:" + TenantA }, fake.Calls);
        Assert.True(account.IsSignedIn);
        Assert.Equal("Fabrikam Ltd", account.TenantDisplayName);
        Assert.True(account.DiscoveredNotInSettings, "the tenant is offered, not written behind the technician's back");
        Assert.True(account.IsPopupOpen, "the flyout reopens on the offer");
        Assert.Contains("not in the settings yet", account.StatusText);
        Assert.False(env.IsInConfig(TenantFound));
        Assert.False(File.Exists(SavePath), "nothing is saved until the offer is taken");

        // The offer: one click adds and saves it, the way Wrapp's TenantDiscovered does.
        await account.AddDiscoveredTenantToSettingsCommand.ExecuteAsync(null);
        Assert.True(env.IsInConfig(TenantFound));
        Assert.False(account.DiscoveredNotInSettings);
        Assert.Contains(TenantFound, AlwaysBlueConfig.Load(SavePath).Tenants.Select(t => t.Key));
        Assert.Equal("Fabrikam Ltd", AlwaysBlueConfig.Load(SavePath).Tenants.Single(t => t.Key == TenantFound).Name);

        // Sign in with a different account: the picker, still unpinned; a known tenant needs no offer.
        fake.Calls.Clear();
        fake.Discover = new DiscoveredTenant(TenantA, "Contoso", FakeAuth.Token(TenantA));
        account.IsPopupOpen = false;
        await account.SignInDifferentAccountCommand.ExecuteAsync(null);
        Assert.Equal(new[] { "discover:" + TenantA }, fake.Calls);
        Assert.False(account.DiscoveredNotInSettings);
        Assert.False(account.IsPopupOpen);
        Assert.Contains("Signed in to Contoso", account.StatusText);

        // A cached account switches in its own tenant, offered the same way.
        fake.Discover = new DiscoveredTenant(TenantProd, "Prod Org", FakeAuth.Token(TenantProd));
        await account.SwitchAccountCommand.ExecuteAsync(new CachedAccountItem { Username = "other@prod.com", Account = new CachedAccountInfo("other@prod.com", TenantProd, "id", null) });
        Assert.True(account.DiscoveredNotInSettings);
        Assert.Equal("Prod Org", account.TenantDisplayName);

        // Only app-only tenants (and no bundle tenant): the button still signs in, and the flyout says what happens.
        cfg.Tenants.ForEach(t => t.AuthFlow = "ClientCert");
        var appOnly = new AccountViewModel(new FakeAuth { TenantsProvider = () => cfg.Tenants }, env);
        Assert.True(appOnly.CanSignIn);
        Assert.True(appOnly.NoSignInTenant);
    }

    // -----------------------------------------------------------------------
    // The run gate and the session's tenant list over the known environment
    // -----------------------------------------------------------------------

    [Fact]
    public void Tenants_to_sign_in_count_the_tenants_a_policy_bundle_names()
    {
        var (cfg, chrome, known) = Build((TenantDev, "DEV"), (TenantProd, "PROD"));
        var run = new RunOptions();
        var other = new CatalogEntry { Name = "Other", Enabled = true }; other.Publish.Enabled = true;

        // Chrome's bundle names DEV and PROD, which alwaysblue.json lacks: both are prompted for, not Contoso.
        Assert.Equal(new[] { TenantDev, TenantProd }, RunSignIn.TenantsToSignIn(cfg, known.Current, new[] { chrome }, run).Select(t => t.Key));
        // An app with no bundle and no targets meets the configured tenants: Contoso (Northwind is app-only).
        Assert.Equal(new[] { TenantA }, RunSignIn.TenantsToSignIn(cfg, known.Current, new[] { other }, run).Select(t => t.Key));
        // Both: the union, each once, alwaysblue.json's first.
        Assert.Equal(new[] { TenantA, TenantDev, TenantProd }, RunSignIn.TenantsToSignIn(cfg, known.Current, new[] { other, chrome }, run).Select(t => t.Key));
        // A policy's own targets win over its bundle's.
        chrome.Publish.Intune.Tenants = new List<string> { TenantA };
        Assert.Equal(new[] { TenantA }, RunSignIn.TenantsToSignIn(cfg, known.Current, new[] { chrome }, run).Select(t => t.Key));
        // A target nobody knows is not prompted for (the run reports it).
        chrome.Publish.Intune.Tenants = new List<string> { "99999999-2222-3333-4444-555555555555" };
        Assert.Empty(RunSignIn.TenantsToSignIn(cfg, known.Current, new[] { chrome }, run));
        // The config-only overload is the same gate over an environment that knows no bundle.
        chrome.Publish.Intune.Tenants = new List<string>();
        Assert.Equal(new[] { TenantA }, RunSignIn.TenantsToSignIn(cfg, new[] { chrome }, run).Select(t => t.Key));

        // The session's tenant list (statuses, token map) follows the provider: config first, then the bundle's.
        using var auth = AuthSession.Offline(cfg);
        Assert.Equal(new[] { TenantA, TenantB }, auth.Tenants.Select(t => t.Key));
        auth.UseTenants(() => known.AllTenants);
        Assert.Equal(new[] { TenantA, TenantB, TenantDev, TenantProd }, auth.Tenants.Select(t => t.Key));
        Assert.Equal(4, auth.AllStatuses().Count);
        Assert.Equal("DEV", auth.AllStatuses()[2].DisplayName);
        Assert.Null(auth.BuildTokenMap());
        // A tenant saved a moment ago counts at once, before the environment is re-read.
        cfg.Tenants.Add(new TenantConfig { Key = TenantFound, Name = "Fabrikam", AuthFlow = "Interactive" });
        Assert.Equal(new[] { TenantA, TenantB, TenantFound, TenantDev, TenantProd }, auth.Tenants.Select(t => t.Key));
    }

    // -----------------------------------------------------------------------
    // Where a new alwaysblue.json goes
    // -----------------------------------------------------------------------

    [Fact]
    public void Save_path_is_the_file_in_use_else_the_repo_else_program_data()
    {
        var programData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AlwaysBlue", "alwaysblue.json");
        Assert.Equal(@"C:\cfg\alwaysblue.json", EnvironmentEditorViewModel.SavePath(@"C:\cfg\alwaysblue.json", @"C:\repo"));
        Assert.Equal(@"C:\repo\alwaysblue.json", EnvironmentEditorViewModel.SavePath(null, @"C:\repo"));
        Assert.Equal(programData, EnvironmentEditorViewModel.SavePath(null, null));
        Assert.Equal(programData, EnvironmentEditorViewModel.SavePath("", ""));

        var cfg = new AlwaysBlueConfig();
        var env = new EnvironmentEditorViewModel(cfg, null, null, SavePath);
        Assert.Equal(SavePath, env.SavePathText);
        Assert.Contains("No alwaysblue.json yet", env.SaveHint);
        Assert.Empty(env.Tenants);
        Assert.False(env.HasTenants);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var d in Descendants<T>(child)) yield return d;
        }
    }
}
