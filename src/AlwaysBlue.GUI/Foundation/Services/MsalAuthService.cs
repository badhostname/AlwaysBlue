// Ported from Wrapp: src/Wrapp.GUI/Services/MsalAuthService.cs - keep near-verbatim; port fixes by diff.
// AlwaysBlue: the confidential-client parts (ClientSecret / ClientCert,
// SecretProtection) are dropped - app-only tenants are handled on the
// PowerShell side - and the organisation-name lookup goes with them. What
// stays: the WAM broker with the browser fallback, device code, silent per
// tenant with the 10 s ceiling, the DPAPI file cache, the parent-window
// resolver, sign-out / forget / cached accounts.
using System.IO;
using AlwaysBlue.Models;
using Microsoft.Identity.Client;

namespace AlwaysBlue.Services;

/// <summary>
/// MSAL.NET authentication service for the technician's sign-in: Interactive
/// (WAM broker with system browser fallback) and DeviceCode. Manages the
/// token cache (DPAPI-encrypted) and silent refresh.
/// </summary>
public sealed partial class MsalAuthService : IDisposable
{
    // Microsoft Graph PowerShell well-known client ID (works without app registration)
    public const string WellKnownClientId = "14d82eec-204b-4c2f-b7e8-296a70dab67e";

    /// <summary>
    /// Delegated permission scopes requested for Graph API access. AlwaysBlue: the mobile-apps set
    /// (<see cref="GraphScopes.Publish"/>), not Wrapp's four ReadWrite scopes; a tenant with scope tags
    /// asks for the RBAC read scope too (<see cref="GraphScopes.For"/>, passed to <see cref="InitializeAsync"/>).
    /// offline_access is NOT listed -- MSAL adds it automatically.
    /// </summary>
    public static readonly string[] DelegatedScopes = GraphScopes.Publish;

    /// <summary>The scopes the current tenant's requests ask for (<see cref="InitializeAsync"/>).</summary>
    private string[] _scopes = DelegatedScopes;

    // Prevents overlapping interactive WAM requests (WAM crashes if two run concurrently)
    private readonly SemaphoreSlim _interactiveLock = new(1, 1);

    // Serializes MSAL client initialization to prevent race conditions
    private readonly SemaphoreSlim _initLock = new(1, 1);

    // Current configuration
    private string _tenantId = string.Empty;
    /// <summary>Whether requests are scoped to <see cref="_tenantId"/> (Pinned) or discover the tenant from the token (Discover).</summary>
    private TenantBinding _binding = TenantBinding.Discover;
    private string _clientId = string.Empty;
    private AuthFlow _authFlow = AuthFlow.Interactive;
    private IntPtr _parentWindow;
    private Func<IntPtr>? _parentWindowFunc;
    private bool _initialized;

    // MSAL client instances (recreated when the client id / flow changes)
    private IPublicClientApplication? _publicApp;
    private IPublicClientApplication? _browserFallbackApp;

    // DPAPI-encrypted file cache (same pattern as IntuneManagement TokenCacheHelperEx).
    // Raw BeforeAccess/AfterAccess hooks ensure the full token cache -- including
    // refresh tokens from WAM broker -- is persisted to disk and recovered on restart.
    private static readonly string CacheFilePath = PlatformConfig.MsalCachePath;
    private static readonly object CacheLock = new();

    /// <summary>
    /// Fired when the auth status changes (e.g. "Waiting for sign-in...", "Token acquired").
    /// </summary>
    public event Action<string>? StatusChanged;

    /// <summary>
    /// Fired after every successful token acquisition (interactive, silent, refresh).
    /// </summary>
    public event Action<MsalTokenResult>? TokenAcquired;

    /// <summary>
    /// Fired when device code flow needs the user to visit a URL and enter a code.
    /// The callback receives the DeviceCodeResult with UserCode and VerificationUrl.
    /// </summary>
    public event Func<DeviceCodeResult, Task>? DeviceCodeReceived;

    /// <summary>
    /// Sets a callback that resolves the parent window handle on demand.
    /// WAM uses this to parent its auth dialog. Call once at startup before
    /// any token acquisition. The callback is invoked each time WAM needs
    /// the handle, so it always gets the current main window.
    /// </summary>
    public void SetParentWindowFunc(Func<IntPtr> getParentWindow)
    {
        _parentWindowFunc = getParentWindow;
        // Force the public client to be rebuilt on next use so the new
        // window handle resolver is baked into the PCA builder.
        _publicApp = null;
    }

    /// <summary>
    /// Configures the service for a specific tenant and auth flow.
    /// Call this before AcquireTokenAsync when the tenant selection changes.
    /// When tenantId is empty, uses the /organizations authority (multi-tenant)
    /// and discovers the actual tenant ID from the auth result.
    /// </summary>
    public async Task InitializeAsync(
        string tenantId,
        string? clientId,
        AuthFlow authFlow,
        IntPtr parentWindow,
        TenantBinding binding = TenantBinding.Discover,
        string[]? scopes = null)
    {
        _binding = binding;
        _scopes = scopes is { Length: > 0 } ? scopes : DelegatedScopes;
        // Only rebuild if parameters that affect PCA construction changed.
        // tenantId is NOT included because the PCA uses AzureAdMultipleOrgs
        // (organizations authority) -- tenant switching just changes which
        // cached account is matched, not the PCA itself. Rebuilding the PCA
        // on tenant change destroys the WAM broker association and loses
        // cached tokens.
        var effectiveClientId = string.IsNullOrWhiteSpace(clientId) ? WellKnownClientId : clientId.Trim();
        bool changed = effectiveClientId != _clientId || authFlow != _authFlow;

        _tenantId = tenantId;
        _clientId = effectiveClientId;
        _authFlow = authFlow;
        _parentWindow = parentWindow;
        _initialized = true;

        if (changed)
        {
            _publicApp = null;
            _browserFallbackApp = null;
        }

        await EnsurePublicClientAsync();
    }

    /// <summary>
    /// Acquires a token: silent (cached) first, then the tenant's flow
    /// (WAM / browser, or device code).
    /// </summary>
    /// <param name="forceRefresh">
    /// When true, bypasses the in-memory token cache and forces MSAL to use
    /// the refresh token to get a new access token from AAD.
    /// </param>
    public async Task<MsalTokenResult> AcquireTokenAsync(bool forceRefresh = false)
    {
        return _authFlow switch
        {
            AuthFlow.Interactive => await AcquireInteractiveAsync(forceRefresh),
            AuthFlow.DeviceCode  => await AcquireDeviceCodeAsync(forceRefresh),
            _ => throw new InvalidOperationException($"{_authFlow} is an app-only flow: the GUI does not sign in for it."),
        };
    }

    /// <summary>
    /// Signs out by clearing all cached accounts for the current public client.
    /// </summary>
    public async Task SignOutAsync()
    {
        if (_publicApp is null) return;
        var accounts = (await _publicApp.GetAccountsAsync()).ToList();
        foreach (var account in accounts)
            await _publicApp.RemoveAsync(account);

        // Also clear fallback app if it was used
        if (_browserFallbackApp is not null)
        {
            var fallbackAccounts = (await _browserFallbackApp.GetAccountsAsync()).ToList();
            foreach (var account in fallbackAccounts)
                await _browserFallbackApp.RemoveAsync(account);
        }

        StatusChanged?.Invoke("Signed out");
    }

    /// <summary>
    /// Removes a single account from the MSAL token cache without affecting
    /// other cached accounts. Used by the "Forget" button in the account flyout.
    /// </summary>
    public async Task ForgetAccountAsync(IAccount account)
    {
        var app = await EnsurePublicClientAsync();
        var match = (await app.GetAccountsAsync())
            .FirstOrDefault(a => a.HomeAccountId?.Identifier == account.HomeAccountId?.Identifier);
        if (match is not null)
            await app.RemoveAsync(match);

        if (_browserFallbackApp is not null)
        {
            var fallback = (await _browserFallbackApp.GetAccountsAsync())
                .FirstOrDefault(a => a.HomeAccountId?.Identifier == account.HomeAccountId?.Identifier);
            if (fallback is not null)
                await _browserFallbackApp.RemoveAsync(fallback);
        }
    }

    /// <summary>
    /// Hard ceiling on any silent acquisition. Wrapp's field logs caught a
    /// silent call parked for ~20 hours across a sleep window - MSAL's HTTP
    /// layer has no default timeout, so we impose one. Silent means
    /// non-interactive: nothing legitimate takes longer than this.
    /// </summary>
    private static readonly TimeSpan SilentCallTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Attempts to acquire a token silently for a specific tenant ID by
    /// finding a matching cached account. Never shows UI.
    /// <para>Returns the token plus the <see cref="SilentAttemptOutcome"/>
    /// classification. "No cached account" classifies as
    /// <see cref="SilentAttemptOutcome.UiRequired"/> - silent cannot succeed
    /// until someone signs in.</para>
    /// <para>The acquisition body runs on a worker thread: its synchronous
    /// stretches (DPAPI cache decrypt + cross-process mutex in the cache
    /// callbacks, broker interop) must never run on the dispatcher.</para>
    /// </summary>
    public async Task<SilentTokenOutcome> TryAcquireTokenSilentForTenantDetailedAsync(
        string tenantId, bool forceRefresh = false, CancellationToken cancellationToken = default, string[]? scopes = null)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
            return new SilentTokenOutcome(null, SilentAttemptOutcome.UiRequired, null);
        var wanted = scopes is { Length: > 0 } ? scopes : _scopes;

        using var op = OperationScope.Begin("MsalAuth.TryAcquireTokenSilentForTenant");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(SilentCallTimeout);
        try
        {
            var result = await Task.Run(async () =>
            {
                var app = await EnsurePublicClientAsync();
                var accounts = (await app.GetAccountsAsync()).ToList();

                var account = FindAccountForTenant(accounts, tenantId);
                if (account is null) return (AuthenticationResult?)null;

                return await app.AcquireTokenSilent(wanted, account)
                    .WithTenantId(tenantId)
                    .WithForceRefresh(forceRefresh)
                    .ExecuteAsync(timeout.Token);
            }, timeout.Token);

            if (result is null)
            {
                op.Complete($"no cached account for tenant={tenantId}");
                return new SilentTokenOutcome(null, SilentAttemptOutcome.UiRequired, null);
            }

            op.Complete($"tenant={tenantId}");
            // The token for THIS tenant, not the configured one: this path
            // serves any tenant without re-initialising.
            return new SilentTokenOutcome(ToResult(result, tenantId), SilentAttemptOutcome.Success, result.Account);
        }
        catch (MsalUiRequiredException)
        {
            // Expected; caller falls back to interactive. Not an error.
            op.Complete($"ui-required for tenant={tenantId}");
            return new SilentTokenOutcome(null, SilentAttemptOutcome.UiRequired, null);
        }
        catch (TenantMismatchException ex)
        {
            op.Complete($"tenant mismatch: {ex.Message}");
            return new SilentTokenOutcome(null, SilentAttemptOutcome.UiRequired, null);
        }
        catch (OperationCanceledException)
        {
            op.Complete($"timed out after {SilentCallTimeout.TotalSeconds:0}s for tenant={tenantId}");
            return new SilentTokenOutcome(null, SilentAttemptOutcome.Transient, null);
        }
        catch (Exception ex)
        {
            op.Fail(ex, $"tenant={tenantId}");
            return new SilentTokenOutcome(null, SilentAttemptOutcome.Transient, null);
        }
    }

    /// <summary>Token-only convenience over the detailed variant.</summary>
    public async Task<MsalTokenResult?> TryAcquireTokenSilentForTenantAsync(
        string tenantId, CancellationToken cancellationToken = default)
        => (await TryAcquireTokenSilentForTenantDetailedAsync(tenantId, false, cancellationToken)).Token;

    /// <summary>
    /// Returns all cached MSAL accounts. Used by the account flyout to list
    /// previously signed-in users for account switching.
    /// </summary>
    public async Task<IReadOnlyList<IAccount>> GetCachedAccountsAsync()
    {
        // Build the public client (with token cache) if needed so we can
        // enumerate cached accounts even before full initialization.
        var app = await EnsurePublicClientAsync();
        return (await app.GetAccountsAsync()).ToList();
    }

    /// <summary>
    /// The IPublicClientApplication the refresh registry hands the
    /// Invoke-WrappTokenRefresh cmdlet. The app object holds the MSAL token
    /// cache and can perform AcquireTokenSilent.
    /// </summary>
    public async Task<IPublicClientApplication> GetPublicClientAppAsync()
        => await EnsurePublicClientAsync();

    /// <summary>
    /// Returns the IAccount for the most recently authenticated user in the given tenant.
    /// </summary>
    public async Task<IAccount?> GetAccountForTenantAsync(string tenantId)
    {
        var app = await EnsurePublicClientAsync();
        var accounts = await app.GetAccountsAsync();
        return FindAccountForTenant(accounts, tenantId);
    }

    /// <summary>
    /// The cached account for a tenant: the one whose home tenant it is, else
    /// (a guest) the one that holds a tenant profile for it, else none.
    /// </summary>
    private static IAccount? FindAccountForTenant(IEnumerable<IAccount> accounts, string tenantId)
    {
        var list = accounts.ToList();
        return list.FirstOrDefault(a => string.Equals(a.HomeAccountId?.TenantId, tenantId, StringComparison.OrdinalIgnoreCase))
            ?? list.FirstOrDefault(a => a.GetTenantProfiles()?.Any(p => string.Equals(p.TenantId, tenantId, StringComparison.OrdinalIgnoreCase)) == true);
    }

    /// <summary>
    /// Acquires a token silently for a specific cached account (account switching).
    /// Falls back to interactive if the silent call fails.
    /// </summary>
    public async Task<MsalTokenResult> AcquireTokenForAccountAsync(IAccount account)
    {
        var app = await EnsurePublicClientAsync();
        AuthenticationResult result;
        try
        {
            StatusChanged?.Invoke("Switching account...");
            result = await ForConfiguredTenant(app.AcquireTokenSilent(_scopes, account))
                .ExecuteAsync();
        }
        catch (MsalUiRequiredException)
        {
            StatusChanged?.Invoke("Re-authentication required...");
            result = await ExecuteInteractiveAsync(account, Prompt.NoPrompt);
        }

        StatusChanged?.Invoke($"Authenticated as {result.Account?.Username ?? "unknown"}");
        return ToResult(result);
    }

    /// <summary>Current tenant ID. May be updated after auth if /organizations was used.</summary>
    public string CurrentTenantId => _tenantId;

    /// <summary>Current auth flow. Exposed for UI display.</summary>
    public AuthFlow CurrentAuthFlow => _authFlow;

    /// <summary>True when the service has been initialized (even without a specific tenant).</summary>
    public bool IsInitialized => _initialized;

    public void Dispose()
    {
        // MSAL client instances don't implement IDisposable, but we
        // null them out to release references to the token cache.
        _publicApp = null;
        _browserFallbackApp = null;
        _initLock.Dispose();
    }
}

/// <summary>How a silent token attempt for a tenant ended (Wrapp's SilentAuthGate vocabulary).</summary>
public enum SilentAttemptOutcome
{
    /// <summary>A token was acquired.</summary>
    Success,
    /// <summary>MSAL needs interactive sign-in (or has no cached account) -
    /// retrying silently is pointless until the user signs in.</summary>
    UiRequired,
    /// <summary>Network / timeout / unexpected failure - retrying later may
    /// succeed on its own.</summary>
    Transient,
}

/// <summary>A silent attempt's token (null unless Success), its classification, and the account it came from.</summary>
public sealed record SilentTokenOutcome(MsalTokenResult? Token, SilentAttemptOutcome Outcome, IAccount? Account);
