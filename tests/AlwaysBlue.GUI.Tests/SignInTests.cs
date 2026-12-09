// The technician's sign-in without MSAL: the token-map entry's shape (the
// contract with Wrapp.Packager's Use-WrappTenantToken), which tenants a run
// needs a sign-in for, the status every AuthFlow maps to, the gate's silent-
// first / prompt / cancel order over a fake session, and the account button,
// its flyout and the Settings Tenants editor rendered signed-out. No MSAL type
// is ever constructed here: AuthSession.Offline never creates one.
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AlwaysBlue.Catalog;
using AlwaysBlue.Config;
using AlwaysBlue.Models;
using AlwaysBlue.Pipeline;
using AlwaysBlue.Services;
using AlwaysBlue.State;
using AlwaysBlue.ViewModels;
using AlwaysBlue.Views;
using Xunit;
using Xunit.Abstractions;

namespace AlwaysBlue.GUI.Tests;

public class SignInTests
{
    private readonly ITestOutputHelper _out;
    public SignInTests(ITestOutputHelper output) => _out = output;

    private const string TenantA = "11111111-2222-3333-4444-555555555555";
    private const string TenantB = "22222222-2222-3333-4444-555555555555";
    private const string TenantC = "33333333-2222-3333-4444-555555555555";

    /// <summary>Three tenants, one per kind of flow, over the user's paths (nothing is written).</summary>
    private static AlwaysBlueConfig ConfigWithTenants(bool publish = true)
    {
        var cfg = AlwaysBlueConfig.Load();
        cfg.Features.Publish = publish;
        cfg.Tenants = new List<TenantConfig>
        {
            new() { Key = TenantA, Name = "Contoso", AuthFlow = "Interactive" },
            new() { Key = TenantB, Name = "Fabrikam", AuthFlow = "DeviceCode" },
            new() { Key = TenantC, Name = "Northwind", AuthFlow = "ClientCert", ClientId = "app", CertThumbprint = new string('A', 40) },
        };
        return cfg;
    }

    private static CatalogEntry App(string name, bool publish, params string[] tenants)
    {
        var e = new CatalogEntry { Name = name, Enabled = true };
        e.Publish.Enabled = publish;
        e.Publish.Intune.Tenants = tenants.ToList();
        return e;
    }

    // -----------------------------------------------------------------------
    // The token map entry
    // -----------------------------------------------------------------------

    [Fact]
    public void Token_map_entry_has_the_contract_properties()
    {
        var expires = new DateTime(2026, 10, 26, 12, 0, 0, DateTimeKind.Utc);
        var token = new MsalTokenResult("at", expires, new[] { "Group.Read.All" }, TenantA, MsalAuthService.WellKnownClientId, "tech@contoso.com");
        var handle = Guid.NewGuid();
        var entry = PowerShellTokenBridge.BuildTokenMapEntry(token, handle);

        Assert.Equal(new[] { "AccessToken", "ExpiresOnUtc", "Scopes", "ClientId", "TenantId", "RefreshHandle" }, entry.Properties.Select(p => p.Name).ToArray());
        Assert.Equal(new[] { "AccessToken", "ExpiresOnUtc", "Scopes", "ClientId", "TenantId", "RefreshHandle" }, PowerShellTokenBridge.EntryProperties);
        Assert.Equal("at", entry.Properties["AccessToken"].Value);
        var exp = Assert.IsType<DateTime>(entry.Properties["ExpiresOnUtc"].Value);
        Assert.Equal(DateTimeKind.Utc, exp.Kind);
        Assert.Equal(expires, exp);
        Assert.Equal(new[] { "Group.Read.All" }, Assert.IsType<string[]>(entry.Properties["Scopes"].Value));
        Assert.Equal(MsalAuthService.WellKnownClientId, entry.Properties["ClientId"].Value);
        Assert.Equal(TenantA, entry.Properties["TenantId"].Value);
        Assert.Equal(handle.ToString("D"), entry.Properties["RefreshHandle"].Value);
        // The wrapper keys the map by TenantId and the module reads the strings as they are: no PSObject wrapping.
        Assert.Null(PowerShellTokenBridge.BuildTokenMapEntry(token, null).Properties["RefreshHandle"].Value);
    }

    // -----------------------------------------------------------------------
    // Which tenants need a sign-in for a run
    // -----------------------------------------------------------------------

    [Fact]
    public void Tenants_to_sign_in_follow_the_apps_publish_targets()
    {
        var cfg = ConfigWithTenants();
        var run = new RunOptions();

        // One app to tenant A: only A, and only because it is Interactive.
        Assert.Equal(new[] { TenantA }, RunSignIn.TenantsToSignIn(cfg, new[] { App("a", true, TenantA) }, run).Select(t => t.Key));
        // An app with no tenant list publishes wherever the bundle routes: every sign-in tenant, never the app-only one.
        Assert.Equal(new[] { TenantA, TenantB }, RunSignIn.TenantsToSignIn(cfg, new[] { App("a", true) }, run).Select(t => t.Key));
        // Only the app-only tenant: nothing to sign in to.
        Assert.Empty(RunSignIn.TenantsToSignIn(cfg, new[] { App("a", true, TenantC) }, run));
        // Publish off on the app, or an unknown tenant id: nothing.
        Assert.Empty(RunSignIn.TenantsToSignIn(cfg, new[] { App("a", false, TenantA) }, run));
        Assert.Empty(RunSignIn.TenantsToSignIn(cfg, new[] { App("a", true, "99999999-2222-3333-4444-555555555555") }, run));
        // Several apps: the union, each tenant once, in alwaysblue.json's order.
        Assert.Equal(new[] { TenantA, TenantB }, RunSignIn.TenantsToSignIn(cfg, new[] { App("a", true, TenantB), App("b", true, TenantA), App("c", true, TenantA) }, run).Select(t => t.Key));
        // Packaging off means Publish cannot run (the catalog refuses it), so no prompt either.
        var noPackaging = App("a", true, TenantA); noPackaging.Packaging.Enabled = false;
        Assert.Empty(RunSignIn.TenantsToSignIn(cfg, new[] { noPackaging }, run));
    }

    [Fact]
    public void No_prompt_when_publishing_is_off_or_the_run_stops_before_publish()
    {
        var apps = new[] { App("a", true, TenantA) };
        Assert.Empty(RunSignIn.TenantsToSignIn(ConfigWithTenants(publish: false), apps, new RunOptions()));
        Assert.Empty(RunSignIn.TenantsToSignIn(ConfigWithTenants(), apps, new RunOptions { Force = true, StopAfter = StageNames.Package }));
        Assert.Empty(RunSignIn.TenantsToSignIn(ConfigWithTenants(), apps, new RunOptions { Force = true, StopAfter = StageNames.Acquire }));
        Assert.NotEmpty(RunSignIn.TenantsToSignIn(ConfigWithTenants(), apps, new RunOptions { StopAfter = StageNames.Publish }));
        Assert.NotEmpty(RunSignIn.TenantsToSignIn(ConfigWithTenants(), apps, new RunOptions { StopAfter = StageNames.Notify }));
        Assert.True(RunSignIn.ReachesPublish(new RunOptions()));
        Assert.False(RunSignIn.ReachesPublish(new RunOptions { StopAfter = StageNames.Package }));
    }

    [Fact]
    public void Apps_in_a_run_follow_the_orchestrator()
    {
        var due = App("due", true); due.Schedule.Every = "PT1H";
        var disabled = App("off", true); disabled.Enabled = false;
        var entries = new[] { due, disabled };
        AppState Fresh(string name) => new() { Name = name };
        // A scheduled run: enabled apps that are due (a never-run app is due).
        Assert.Equal(new[] { "due" }, RunSignIn.AppsInRun(entries, new RunOptions(), Fresh, DateTimeOffset.UtcNow).Select(e => e.Name));
        // Forced: every enabled app, schedule or not.
        var ran = new AppState { Name = "due", NextCheckUtc = DateTimeOffset.UtcNow.AddHours(1) };
        Assert.Empty(RunSignIn.AppsInRun(entries, new RunOptions(), n => n == "due" ? ran : Fresh(n), DateTimeOffset.UtcNow));
        Assert.Equal(new[] { "due" }, RunSignIn.AppsInRun(entries, new RunOptions { Force = true }, n => n == "due" ? ran : Fresh(n), DateTimeOffset.UtcNow).Select(e => e.Name));
        // Named: the named apps, enabled or not.
        Assert.Equal(new[] { "off" }, RunSignIn.AppsInRun(entries, new RunOptions { Names = new[] { "OFF" } }, Fresh, DateTimeOffset.UtcNow).Select(e => e.Name));
    }

    // -----------------------------------------------------------------------
    // Status per AuthFlow (no MSAL)
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Status_maps_every_auth_flow()
    {
        Assert.Equal(AuthFlow.Interactive, AuthFlows.Parse("interactive"));
        Assert.Equal(AuthFlow.ManagedIdentity, AuthFlows.Parse("ManagedIdentity"));
        Assert.Equal(AuthFlow.Interactive, AuthFlows.Parse(""));
        Assert.True(AuthFlows.NeedsSignIn(AuthFlow.Interactive));
        Assert.True(AuthFlows.NeedsSignIn(AuthFlow.DeviceCode));
        Assert.False(AuthFlows.NeedsSignIn(AuthFlow.ClientSecret));
        Assert.False(AuthFlows.NeedsSignIn(AuthFlow.ClientCert));
        Assert.False(AuthFlows.NeedsSignIn(AuthFlow.ManagedIdentity));
        foreach (var flow in Enum.GetValues<AuthFlow>())
            Assert.False(string.IsNullOrWhiteSpace(AuthFlows.Friendly(flow)), $"{flow} has no friendly words");

        var cfg = ConfigWithTenants();
        cfg.Tenants.Add(new TenantConfig { Key = "44444444-2222-3333-4444-555555555555", Name = "Secret", AuthFlow = "ClientSecret" });
        cfg.Tenants.Add(new TenantConfig { Key = "55555555-2222-3333-4444-555555555555", Name = "Managed", AuthFlow = "ManagedIdentity" });
        using var auth = AuthSession.Offline(cfg);
        Assert.False(auth.IsAvailable);
        var statuses = auth.AllStatuses();
        Assert.Equal(new[] { TenantAuthState.SignedOut, TenantAuthState.SignedOut, TenantAuthState.NotNeeded, TenantAuthState.NotNeeded, TenantAuthState.NotNeeded },
            statuses.Select(s => s.State).ToArray());
        Assert.Equal("Not signed in", statuses[0].Text);
        Assert.Equal("App-only: no sign-in needed", statuses[2].Text);
        Assert.Equal("Contoso", statuses[0].DisplayName);
        Assert.Null(auth.BuildTokenMap());
        Assert.Null(await auth.TryGetTokenAsync(cfg.Tenants[0]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => auth.SignInAsync(cfg.Tenants[0], false));
        Assert.Equal(0, MsalRefreshRegistry.Count);

        // The words for a signed-in status.
        var signedIn = new TenantAuthStatus(cfg.Tenants[0], AuthFlow.Interactive, TenantAuthState.SignedIn, "tech@contoso.com", DateTime.UtcNow.AddMinutes(50));
        Assert.StartsWith("Signed in as tech@contoso.com, expires in", signedIn.Text);
        Assert.True(signedIn.IsSignedIn);
        var expired = new TenantAuthStatus(cfg.Tenants[0], AuthFlow.Interactive, TenantAuthState.Expired, "tech@contoso.com", null);
        Assert.Contains("sign in again", expired.Text);
        Assert.Equal("TC", AccountViewModel.ExtractInitials("tech.contoso@contoso.com"));
        Assert.Equal("Tech", AccountViewModel.ExtractDisplayName("tech@contoso.com"));
    }

    // -----------------------------------------------------------------------
    // The gate over a fake session: silent first, prompt, cancel
    // -----------------------------------------------------------------------

    private sealed class FakeAuth : IAuthSession
    {
        public readonly List<string> Calls = new();
        public HashSet<string> SilentOk { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Cancels { get; } = new(StringComparer.OrdinalIgnoreCase);
        public IReadOnlyList<TenantConfig> Tenants { get; init; } = Array.Empty<TenantConfig>();
        public bool IsAvailable => true;
        public string CachePath => @"C:\fake\msal_cache.bin";
        public event Action? StatusChanged { add { } remove { } }
        public event Action<DeviceCodePrompt>? DeviceCodeRequested { add { } remove { } }
        public TenantAuthStatus Status(TenantConfig tenant) => new(tenant, AuthFlows.Parse(tenant.AuthFlow), TenantAuthState.SignedOut, null, null);
        public IReadOnlyList<TenantAuthStatus> AllStatuses() => Tenants.Select(Status).ToList();
        public Task<MsalTokenResult?> TryGetTokenAsync(TenantConfig tenant, CancellationToken ct = default)
        {
            Calls.Add("silent:" + tenant.Name);
            return Task.FromResult(SilentOk.Contains(tenant.Key) ? Token(tenant) : null);
        }
        public Task<MsalTokenResult> SignInAsync(TenantConfig tenant, bool interactive, CancellationToken ct = default)
        {
            Calls.Add((interactive ? "picker:" : "prompt:") + tenant.Name);
            if (Cancels.Contains(tenant.Key)) throw new OperationCanceledException("User cancelled authentication.");
            return Task.FromResult(Token(tenant)!);
        }
        public Task<DiscoveredTenant> SignInDiscoverAsync(TenantConfig? settingsFrom = null, bool interactive = true, CancellationToken ct = default) => throw new InvalidOperationException("not in this test");
        public Task SignOutAsync(TenantConfig tenant) => Task.CompletedTask;
        public Task<IReadOnlyList<CachedAccountInfo>> CachedAccountsAsync() => Task.FromResult<IReadOnlyList<CachedAccountInfo>>(Array.Empty<CachedAccountInfo>());
        public Task<DiscoveredTenant> SwitchAccountAsync(CachedAccountInfo account, TenantConfig? settingsFrom = null) => throw new InvalidOperationException("not in this test");
        public Task ForgetAccountAsync(CachedAccountInfo account) => Task.CompletedTask;
        public HashSet<string> Ungranted { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>A token carrying the publish scopes, minus the ones the tenant has not granted (Entra puts every consented scope in).</summary>
        private MsalTokenResult? Token(TenantConfig t) => new("at", DateTime.UtcNow.AddHours(1), GraphScopes.For(t).Where(s => !Ungranted.Contains(s)).ToArray(), t.Key, MsalAuthService.WellKnownClientId, "tech@contoso.com");
    }

    [Fact]
    public async Task Gate_signs_in_silently_first_and_cancels_the_run_on_a_cancelled_prompt()
    {
        var cfg = ConfigWithTenants();
        var fake = new FakeAuth { Tenants = cfg.Tenants };
        fake.SilentOk.Add(TenantA);
        var tenants = cfg.Tenants.Take(2).ToList();

        var (ok, reason) = await RunSignIn.EnsureSignedInAsync(fake, tenants);
        Assert.True(ok); Assert.Null(reason);
        Assert.Equal(new[] { "silent:Contoso", "silent:Fabrikam", "prompt:Fabrikam" }, fake.Calls);

        fake.Calls.Clear();
        fake.Cancels.Add(TenantB);
        (ok, reason) = await RunSignIn.EnsureSignedInAsync(fake, tenants);
        Assert.False(ok);
        Assert.Contains("Fabrikam", reason);
        Assert.Contains("cancelled", reason);
        Assert.Equal(new[] { "silent:Contoso", "silent:Fabrikam", "prompt:Fabrikam" }, fake.Calls);

        // Nothing to sign in to: no call at all.
        fake.Calls.Clear();
        Assert.True((await RunSignIn.EnsureSignedInAsync(fake, Array.Empty<TenantConfig>())).Ok);
        Assert.Empty(fake.Calls);

        // Signed in, but the tenant never consented to the mobile-apps scope: the run does not start, and says which permission.
        fake.Cancels.Clear();
        fake.Ungranted.Add(GraphScopes.MobileApps);
        (ok, reason) = await RunSignIn.EnsureSignedInAsync(fake, tenants.Take(1).ToList());
        Assert.False(ok);
        Assert.Contains("has not granted DeviceManagementApps.ReadWrite.All", reason);
        Assert.Contains("Contoso", reason);
        fake.Ungranted.Clear();
        // A tenant with scope tags needs the RBAC read scope too; one without does not.
        var tagged = new TenantConfig { Key = TenantA, Name = "Contoso", AuthFlow = "Interactive", ScopeTags = new List<string> { "Helpdesk" } };
        var token = new MsalTokenResult("at", DateTime.UtcNow.AddHours(1), GraphScopes.Publish, TenantA, MsalAuthService.WellKnownClientId, "tech@contoso.com");
        Assert.Equal(new[] { GraphScopes.ScopeTags }, RunSignIn.MissingPermissions(tagged, token));
        Assert.Empty(RunSignIn.MissingPermissions(cfg.Tenants[0], token));
        // A token that names no scopes (a fake issuer) is not judged.
        Assert.Empty(RunSignIn.MissingPermissions(tagged, token with { Scopes = Array.Empty<string>() }));
    }

    // -----------------------------------------------------------------------
    // Renders: the account button and flyout signed out, the Settings Tenants card
    // -----------------------------------------------------------------------

    [Fact]
    public void Account_button_and_flyout_render_signed_out()
    {
        UiThread.Run(() =>
        {
            var cfg = ConfigWithTenants();
            using var auth = AuthSession.Offline(cfg);
            var accountVm = new AccountViewModel(auth);
            Assert.False(accountVm.IsSignedIn);
            Assert.Equal("Sign in", accountVm.ButtonLabel);
            Assert.True(accountVm.ShowPersonIcon);
            Assert.True(accountVm.HasTenants);
            Assert.False(accountVm.CanSignIn, "offline: nothing to sign in with");
            Assert.Equal(3, accountVm.Tenants.Count);
            Assert.True(accountVm.Tenants[0].ShowSignIn);
            Assert.False(accountVm.Tenants[2].ShowSignIn, "an app-only tenant has no Sign in");
            Assert.Equal("App-only (certificate)", accountVm.Tenants[2].FlowText);

            var mainVm = new MainViewModel(new BackgroundJobTracker(), accountVm);
            // The control MainWindow hosts in its title bar. A Popup would open a real desktop window, so its content is
            // taken out and rendered in the off-screen harness below the button, as the open flyout would look.
            var account = new AccountPanel { DataContext = mainVm };
            var flyout = (FrameworkElement)account.AccountPopup.Child;
            account.AccountPopup.Child = null;
            var panel = new StackPanel { DataContext = mainVm, HorizontalAlignment = HorizontalAlignment.Left };
            panel.Children.Add(account);
            panel.Children.Add(flyout);
            var errors = UiThread.Render(panel, "account-signed-out", width: 480, height: 560, whileShown: _ =>
            {
                Assert.False(account.AccountPopup.IsOpen);
                Assert.Contains("Sign in", Descendants<TextBlock>(account.AccountButton).Select(t => t.Text));
                var texts = Descendants<TextBlock>(flyout).Where(t => t.IsVisible).Select(t => t.Text).ToList();
                Assert.Contains("Not signed in", texts);
                Assert.Contains("Contoso", texts);
                Assert.Contains("Northwind", texts);
                Assert.Contains("App-only: no sign-in needed", texts);
            });
            foreach (var e in errors) _out.WriteLine(e);
            Assert.True(UiThread.PathErrors(errors).Count == 0, "account: binding path errors:\n" + string.Join("\n", UiThread.PathErrors(errors)));
        });
    }

    [Fact]
    public void Settings_tenants_card_renders()
    {
        UiThread.Run(() =>
        {
            var cfg = ConfigWithTenants();
            using var auth = AuthSession.Offline(cfg);
            // The editor's save path is a temp file: the render never touches the user's alwaysblue.json.
            var savePath = Path.Combine(Path.GetTempPath(), "AlwaysBlue.GUI.Tests", "settings-tenants", "alwaysblue.json");
            var vm = new SettingsViewModel(new AppSettings(), cfg, auth, new EnvironmentEditorViewModel(cfg, auth, null, savePath));
            Assert.NotNull(vm.Environment);
            Assert.Equal(3, vm.Environment!.Tenants.Count);
            Assert.True(vm.Environment.HasTenants);
            Assert.All(vm.Environment.Tenants, t => Assert.True(t.InConfig));
            Assert.Same(vm.Environment.Tenants[0], vm.Environment.SelectedTenant);
            Assert.Equal(PlatformConfig.MsalCachePath, vm.MsalCachePathText);
            Assert.EndsWith("msal_cache.bin", vm.MsalCachePathText);
            var errors = UiThread.Render(new SettingsView(vm), "settings-tenants", height: 2200, whileShown: v =>
            {
                var texts = Descendants<TextBlock>(v).Select(t => t.Text).ToList();
                Assert.Contains("Contoso", texts);
                Assert.Contains("Fabrikam", texts);
                Assert.Contains("Northwind", texts);
                Assert.Contains("Not signed in", texts);
                var combo = Descendants<ComboBox>(v).Single(c => System.Windows.Automation.AutomationProperties.GetAutomationId(c) == "TenantAuthFlow");
                Assert.Equal("Interactive", combo.SelectedValue);
                Assert.Equal("Sign in with your account", ((Choice)combo.SelectedItem).Label);
                foreach (var sv in Descendants<ScrollViewer>(v).Where(s => s.ScrollableHeight > 0)) sv.ScrollToEnd();
            });
            foreach (var e in errors) _out.WriteLine(e);
            Assert.True(UiThread.PathErrors(errors).Count == 0, "settings-tenants: binding path errors:\n" + string.Join("\n", UiThread.PathErrors(errors)));
            Assert.False(vm.Environment.IsDirty, "Rendering must not mark the editor dirty.");
            Assert.False(File.Exists(savePath), "Rendering must not save.");

            // Without a session the editors still list the file's tenants (no status to show, Test connection refuses).
            var bare = new SettingsViewModel(new AppSettings(), cfg);
            Assert.NotNull(bare.Environment);
            Assert.Equal(3, bare.Environment!.Tenants.Count);
            Assert.False(bare.Environment.CanSignIn);
            Assert.Equal(PlatformConfig.MsalCachePath, bare.MsalCachePathText);
        });
    }

    [Fact]
    public void Runs_view_offers_run_every_app_under_the_run_button()
    {
        UiThread.Run(() =>
        {
            var g = Gui.Get();
            var vm = new RunsViewModel(g.Jobs, g.Core, AuthSession.Offline(g.Core.Config));
            Assert.True(vm.RunAllAppsCommand.CanExecute(null));
            var errors = UiThread.Render(new RunsView { DataContext = vm }, "runs-run-all", whileShown: v =>
            {
                // The arrow beside Run scheduled apps now holds the other run modes. The menu is read, never opened:
                // a ContextMenu is a real window.
                var arrow = Descendants<Button>(v).Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "RunsRunVariants");
                var menu = arrow.ContextMenu!;
                menu.DataContext = arrow.DataContext;
                var item = menu.Items.OfType<MenuItem>().Single(m => System.Windows.Automation.AutomationProperties.GetAutomationId(m) == "RunsRunAll");
                Assert.Equal("Run every app now…", item.Header);
                Assert.Same(vm.RunAllAppsCommand, item.Command);
                Assert.True(item.IsEnabled);
                Assert.Contains(menu.Items.OfType<MenuItem>(), m => ReferenceEquals(m.Command, vm.RunAcquireOnlyCommand));
                Assert.True(AlwaysBlue.Helpers.MenuButton.GetOpensMenu(arrow));
            });
            Assert.True(UiThread.PathErrors(errors).Count == 0, string.Join("\n", UiThread.PathErrors(errors)));
        });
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
