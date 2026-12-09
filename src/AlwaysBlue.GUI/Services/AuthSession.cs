// AlwaysBlue: the technician's sign-in, one state per known tenant (the
// tenants of alwaysblue.json and the ones the policies' bundles carry, from
// a provider the KnownEnvironmentService feeds), over the MsalAuthService
// ported from Wrapp. It hands the tokens it holds to AlwaysBlue.Core's
// RunspaceHost (TokenMapProvider: fresh $Global:WrappTokenMap entries before
// every PowerShell call, each with a refresh handle the
// Invoke-WrappTokenRefresh cmdlet resolves mid-run) and tells the account
// button, the Settings editors and the run gates where each tenant stands.
// App-only tenants (ClientSecret, ClientCert, ManagedIdentity) are "no
// sign-in needed": Wrapp.Packager signs those in on its own.
//
// Two bindings, Wrapp's split. The account button signs in with no tenant
// pinned (SignInDiscoverAsync, TenantBinding.Discover): the first configured
// tenant only supplies the client id and the flow, the account picked decides
// the tenant, which is named through Graph and offered for the settings when
// they lack it. A run's gate, a tenant row and Test connection sign in pinned
// (SignInAsync, TenantBinding.Pinned): the tenant is the target of a publish,
// a token for any other tenant is refused. Every request asks for the
// mobile-apps scopes only (GraphScopes.For). A run that outlives its token
// refreshes it through the handle; when that needs the technician, the
// MsalRefreshRegistry.SignInRequired hook signs in again from here.
using System.Management.Automation;
using AlwaysBlue.Config;
using AlwaysBlue.Models;
using Microsoft.Identity.Client;

namespace AlwaysBlue.Services;

public enum TenantAuthState
{
    /// <summary>An app-only flow: the PowerShell side signs in, the GUI never does.</summary>
    NotNeeded,
    SignedOut,
    SignedIn,
    /// <summary>A sign-in was there but its token ran out and could not be renewed silently.</summary>
    Expired,
}

/// <summary>
/// Where one configured tenant stands with the technician's sign-in. <paramref name="MissingScopes"/>:
/// the permissions a publish to this tenant needs that the sign-in's token does not carry (the tenant
/// has not consented to them); empty when all are there or nobody is signed in.
/// </summary>
public sealed record TenantAuthStatus(TenantConfig Tenant, AuthFlow Flow, TenantAuthState State, string? UserPrincipalName, DateTime? ExpiresOnUtc, string[]? MissingScopes = null)
{
    public string TenantId => Tenant.Key;
    public string DisplayName => string.IsNullOrWhiteSpace(Tenant.Name) ? Tenant.Key : Tenant.Name;
    public bool NeedsSignIn => AuthFlows.NeedsSignIn(Flow);
    public bool IsSignedIn => State == TenantAuthState.SignedIn;
    /// <summary>Signed in, but the token lacks a permission a publish needs.</summary>
    public bool LacksPermissions => IsSignedIn && MissingScopes is { Length: > 0 };

    /// <summary>Plain words: "Signed in as x, expires in 52 min", "Not signed in", "Signed in earlier, sign in again", "App-only: no sign-in needed".</summary>
    public string Text => State switch
    {
        TenantAuthState.NotNeeded => "App-only: no sign-in needed",
        TenantAuthState.SignedOut => "Not signed in",
        TenantAuthState.Expired => $"Signed in as {UserPrincipalName}, but the sign-in ran out: sign in again",
        _ when LacksPermissions => $"Signed in as {UserPrincipalName}, {ExpiryWords(ExpiresOnUtc)}. {PermissionWords(MissingScopes!)}",
        _ => $"Signed in as {UserPrincipalName}, {ExpiryWords(ExpiresOnUtc)}",
    };

    /// <summary>"This tenant has not granted X and Y, so publishing to it will fail until an administrator consents."</summary>
    public static string PermissionWords(IEnumerable<string> missing)
        => $"This tenant has not granted {GraphScopes.Words(missing)}, so publishing to it will fail until an administrator consents.";

    public static string ExpiryWords(DateTime? expiresOnUtc)
    {
        if (expiresOnUtc is null) return "";
        var remaining = expiresOnUtc.Value - SystemClock.UtcNow;
        if (remaining <= TimeSpan.Zero) return "expired";
        return remaining.TotalHours >= 1 ? $"expires in {(int)remaining.TotalHours} h {remaining.Minutes} min" : $"expires in {Math.Max(1, (int)remaining.TotalMinutes)} min";
    }
}

/// <summary>A previously signed-in account in the MSAL cache (the flyout's "switch to" list).</summary>
public sealed record CachedAccountInfo(string Username, string HomeTenantId, string HomeAccountId, object? MsalAccount);

/// <summary>What a sign-in with no tenant pinned found: the tenant the account lives in, its organisation name (null when Graph did not say) and the token.</summary>
public sealed record DiscoveredTenant(string TenantId, string? OrganizationName, MsalTokenResult Token)
{
    public string? UserPrincipalName => Token.UserPrincipalName;
    /// <summary>The organisation name, else the tenant id.</summary>
    public string DisplayName => string.IsNullOrWhiteSpace(OrganizationName) ? TenantId : OrganizationName;
    /// <summary>The tenant as a settings row: Key = tenant id, Name = organisation name, your own account signs in.</summary>
    public TenantConfig ToTenantConfig() => new() { Key = TenantId, Name = DisplayName, AuthFlow = "Interactive" };
}

/// <summary>A device code the technician enters on another device; Done completes when the sign-in finished or failed.</summary>
public sealed class DeviceCodePrompt
{
    public required string UserCode { get; init; }
    public required string VerificationUrl { get; init; }
    public required string Message { get; init; }
    public required string TenantName { get; init; }
    public Task Done => _done.Task;
    private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal void Finish() => _done.TrySetResult();
}

/// <summary>
/// The GUI's view of the technician's sign-in. Faked by the tests; the real
/// one is <see cref="AuthSession"/>.
/// </summary>
public interface IAuthSession
{
    /// <summary>Every known tenant: alwaysblue.json's in file order, then the ones the policies' bundles carry.</summary>
    IReadOnlyList<TenantConfig> Tenants { get; }

    /// <summary>False when the GUI runs without MSAL (the tests): every sign-in refuses, every status is Not signed in.</summary>
    bool IsAvailable { get; }

    /// <summary>Where the MSAL token cache is (Settings shows it).</summary>
    string CachePath { get; }

    TenantAuthStatus Status(TenantConfig tenant);
    IReadOnlyList<TenantAuthStatus> AllStatuses();

    /// <summary>Raised (on any thread) when any tenant's status changed.</summary>
    event Action? StatusChanged;

    /// <summary>Raised (on any thread) when a device-code sign-in needs the technician to enter a code.</summary>
    event Action<DeviceCodePrompt>? DeviceCodeRequested;

    /// <summary>A valid token for the tenant without any prompt: the one held, renewed silently when less than 5 minutes remain. Null when a sign-in is needed.</summary>
    Task<MsalTokenResult?> TryGetTokenAsync(TenantConfig tenant, CancellationToken ct = default);

    /// <summary>Signs in to the tenant with its flow. <paramref name="interactive"/> true always shows the account picker (sign in with a different account); false tries silently first.</summary>
    Task<MsalTokenResult> SignInAsync(TenantConfig tenant, bool interactive, CancellationToken ct = default);

    /// <summary>
    /// Signs in with no tenant pinned, Wrapp's account sign-in: <paramref name="settingsFrom"/> (the first
    /// configured tenant, or null) only supplies the client id, the flow and which cached account to try
    /// first; whatever tenant the account lands in is the result, named through Graph. <paramref name="interactive"/>
    /// true always shows the account picker; false tries silently first. The token is kept under the
    /// tenant id, so a known tenant reads signed in at once and one added from this sign-in is signed in
    /// the moment it is in the settings.
    /// </summary>
    Task<DiscoveredTenant> SignInDiscoverAsync(TenantConfig? settingsFrom = null, bool interactive = true, CancellationToken ct = default);

    /// <summary>Drops the tenant's token and refresh handle; the account stays in the cache for a quick re-sign-in.</summary>
    Task SignOutAsync(TenantConfig tenant);

    Task<IReadOnlyList<CachedAccountInfo>> CachedAccountsAsync();

    /// <summary>
    /// Signs in as this cached account (silently when its token allows, else with a prompt for that account)
    /// with no tenant pinned: the account's own tenant is the result, as <see cref="SignInDiscoverAsync"/>.
    /// </summary>
    Task<DiscoveredTenant> SwitchAccountAsync(CachedAccountInfo account, TenantConfig? settingsFrom = null);

    /// <summary>Removes the account from the MSAL cache and drops every tenant token it provided.</summary>
    Task ForgetAccountAsync(CachedAccountInfo account);
}

public sealed class AuthSession : IAuthSession, IDisposable
{
    /// <summary>A token with less than this left is renewed before it is handed out.</summary>
    public static readonly TimeSpan RenewBefore = TimeSpan.FromMinutes(5);

    private sealed class Entry
    {
        public MsalTokenResult? Token;
        public IAccount? Account;
        public Guid? RefreshHandle;
        public bool Expired;
    }

    private readonly AlwaysBlueConfig _config;
    private Func<IReadOnlyList<TenantConfig>> _tenants;
    private readonly Lazy<MsalAuthService>? _msal;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private readonly SemaphoreSlim _acquireLock = new(1, 1);
    private bool _disposed;

    public event Action? StatusChanged;
    public event Action<DeviceCodePrompt>? DeviceCodeRequested;

    /// <summary>The real thing: MSAL is created on the first sign-in or silent check, never at startup.</summary>
    public AuthSession(AlwaysBlueConfig config, Func<IntPtr>? parentWindow)
    {
        _config = config;
        _tenants = () => config.Tenants;
        _msal = new Lazy<MsalAuthService>(() =>
        {
            var m = new MsalAuthService();
            if (parentWindow is not null) m.SetParentWindowFunc(parentWindow);
            m.DeviceCodeReceived += OnDeviceCode;
            m.StatusChanged += s => AppLogger.Info($"[MSAL] {s}");
            return m;
        }, LazyThreadSafetyMode.ExecutionAndPublication);
        MsalRefreshRegistry.Refreshed += OnRefreshedByRun;
        _signInHook = OnSignInRequiredByRun;
        MsalRefreshRegistry.SignInRequired = _signInHook;
    }

    private readonly Func<Guid, string?, Task<MsalTokenResult?>>? _signInHook;

    private AuthSession(AlwaysBlueConfig config)
    {
        _config = config;
        _tenants = () => config.Tenants;
        _msal = null;
    }

    /// <summary>A session that never touches MSAL (the GUI tests, a machine where sign-in is not wanted): statuses only.</summary>
    public static AuthSession Offline(AlwaysBlueConfig config) => new(config);

    /// <summary>
    /// Where the tenant list comes from: alwaysblue.json's alone until the composition root points this
    /// at the known environment (config plus bundle tenants). Call <see cref="NotifyTenantsChanged"/>
    /// after the provider's answer changed so the flyout and the editors re-list.
    /// </summary>
    public void UseTenants(Func<IReadOnlyList<TenantConfig>> provider)
    {
        _tenants = provider;
        StatusChanged?.Invoke();
    }

    /// <summary>The tenant list behind the provider changed (a save, a refreshed environment): every listener re-reads it.</summary>
    public void NotifyTenantsChanged() => StatusChanged?.Invoke();

    public IReadOnlyList<TenantConfig> Tenants
    {
        get
        {
            try { return _tenants() ?? _config.Tenants; }
            catch (Exception ex) { AppLogger.Warn($"[MSAL] tenant list unavailable ({ex.Message}); using alwaysblue.json's"); return _config.Tenants; }
        }
    }
    public bool IsAvailable => _msal is not null;
    public string CachePath => PlatformConfig.MsalCachePath;

    private static AuthFlow FlowOf(TenantConfig t) => AuthFlows.Parse(t.AuthFlow);

    public TenantAuthStatus Status(TenantConfig tenant)
    {
        var flow = FlowOf(tenant);
        if (!AuthFlows.NeedsSignIn(flow)) return new TenantAuthStatus(tenant, flow, TenantAuthState.NotNeeded, null, null);
        lock (_gate)
        {
            if (!_entries.TryGetValue(tenant.Key, out var e) || e.Token is null)
                return new TenantAuthStatus(tenant, flow, e?.Expired == true ? TenantAuthState.Expired : TenantAuthState.SignedOut, e?.Account?.Username, null);
            var state = e.Token.ExpiresOnUtc <= SystemClock.UtcNow ? TenantAuthState.Expired : TenantAuthState.SignedIn;
            // Entra puts every scope the tenant consented to for this client into the token, so the token says what a publish can do.
            var missing = e.Token.Scopes.Length == 0 ? null : GraphScopes.Missing(e.Token.Scopes, GraphScopes.For(tenant));
            return new TenantAuthStatus(tenant, flow, state, e.Token.UserPrincipalName, e.Token.ExpiresOnUtc, missing);
        }
    }

    public IReadOnlyList<TenantAuthStatus> AllStatuses() => Tenants.Select(Status).ToList();

    // -----------------------------------------------------------------------
    // The token map AlwaysBlue.Core asks for before every PowerShell call
    // -----------------------------------------------------------------------

    /// <summary>
    /// Fresh PSObjects for every known Interactive / DeviceCode tenant (alwaysblue.json's and the
    /// bundles') whose token is still valid, each with its registered refresh handle. Null when none:
    /// the call then signs in on its own (app-only tenants always do).
    /// </summary>
    public IReadOnlyList<PSObject>? BuildTokenMap()
    {
        var now = SystemClock.UtcNow;
        List<PSObject>? map = null;
        var tenants = Tenants;
        lock (_gate)
        {
            foreach (var t in tenants)
            {
                if (!AuthFlows.NeedsSignIn(FlowOf(t))) continue;
                if (!_entries.TryGetValue(t.Key, out var e) || e.Token is null || e.Token.ExpiresOnUtc <= now) continue;
                (map ??= new()).Add(PowerShellTokenBridge.BuildTokenMapEntry(e.Token, e.RefreshHandle));
            }
        }
        return map;
    }

    // -----------------------------------------------------------------------
    // Sign-in, silent, sign-out
    // -----------------------------------------------------------------------

    public async Task<MsalTokenResult?> TryGetTokenAsync(TenantConfig tenant, CancellationToken ct = default)
    {
        if (_msal is null || !AuthFlows.NeedsSignIn(FlowOf(tenant))) return null;
        lock (_gate)
        {
            if (_entries.TryGetValue(tenant.Key, out var held) && held.Token is not null && held.Token.ExpiresOnUtc - SystemClock.UtcNow > RenewBefore)
                return held.Token;
        }

        await _acquireLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var msal = _msal.Value;
            var scopes = GraphScopes.For(tenant);
            await msal.InitializeAsync(tenant.Key, tenant.ClientId, FlowOf(tenant), IntPtr.Zero, TenantBinding.Pinned, scopes).ConfigureAwait(false);
            var outcome = await msal.TryAcquireTokenSilentForTenantDetailedAsync(tenant.Key, false, ct, scopes).ConfigureAwait(false);
            if (outcome.Token is not null)
            {
                await StoreAsync(tenant, outcome.Token, outcome.Account).ConfigureAwait(false);
                return outcome.Token;
            }
            MarkExpired(tenant, outcome.Outcome == SilentAttemptOutcome.UiRequired);
            return null;
        }
        finally { _acquireLock.Release(); }
    }

    public async Task<MsalTokenResult> SignInAsync(TenantConfig tenant, bool interactive, CancellationToken ct = default)
    {
        if (_msal is null) throw new InvalidOperationException("Sign-in is not available in this session.");
        if (!AuthFlows.NeedsSignIn(FlowOf(tenant))) throw new InvalidOperationException($"{tenant.Name}: {AuthFlows.Friendly(FlowOf(tenant))}; the GUI does not sign in for it.");
        await _acquireLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var msal = _msal.Value;
            await msal.InitializeAsync(tenant.Key, tenant.ClientId, FlowOf(tenant), IntPtr.Zero, TenantBinding.Pinned, GraphScopes.For(tenant)).ConfigureAwait(false);
            AppLogger.Info($"[MSAL] Sign in to {Describe(tenant)} ({AuthFlows.Friendly(FlowOf(tenant))}{(interactive ? ", account picker" : "")}, pinned)");
            var token = interactive && FlowOf(tenant) == AuthFlow.Interactive
                ? await msal.AcquireInteractiveForceAsync().ConfigureAwait(false)
                : await msal.AcquireTokenAsync().ConfigureAwait(false);
            var account = await msal.GetAccountForTenantAsync(tenant.Key).ConfigureAwait(false);
            await StoreAsync(tenant, token, account).ConfigureAwait(false);
            AppLogger.Info($"[MSAL] Signed in to {Describe(tenant)} as {token.UserPrincipalName} (expires {token.ExpiresOnUtc:HH:mm:ss} UTC)");
            return token;
        }
        finally { _acquireLock.Release(); }
    }

    public async Task<DiscoveredTenant> SignInDiscoverAsync(TenantConfig? settingsFrom = null, bool interactive = true, CancellationToken ct = default)
    {
        if (_msal is null) throw new InvalidOperationException("Sign-in is not available in this session.");
        // The settings' flow only when the GUI signs in for it; an app-only first tenant lends nothing but its client id.
        var flow = settingsFrom is not null && AuthFlows.NeedsSignIn(FlowOf(settingsFrom)) ? FlowOf(settingsFrom) : AuthFlow.Interactive;
        await _acquireLock.WaitAsync(ct).ConfigureAwait(false);
        MsalTokenResult token;
        try
        {
            var msal = _msal.Value;
            // Not pinned: the /organizations authority answers from whatever tenant the chosen account lives in.
            // The tenant id given here only says which cached account to try first.
            await msal.InitializeAsync(settingsFrom?.Key ?? string.Empty, settingsFrom?.ClientId, flow, IntPtr.Zero, TenantBinding.Discover, GraphScopes.Publish).ConfigureAwait(false);
            AppLogger.Info($"[MSAL] Sign in with no tenant pinned ({AuthFlows.Friendly(flow)}{(interactive ? ", account picker" : "")}{(settingsFrom is null ? "" : $"; client settings from {Describe(settingsFrom)}")})");
            token = interactive && flow == AuthFlow.Interactive
                ? await msal.AcquireInteractiveForceAsync().ConfigureAwait(false)
                : await msal.AcquireTokenAsync().ConfigureAwait(false);
        }
        finally { _acquireLock.Release(); }
        return await AdoptDiscoveredAsync(token).ConfigureAwait(false);
    }

    /// <summary>A token from an unpinned sign-in: the tenant it is for is named through Graph and the token kept under that tenant.</summary>
    private async Task<DiscoveredTenant> AdoptDiscoveredAsync(MsalTokenResult token)
    {
        if (string.IsNullOrWhiteSpace(token.TenantId)) throw new InvalidOperationException("The sign-in did not say which tenant the account belongs to.");
        var account = await _msal!.Value.GetAccountForTenantAsync(token.TenantId).ConfigureAwait(false);
        var known = Tenants.FirstOrDefault(t => string.Equals(t.Key, token.TenantId, StringComparison.OrdinalIgnoreCase));
        var name = known is { Name.Length: > 0 } && known.Name != known.Key
            ? known.Name
            : await MsalAuthService.ResolveOrganizationNameAsync(token.AccessToken).ConfigureAwait(false);
        // Kept under the tenant id: a known tenant reads signed in at once, and a tenant added from this
        // sign-in is signed in the moment it is in the settings.
        await StoreAsync(known ?? new TenantConfig { Key = token.TenantId, Name = name ?? token.TenantId, AuthFlow = "Interactive" }, token, account).ConfigureAwait(false);
        AppLogger.Info($"[MSAL] Signed in to {name ?? "(unnamed)"} ({token.TenantId}) as {token.UserPrincipalName}{(known is null ? "; the tenant is not in the settings" : "")}");
        return new DiscoveredTenant(token.TenantId, name, token);
    }

    public async Task SignOutAsync(TenantConfig tenant)
    {
        Guid? handle;
        lock (_gate)
        {
            if (!_entries.Remove(tenant.Key, out var e)) return;
            handle = e.RefreshHandle;
        }
        if (handle is { } h) MsalRefreshRegistry.Unregister(h);
        AppLogger.Info($"[MSAL] Signed out of {Describe(tenant)} (the account stays cached)");
        StatusChanged?.Invoke();
        await Task.CompletedTask;
    }

    public async Task<IReadOnlyList<CachedAccountInfo>> CachedAccountsAsync()
    {
        if (_msal is null) return Array.Empty<CachedAccountInfo>();
        var accounts = await _msal.Value.GetCachedAccountsAsync().ConfigureAwait(false);
        return accounts.Select(a => new CachedAccountInfo(a.Username, a.HomeAccountId?.TenantId ?? "", a.HomeAccountId?.Identifier ?? "", a)).ToList();
    }

    public async Task<DiscoveredTenant> SwitchAccountAsync(CachedAccountInfo account, TenantConfig? settingsFrom = null)
    {
        if (_msal is null) throw new InvalidOperationException("Sign-in is not available in this session.");
        if (account.MsalAccount is not IAccount msalAccount) throw new ArgumentException("Not an MSAL account.", nameof(account));
        await _acquireLock.WaitAsync().ConfigureAwait(false);
        MsalTokenResult token;
        try
        {
            var msal = _msal.Value;
            // Not pinned: the account's own tenant answers, whatever the settings list first.
            await msal.InitializeAsync(account.HomeTenantId, settingsFrom?.ClientId, AuthFlow.Interactive, IntPtr.Zero, TenantBinding.Discover, GraphScopes.Publish).ConfigureAwait(false);
            AppLogger.Info($"[MSAL] Switch to the cached account {account.Username}");
            token = await msal.AcquireTokenForAccountAsync(msalAccount).ConfigureAwait(false);
        }
        finally { _acquireLock.Release(); }
        return await AdoptDiscoveredAsync(token).ConfigureAwait(false);
    }

    public async Task ForgetAccountAsync(CachedAccountInfo account)
    {
        if (_msal is null || account.MsalAccount is not IAccount msalAccount) return;
        await _msal.Value.ForgetAccountAsync(msalAccount).ConfigureAwait(false);
        var dropped = new List<Guid>();
        lock (_gate)
        {
            foreach (var (key, e) in _entries.ToList())
            {
                if (!string.Equals(e.Account?.HomeAccountId?.Identifier, account.HomeAccountId, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(e.Token?.UserPrincipalName, account.Username, StringComparison.OrdinalIgnoreCase)) continue;
                if (e.RefreshHandle is { } h) dropped.Add(h);
                _entries.Remove(key);
            }
        }
        foreach (var h in dropped) MsalRefreshRegistry.Unregister(h);
        AppLogger.Info($"[MSAL] Forgot the cached account {account.Username}");
        StatusChanged?.Invoke();
    }

    // -----------------------------------------------------------------------
    // Internals
    // -----------------------------------------------------------------------

    /// <summary>
    /// Keeps the token and the tenant's one refresh handle: an existing handle is updated in place (a
    /// run that holds it in $Global:WrappMsalRefreshHandle keeps refreshing through it), a first
    /// sign-in registers one.
    /// </summary>
    private async Task StoreAsync(TenantConfig tenant, MsalTokenResult token, IAccount? account)
    {
        var app = await _msal!.Value.GetPublicClientAppAsync().ConfigureAwait(false);
        account ??= await _msal.Value.GetAccountForTenantAsync(tenant.Key).ConfigureAwait(false);
        var scopes = GraphScopes.For(tenant);
        Guid? existing;
        lock (_gate) existing = _entries.TryGetValue(tenant.Key, out var held) ? held.RefreshHandle : null;
        var handle = existing is { } h && MsalRefreshRegistry.Update(h, app, account, scopes, tenant.Key)
            ? h
            : MsalRefreshRegistry.Register(app, account, scopes, tenant.Key);
        Guid? old = null;
        lock (_gate)
        {
            if (!_entries.TryGetValue(tenant.Key, out var e)) _entries[tenant.Key] = e = new Entry();
            if (e.RefreshHandle != handle) old = e.RefreshHandle;
            e.Token = token; e.Account = account; e.RefreshHandle = handle; e.Expired = false;
        }
        if (old is { } o) MsalRefreshRegistry.Unregister(o);
        StatusChanged?.Invoke();
    }

    /// <summary>
    /// A run's silent refresh through <paramref name="handle"/> needs the technician: sign in to that
    /// tenant again, pinned (silently when another cached account allows it, else with the prompt), and
    /// hand the fresh token back. Null when the tenant is unknown here or the prompt was cancelled.
    /// </summary>
    private async Task<MsalTokenResult?> OnSignInRequiredByRun(Guid handle, string? tenantId)
    {
        string? key;
        lock (_gate) key = _entries.FirstOrDefault(kv => kv.Value.RefreshHandle == handle).Key;
        key ??= tenantId;
        var tenant = Tenants.FirstOrDefault(t => string.Equals(t.Key, key, StringComparison.OrdinalIgnoreCase));
        if (tenant is null || !AuthFlows.NeedsSignIn(FlowOf(tenant))) return null;
        try
        {
            AppLogger.Info($"[MSAL] {Describe(tenant)}: the run's token ran out and cannot be renewed silently; signing in again");
            SignInNeededMidRun?.Invoke(tenant);
            // Started on the dispatcher, as the account button's sign-ins are: the account dialog is parented to the
            // main window, which only the UI thread may ask for. The cmdlet's thread waits for the result.
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.CheckAccess())
                return await SignInAsync(tenant, interactive: false).ConfigureAwait(false);
            var started = await dispatcher.InvokeAsync(() => SignInAsync(tenant, interactive: false));
            return await started.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            AppLogger.Warn($"[MSAL] {Describe(tenant)}: the mid-run sign-in was cancelled");
            return null;
        }
    }

    /// <summary>Raised (on the run's thread) just before a mid-run sign-in prompt, so the tray can say why a dialog appeared.</summary>
    public event Action<TenantConfig>? SignInNeededMidRun;

    private void MarkExpired(TenantConfig tenant, bool uiRequired)
    {
        var changed = false;
        lock (_gate)
        {
            if (_entries.TryGetValue(tenant.Key, out var e) && e.Token is not null && (uiRequired || e.Token.ExpiresOnUtc <= SystemClock.UtcNow))
            {
                e.Token = null; e.Expired = true; changed = true;
                if (e.RefreshHandle is { } h) { MsalRefreshRegistry.Unregister(h); e.RefreshHandle = null; }
            }
        }
        if (changed)
        {
            AppLogger.Info($"[MSAL] {Describe(tenant)}: the sign-in ran out and could not be renewed silently");
            StatusChanged?.Invoke();
        }
    }

    /// <summary>The run refreshed a token through its handle: our copy follows, so the next map entry carries the fresh one.</summary>
    private void OnRefreshedByRun(Guid handle, AuthenticationResult result)
    {
        var changed = false;
        lock (_gate)
        {
            foreach (var e in _entries.Values)
            {
                if (e.RefreshHandle != handle || e.Token is null) continue;
                e.Token = e.Token with { AccessToken = result.AccessToken, ExpiresOnUtc = result.ExpiresOn.UtcDateTime, Scopes = result.Scopes?.ToArray() ?? e.Token.Scopes };
                changed = true;
            }
        }
        if (changed) StatusChanged?.Invoke();
    }

    private Task OnDeviceCode(DeviceCodeResult code)
    {
        var tenant = Tenants.FirstOrDefault(t => string.Equals(t.Key, _msal?.Value.CurrentTenantId, StringComparison.OrdinalIgnoreCase));
        var prompt = new DeviceCodePrompt
        {
            UserCode = code.UserCode, VerificationUrl = code.VerificationUrl, Message = code.Message,
            TenantName = tenant is null ? "" : (string.IsNullOrWhiteSpace(tenant.Name) ? tenant.Key : tenant.Name),
        };
        _pendingDeviceCode = prompt;
        AppLogger.Info($"[MSAL] Device code requested: {code.Message}");
        DeviceCodeRequested?.Invoke(prompt);
        // The flow polls until the code is entered; the prompt is finished when the acquisition returns (see StoreAsync callers).
        _ = FinishDeviceCodeWhenTokenArrivesAsync(prompt);
        return Task.CompletedTask;
    }

    private DeviceCodePrompt? _pendingDeviceCode;

    private async Task FinishDeviceCodeWhenTokenArrivesAsync(DeviceCodePrompt prompt)
    {
        // Device codes live 15 minutes; the acquire lock is held for the whole flow, so waiting for it means the flow ended.
        var deadline = SystemClock.UtcNow.AddMinutes(16);
        while (SystemClock.UtcNow < deadline && ReferenceEquals(_pendingDeviceCode, prompt))
        {
            if (await _acquireLock.WaitAsync(500).ConfigureAwait(false)) { _acquireLock.Release(); break; }
        }
        if (ReferenceEquals(_pendingDeviceCode, prompt)) _pendingDeviceCode = null;
        prompt.Finish();
    }

    private static string Describe(TenantConfig t) => string.IsNullOrWhiteSpace(t.Name) ? t.Key : $"{t.Name} ({t.Key})";

    /// <summary>App exit: every refresh handle is released; the cache file keeps the accounts.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        MsalRefreshRegistry.Refreshed -= OnRefreshedByRun;
        if (_signInHook is not null && ReferenceEquals(MsalRefreshRegistry.SignInRequired, _signInHook)) MsalRefreshRegistry.SignInRequired = null;
        lock (_gate)
        {
            foreach (var e in _entries.Values) if (e.RefreshHandle is { } h) MsalRefreshRegistry.Unregister(h);
            _entries.Clear();
        }
        if (_msal is { IsValueCreated: true }) _msal.Value.Dispose();
        _acquireLock.Dispose();
    }
}
