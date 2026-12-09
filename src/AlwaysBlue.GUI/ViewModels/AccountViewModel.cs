// Ported from Wrapp: src/Wrapp.GUI/ViewModels/AccountViewModel.cs - keep near-verbatim; port fixes by diff.
// AlwaysBlue: what the account button and its flyout need, over IAuthSession
// instead of the MsalAuthService directly. Multi-tenant: the button shows the
// first signed-in tenant's account; the flyout lists every known tenant
// (alwaysblue.json's and the ones the policies' bundles carry) with its
// status and a Sign in / Sign out per tenant. The button's Sign in, Sign in
// with a different account and the cached-account switch are Wrapp's account
// sign-in: no tenant pinned, the first configured tenant only lends its
// client settings, and the tenant the account belongs to is the result. A
// tenant the settings lack is offered (Wrapp's "add tenant"): "Add this
// tenant to settings" in the flyout, which reopens to show it; "Add a tenant
// by signing in" does the picker and the add in one go. A tenant row's Sign
// in stays pinned to that tenant. Gone with Wrapp's needs: the DevOps
// account, token claim dialogs, the forced refresh and the auto-refresh
// DispatcherTimer (the AuthSession renews before a run and the module mid-run).
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AlwaysBlue.Config;
using AlwaysBlue.Models;
using AlwaysBlue.Services;

namespace AlwaysBlue.ViewModels;

/// <summary>A cached MSAL account shown in the account flyout.</summary>
public sealed class CachedAccountItem
{
    public string Username { get; init; } = string.Empty;
    public string TenantDisplay { get; init; } = string.Empty;
    public string Initials { get; init; } = string.Empty;
    public CachedAccountInfo? Account { get; init; }
}

/// <summary>One configured tenant in the flyout and on the Settings card: its status and its Sign in / Sign out.</summary>
public sealed partial class TenantAuthRow : ObservableObject
{
    private readonly IAuthSession _auth;
    private readonly Func<TenantConfig, Task> _signIn;
    private readonly Func<TenantConfig, Task> _signOut;

    public TenantAuthRow(IAuthSession auth, TenantAuthStatus status, Func<TenantConfig, Task> signIn, Func<TenantConfig, Task> signOut)
    {
        _auth = auth;
        _signIn = signIn;
        _signOut = signOut;
        Tenant = status.Tenant;
        Apply(status);
    }

    public TenantConfig Tenant { get; }
    public string Name => string.IsNullOrWhiteSpace(Tenant.Name) ? Tenant.Key : Tenant.Name;
    public string TenantId => Tenant.Key;
    public string FlowText => AuthFlows.Friendly(AuthFlows.Parse(Tenant.AuthFlow));
    /// <summary>The GUI signs in for this tenant (Interactive, DeviceCode); app-only tenants only show their status.</summary>
    public bool NeedsSignIn => AuthFlows.NeedsSignIn(AuthFlows.Parse(Tenant.AuthFlow));

    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private string _userPrincipalName = string.Empty;
    [ObservableProperty] private bool _isSignedIn;
    [ObservableProperty] private bool _isBusy;

    /// <summary>Sign in shows when the GUI signs in for the tenant and no valid sign-in is held.</summary>
    public bool ShowSignIn => NeedsSignIn && !IsSignedIn;
    public bool ShowSignOut => NeedsSignIn && IsSignedIn;

    internal void Apply(TenantAuthStatus status)
    {
        StatusText = status.Text;
        UserPrincipalName = status.UserPrincipalName ?? string.Empty;
        IsSignedIn = status.IsSignedIn;
        OnPropertyChanged(nameof(ShowSignIn));
        OnPropertyChanged(nameof(ShowSignOut));
    }

    internal void Refresh() => Apply(_auth.Status(Tenant));

    [RelayCommand]
    private async Task SignInAsync()
    {
        IsBusy = true;
        try { await _signIn(Tenant); }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task SignOutAsync()
    {
        IsBusy = true;
        try { await _signOut(Tenant); }
        finally { IsBusy = false; }
    }
}

/// <summary>
/// Manages the sign-in button state, account flyout, and account switching.
/// Lives in the title bar of the main window.
/// </summary>
public partial class AccountViewModel : StatusViewModelBase
{
    private readonly IAuthSession _auth;
    private readonly EnvironmentEditorViewModel? _environment;
    private DiscoveredTenant? _discovered;

    /// <param name="environment">The Settings editors, through which a tenant found by a sign-in is added and saved; null = no adding.</param>
    public AccountViewModel(IAuthSession auth, EnvironmentEditorViewModel? environment = null)
    {
        _auth = auth;
        _environment = environment;
        auth.StatusChanged += () => AppsViewModel.Post(RefreshFromSession);
        auth.DeviceCodeRequested += prompt => AppsViewModel.Post(() => SafeFireAndForget.Run(() => ShowDeviceCodeAsync(prompt), "device-code-dialog"));
        RefreshFromSession();
    }

    /// <summary>Every known tenant (alwaysblue.json's and the bundles'), with its status.</summary>
    public ObservableCollection<TenantAuthRow> Tenants { get; } = new();

    public bool HasTenants => Tenants.Count > 0;

    /// <summary>The Sign in button works whenever MSAL is there: no tenant pinned, the account decides the tenant.</summary>
    public bool CanSignIn => _auth.IsAvailable;

    /// <summary>No known tenant signs in from this window (every one is app-only, or none is set up): say what Sign in does then.</summary>
    public bool NoSignInTenant => !Tenants.Any(t => t.NeedsSignIn);

    /// <summary>A tenant can be added by signing in (the MSAL session is there and the settings can take it).</summary>
    public bool CanAddTenant => _auth.IsAvailable && _environment is not null;

    /// <summary>The last sign-in with no tenant pinned landed in a tenant the settings do not have: offer to add it.</summary>
    public bool DiscoveredNotInSettings => _discovered is not null && _environment is not null && !_environment.IsInConfig(_discovered.TenantId);

    /// <summary>"Signed in to Contoso (id) as upn. That tenant is not in the settings yet."</summary>
    public string DiscoveredText => _discovered is null ? string.Empty
        : $"Signed in to {_discovered.DisplayName} ({_discovered.TenantId}) as {_discovered.UserPrincipalName}. That tenant is not in the settings yet.";

    /// <summary>
    /// The tenant whose client settings (client id, flow, preferred cached account) an unpinned sign-in
    /// borrows: the first one the GUI signs in for, else the first at all, else none (the well-known client).
    /// </summary>
    private TenantConfig? PrimaryTenant => (Tenants.FirstOrDefault(t => t.NeedsSignIn) ?? Tenants.FirstOrDefault())?.Tenant;

    // -------------------------------------------------------------------
    // Signed-in state (the first signed-in tenant's account on the button)
    // -------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ButtonLabel))]
    [NotifyPropertyChangedFor(nameof(ShowInitials))]
    [NotifyPropertyChangedFor(nameof(ShowPersonIcon))]
    private bool _isSignedIn;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ButtonLabel))]
    private string _displayName = string.Empty;

    [ObservableProperty]
    private string _userPrincipalName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowInitials))]
    [NotifyPropertyChangedFor(nameof(ShowPersonIcon))]
    private string _initials = string.Empty;

    /// <summary>The tenant's name from alwaysblue.json (its id when it has none).</summary>
    [ObservableProperty]
    private string _tenantDisplayName = string.Empty;

    [ObservableProperty]
    private string _tokenExpiry = string.Empty;

    [ObservableProperty]
    private bool _isPopupOpen;

    /// <summary>Label on the title bar button: display name when signed in, "Sign in" otherwise.</summary>
    public string ButtonLabel => IsSignedIn ? DisplayName : "Sign in";

    /// <summary>Show initials circle when signed in and initials are available.</summary>
    public bool ShowInitials => IsSignedIn && !string.IsNullOrEmpty(Initials);

    /// <summary>Show person icon when not signed in or no initials.</summary>
    public bool ShowPersonIcon => !ShowInitials;

    public ObservableCollection<CachedAccountItem> CachedAccounts { get; } = new();

    private void RefreshFromSession()
    {
        var statuses = _auth.AllStatuses();
        // The tenant list follows the session (a saved tenant, a refreshed environment): rows are rebuilt when the keys differ.
        if (statuses.Count != Tenants.Count || statuses.Where((s, i) => !string.Equals(s.TenantId, Tenants[i].TenantId, StringComparison.OrdinalIgnoreCase)).Any())
        {
            Tenants.Clear();
            foreach (var s in statuses)
                Tenants.Add(new TenantAuthRow(_auth, s, t => SignInTenantAsync(t, interactive: false), SignOutTenantAsync));
        }
        else
        {
            foreach (var row in Tenants)
            {
                var s = statuses.FirstOrDefault(x => string.Equals(x.TenantId, row.TenantId, StringComparison.OrdinalIgnoreCase));
                if (s is not null) row.Apply(s);
            }
        }
        var current = statuses.FirstOrDefault(s => s.IsSignedIn);
        if (current is not null)
        {
            Show(current.UserPrincipalName, current.DisplayName, current.ExpiresOnUtc);
        }
        else if (_discovered is { } d && d.Token.ExpiresOnUtc > SystemClock.UtcNow)
        {
            // Signed in to a tenant nobody lists yet: the button still shows the account, and the flyout offers to add the tenant.
            Show(d.UserPrincipalName, d.DisplayName, d.Token.ExpiresOnUtc);
        }
        else
        {
            IsSignedIn = false;
            DisplayName = UserPrincipalName = Initials = TenantDisplayName = TokenExpiry = string.Empty;
        }
        OnPropertyChanged(nameof(HasTenants));
        OnPropertyChanged(nameof(CanSignIn));
        OnPropertyChanged(nameof(NoSignInTenant));
        OnPropertyChanged(nameof(CanAddTenant));
        OnPropertyChanged(nameof(DiscoveredNotInSettings));
        OnPropertyChanged(nameof(DiscoveredText));
    }

    private void Show(string? upn, string tenantName, DateTime? expiresOnUtc)
    {
        upn ??= string.Empty;
        DisplayName = ExtractDisplayName(upn);
        UserPrincipalName = upn;
        Initials = ExtractInitials(upn);
        TenantDisplayName = tenantName;
        TokenExpiry = TenantAuthStatus.ExpiryWords(expiresOnUtc);
        IsSignedIn = true;
    }

    // -------------------------------------------------------------------
    // Commands
    // -------------------------------------------------------------------

    [RelayCommand]
    private async Task TogglePopupAsync()
    {
        if (IsPopupOpen)
        {
            IsPopupOpen = false;
            return;
        }
        RefreshFromSession();
        await RefreshCachedAccountsAsync();
        IsPopupOpen = true;
    }

    /// <summary>
    /// The title-bar button, Wrapp's account sign-in: no tenant pinned (silently when the cache allows,
    /// else the account dialog), the tenant the account belongs to is the result, and one the settings
    /// lack is offered in the flyout.
    /// </summary>
    [RelayCommand]
    private Task SignInAsync()
    {
        IsPopupOpen = false;
        return SignInDiscoverAsync(interactive: false, "Account sign-in");
    }

    /// <summary>Always shows the account picker, so another account can be chosen; no tenant pinned either.</summary>
    [RelayCommand]
    private Task SignInDifferentAccountAsync()
    {
        IsPopupOpen = false;
        return SignInDiscoverAsync(interactive: true, "Account sign-in (different account)");
    }

    private Task SignInDiscoverAsync(bool interactive, string opContext)
        => RunBusyAsync(async () =>
        {
            var found = await _auth.SignInDiscoverAsync(PrimaryTenant, interactive);
            AfterDiscover(found);
        }, opContext);

    /// <summary>
    /// After an unpinned sign-in: the button shows the account; a tenant the settings lack reopens the
    /// flyout with "Add this tenant to settings" (Wrapp's offer), so a fresh machine is one click from a
    /// configured tenant.
    /// </summary>
    private void AfterDiscover(DiscoveredTenant found)
    {
        _discovered = found;
        RefreshFromSession();
        if (DiscoveredNotInSettings)
        {
            StatusText = $"Signed in to {found.DisplayName} as {found.UserPrincipalName}. That tenant is not in the settings yet: add it to publish to it.";
            StatusIsError = false;
            IsPopupOpen = true;
        }
        else
        {
            StatusText = $"Signed in to {found.DisplayName} as {found.UserPrincipalName}.";
            StatusIsError = false;
        }
    }

    /// <summary>Sign out of every tenant. The accounts stay in the cache for a quick re-sign-in.</summary>
    [RelayCommand]
    private async Task SignOutAsync()
    {
        IsPopupOpen = false;
        foreach (var row in Tenants.Where(r => r.IsSignedIn).ToList())
            await SignOutTenantAsync(row.Tenant);
    }

    /// <summary>A cached account: sign in as it, no tenant pinned; its own tenant is the result.</summary>
    [RelayCommand]
    private Task SwitchAccountAsync(CachedAccountItem? item)
    {
        if (item?.Account is null) return Task.CompletedTask;
        IsPopupOpen = false;
        return RunBusyAsync(async () =>
        {
            var found = await _auth.SwitchAccountAsync(item.Account, PrimaryTenant);
            AfterDiscover(found);
        }, "Account switch");
    }

    [RelayCommand]
    private async Task ForgetAccountAsync(CachedAccountItem? item)
    {
        if (item?.Account is null) return;
        try
        {
            await _auth.ForgetAccountAsync(item.Account);
            CachedAccounts.Remove(item);
            RefreshFromSession();
        }
        catch (Exception ex) { StatusText = $"Could not forget the account: {ex.Message}"; StatusIsError = true; }
    }

    /// <summary>
    /// The MSAL way to add a tenant: sign in with no tenant pinned (the account picker), take the tenant the
    /// account landed in, name it through Graph, and add it to the settings (saved) when it is not there.
    /// </summary>
    [RelayCommand]
    private Task AddTenantFromSignInAsync()
    {
        IsPopupOpen = false;
        if (!CanAddTenant) return Task.CompletedTask;
        return RunBusyAsync(async () =>
        {
            var found = await _auth.SignInDiscoverAsync(PrimaryTenant, interactive: true);
            _discovered = found;
            StatusText = await _environment!.AddDiscoveredTenantAsync(found);
            RefreshFromSession();
        }, "Add tenant from sign-in");
    }

    /// <summary>The flyout's offer when the signed-in tenant is not in the settings.</summary>
    [RelayCommand]
    private Task AddDiscoveredTenantToSettingsAsync()
    {
        if (_discovered is not { } found || _environment is null) return Task.CompletedTask;
        return RunBusyAsync(async () =>
        {
            StatusText = await _environment.AddDiscoveredTenantAsync(found);
            RefreshFromSession();
        }, "Add tenant to settings");
    }

    [RelayCommand]
    private void OpenSettings()
    {
        IsPopupOpen = false;
        NavigationRequests.Open(NavigationSection.Settings);
    }

    private Task SignInTenantAsync(TenantConfig tenant, bool interactive)
        => RunBusyAsync(async () =>
        {
            await _auth.SignInAsync(tenant, interactive);
            RefreshFromSession();
        }, "Account sign-in");

    private async Task SignOutTenantAsync(TenantConfig tenant)
    {
        try
        {
            await _auth.SignOutAsync(tenant);
            RefreshFromSession();
        }
        catch (Exception ex) { StatusText = $"Sign-out failed: {ex.Message}"; StatusIsError = true; }
    }

    // -------------------------------------------------------------------
    // Device code: the code and the URL in a dialog, with Copy
    // -------------------------------------------------------------------

    private static async Task ShowDeviceCodeAsync(DeviceCodePrompt prompt)
    {
        var panel = new DeviceCodePanel();
        panel.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = string.IsNullOrEmpty(prompt.TenantName)
                ? "To sign in, open the page below on any device and enter the code."
                : $"To sign in to {prompt.TenantName}, open the page below on any device and enter the code.",
            TextWrapping = System.Windows.TextWrapping.Wrap, Margin = new System.Windows.Thickness(0, 0, 0, 12),
        });
        panel.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = prompt.UserCode, FontSize = 28, FontWeight = System.Windows.FontWeights.SemiBold, FontFamily = new System.Windows.Media.FontFamily("Consolas"),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center, Margin = new System.Windows.Thickness(0, 0, 0, 8),
        });
        var link = new System.Windows.Controls.TextBlock { TextWrapping = System.Windows.TextWrapping.Wrap, HorizontalAlignment = System.Windows.HorizontalAlignment.Center };
        var hyperlink = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(prompt.VerificationUrl)) { NavigateUri = new Uri(prompt.VerificationUrl) };
        hyperlink.RequestNavigate += (_, e) => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); } catch (Exception ex) { AppLogger.Warn($"Could not open the browser: {ex.Message}"); } };
        link.Inlines.Add(hyperlink);
        panel.Children.Add(link);
        var buttons = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Center, Margin = new System.Windows.Thickness(0, 12, 0, 0) };
        var copy = new System.Windows.Controls.Button { Content = "Copy code", Padding = new System.Windows.Thickness(12, 4, 12, 4), Margin = new System.Windows.Thickness(0, 0, 8, 0) };
        copy.Click += (_, _) => { try { System.Windows.Clipboard.SetText(prompt.UserCode); copy.Content = "Copied"; } catch (Exception ex) { AppLogger.Warn($"Clipboard: {ex.Message}"); } };
        var copyLink = new System.Windows.Controls.Button { Content = "Copy link", Padding = new System.Windows.Thickness(12, 4, 12, 4) };
        copyLink.Click += (_, _) => { try { System.Windows.Clipboard.SetText(prompt.VerificationUrl); copyLink.Content = "Copied"; } catch (Exception ex) { AppLogger.Warn($"Clipboard: {ex.Message}"); } };
        buttons.Children.Add(copy);
        buttons.Children.Add(copyLink);
        panel.Children.Add(buttons);
        panel.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = "This window closes by itself once the sign-in completes. The code is good for 15 minutes.",
            FontSize = 11.5, TextWrapping = System.Windows.TextWrapping.Wrap, Margin = new System.Windows.Thickness(0, 12, 0, 0), Opacity = 0.7,
        });
        // The flow polls in the background; the dialog closes itself when it ends.
        _ = prompt.Done.ContinueWith(_ => AppsViewModel.Post(panel.RequestClose), TaskScheduler.Default);
        await FluentDialog.ShowScrollableContentAsync("Sign in with a device code", panel, "Close");
    }

    private sealed class DeviceCodePanel : System.Windows.Controls.StackPanel, FluentDialog.IClosableDialogContent
    {
        public event Action? CloseRequested;
        public void RequestClose() => CloseRequested?.Invoke();
    }

    // -------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------

    private async Task RefreshCachedAccountsAsync()
    {
        try
        {
            var accounts = await _auth.CachedAccountsAsync();
            CachedAccounts.Clear();
            foreach (var account in accounts)
            {
                // Skip the currently signed-in user
                if (string.Equals(account.Username, UserPrincipalName, StringComparison.OrdinalIgnoreCase))
                    continue;
                var tenant = _auth.Tenants.FirstOrDefault(t => string.Equals(t.Key, account.HomeTenantId, StringComparison.OrdinalIgnoreCase));
                CachedAccounts.Add(new CachedAccountItem
                {
                    Username = account.Username,
                    TenantDisplay = tenant is { Name.Length: > 0 } ? tenant.Name : account.HomeTenantId,
                    Initials = ExtractInitials(account.Username),
                    Account = account,
                });
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"[MSAL] Failed to load cached accounts: {ex.Message}");
        }
    }

    internal static string ExtractDisplayName(string upn)
    {
        // "user@domain.com" -> "user" with first letter capitalized
        var atIndex = upn.IndexOf('@');
        var name = atIndex > 0 ? upn[..atIndex] : upn;

        // Use last two dot-separated parts: "azure.john.doe" -> "John Doe"
        var parts = name.Split('.');
        if (parts.Length >= 2)
        {
            var relevant = parts.Length > 2 ? parts[^2..] : parts;
            return string.Join(" ", relevant.Select(p =>
                p.Length > 0 ? char.ToUpper(p[0]) + p[1..] : p));
        }

        return name.Length > 0 ? char.ToUpper(name[0]) + name[1..] : name;
    }

    internal static string ExtractInitials(string upn)
    {
        var atIndex = upn.IndexOf('@');
        var name = atIndex > 0 ? upn[..atIndex] : upn;
        if (name.Length == 0) return string.Empty;

        // Use the last two dot-separated parts so that
        // "azure.firstname.lastname" -> "FL" (not "AF").
        var parts = name.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2)
        {
            var first = parts[^2];
            var last  = parts[^1];
            return $"{char.ToUpper(first[0])}{char.ToUpper(last[0])}";
        }

        return name.Length >= 2
            ? $"{char.ToUpper(name[0])}{char.ToUpper(name[1])}"
            : name.ToUpper();
    }
}
