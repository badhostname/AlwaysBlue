// Ported from Wrapp: src/Wrapp.GUI/Services/MsalAuthService.Flows.cs - keep near-verbatim; port fixes by diff.
// AlwaysBlue: the ClientSecret / ClientCert flows are dropped (app-only
// tenants sign in on the PowerShell side).
using AlwaysBlue.Models;
using Microsoft.Identity.Client;

namespace AlwaysBlue.Services;

public sealed partial class MsalAuthService
{
    // -----------------------------------------------------------------------
    // Per-AuthFlow token acquisition.
    // -----------------------------------------------------------------------

    /// <summary>
    /// Pins a request to the configured tenant when the service was
    /// initialised with <see cref="TenantBinding.Pinned"/>. Without the pin,
    /// the multi-tenant public client answers from the cached account's
    /// home tenant, so a request "for" any tenant id - real or not - came
    /// back with the same token and looked authenticated (Wrapp 1.0.7).
    /// </summary>
    private T ForConfiguredTenant<T>(T builder) where T : AbstractAcquireTokenParameterBuilder<T>
        => ShouldPin(_binding, _tenantId) ? builder.WithTenantId(_tenantId) : builder;

    /// <summary>The request is scoped to the tenant only when pinned AND the tenant is a real tenant id.</summary>
    internal static bool ShouldPin(TenantBinding binding, string? tenantId)
        => binding == TenantBinding.Pinned && IsSpecificTenant(tenantId);

    private async Task<MsalTokenResult> AcquireInteractiveAsync(bool forceRefresh = false)
    {
        var app = await EnsurePublicClientAsync();
        var accounts = (await app.GetAccountsAsync()).ToList();

        // Match cached account to the current tenant so we refresh the
        // correct identity, not just the first account in the cache.
        var existingAccount = (string.IsNullOrEmpty(_tenantId) ? null : FindAccountForTenant(accounts, _tenantId))
            ?? accounts.FirstOrDefault();

        AuthenticationResult result;
        try
        {
            // Try silent first (cached token or refresh). Scoped to the
            // configured tenant: the public client's authority is
            // /organizations, so an unscoped request is answered from the
            // account's home tenant whatever tenant was configured.
            if (existingAccount is not null)
            {
                StatusChanged?.Invoke(forceRefresh
                    ? "Forcing token refresh..."
                    : "Acquiring token silently...");
                result = await ForConfiguredTenant(app.AcquireTokenSilent(_scopes, existingAccount))
                    .WithForceRefresh(forceRefresh)
                    .ExecuteAsync();
            }
            else
            {
                throw new MsalUiRequiredException("no_account", "No cached account found.");
            }
        }
        catch (MsalUiRequiredException)
        {
            // Interactive login via WAM broker (native Windows auth dialog).
            // Pass null loginHint so the account picker appears without pre-filling.
            StatusChanged?.Invoke("Waiting for sign-in...");
            result = await ExecuteInteractiveAsync(loginHintAccount: null, Prompt.SelectAccount);
        }

        StatusChanged?.Invoke($"Authenticated as {result.Account?.Username ?? "unknown"}");
        return ToResult(result);
    }

    /// <summary>
    /// Forces an interactive login with the account picker (Prompt.SelectAccount).
    /// Used by "Sign in with a different account" -- always shows the login UI,
    /// never attempts silent acquisition first.
    /// </summary>
    public async Task<MsalTokenResult> AcquireInteractiveForceAsync()
    {
        await EnsurePublicClientAsync();
        StatusChanged?.Invoke("Waiting for sign-in...");

        var result = await ExecuteInteractiveAsync(loginHintAccount: null, Prompt.SelectAccount);

        StatusChanged?.Invoke($"Authenticated as {result.Account?.Username ?? "unknown"}");
        return ToResult(result);
    }

    // -------------------------------------------------------------------
    // Device Code flow
    // -------------------------------------------------------------------

    private async Task<MsalTokenResult> AcquireDeviceCodeAsync(bool forceRefresh = false)
    {
        var app = await EnsurePublicClientAsync();
        var accounts = (await app.GetAccountsAsync()).ToList();

        AuthenticationResult result;
        try
        {
            // Match cached account to the current tenant
            var existing = (string.IsNullOrEmpty(_tenantId) ? null : FindAccountForTenant(accounts, _tenantId))
                ?? accounts.FirstOrDefault();
            if (existing is not null)
            {
                StatusChanged?.Invoke(forceRefresh
                    ? "Forcing token refresh..."
                    : "Acquiring token silently...");
                result = await ForConfiguredTenant(app.AcquireTokenSilent(_scopes, existing))
                    .WithForceRefresh(forceRefresh)
                    .ExecuteAsync();
                StatusChanged?.Invoke($"Authenticated as {result.Account?.Username ?? "unknown"}");
                return ToResult(result);
            }
        }
        catch (MsalUiRequiredException) { /* expected, fall through */ }

        StatusChanged?.Invoke("Starting device code flow...");
        result = await ForConfiguredTenant(app.AcquireTokenWithDeviceCode(_scopes, deviceCodeResult =>
        {
            if (DeviceCodeReceived is not null)
                return DeviceCodeReceived.Invoke(deviceCodeResult);

            // Fallback: log the message (it carries no secret, only the code and the URL)
            AppLogger.Info($"[MSAL] Device code: {deviceCodeResult.Message}");
            return Task.CompletedTask;
        })).ExecuteAsync();

        StatusChanged?.Invoke($"Authenticated as {result.Account?.Username ?? "unknown"}");
        return ToResult(result);
    }
}
