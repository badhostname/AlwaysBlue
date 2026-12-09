// Ported from Wrapp: src/Wrapp.GUI/Services/MsalAuthService.Helpers.cs - keep near-verbatim; port fixes by diff.
// AlwaysBlue: the confidential-client builder, the certificate-store lookup
// and the SecureString comparison are dropped with the app-only flows; what
// stays is the tenant check, the MSAL result mapping, the log callback and
// the organisation-name lookup (Wrapp's MsalAuthService.cs) that names a
// tenant a technician signed in to without pinning one.
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using AlwaysBlue.Models;
using Microsoft.Identity.Client;

namespace AlwaysBlue.Services;

public sealed partial class MsalAuthService
{
    private static readonly HttpClient _graphClient = new() { Timeout = TimeSpan.FromSeconds(20) };

    /// <summary>
    /// The signed-in tenant's organisation display name from Graph
    /// (/v1.0/organization?$select=displayName). Null when the token cannot
    /// read it or the call fails: the tenant id is shown instead.
    /// </summary>
    public static async Task<string?> ResolveOrganizationNameAsync(string accessToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                "https://graph.microsoft.com/v1.0/organization?$select=displayName");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var response = await _graphClient.SendAsync(request).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;

            var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var values = doc.RootElement.GetProperty("value");
            if (values.GetArrayLength() > 0)
                return values[0].GetProperty("displayName").GetString();
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"[MSAL] Failed to resolve the organisation name: {ex.Message}");
        }
        return null;
    }

    /// <summary>True when the tenant is a real tenant id (a GUID), as opposed to empty / "organizations" discovery.</summary>
    internal static bool IsSpecificTenant(string? tenantId) => Guid.TryParse(tenantId, out _);

    /// <summary>
    /// True when a token came back for a different tenant than the one asked
    /// for. The public client uses the multi-tenant authority, so an
    /// unscoped request against a cached account is answered from that
    /// account's HOME tenant whatever tenant the caller configured. Empty on
    /// either side means "unknown", not a mismatch.
    /// </summary>
    internal static bool IsTenantMismatch(string? requestedTenant, string? actualTenant) =>
        IsSpecificTenant(requestedTenant)
        && !string.IsNullOrEmpty(actualTenant)
        && !string.Equals(requestedTenant, actualTenant, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The token for the configured flow. Pinned: the token must be for the
    /// configured tenant. Discover: whatever tenant the sign-in landed in
    /// becomes the configured tenant.
    /// </summary>
    private MsalTokenResult ToResult(AuthenticationResult result) =>
        ShouldPin(_binding, _tenantId)
            ? ToResult(result, _tenantId)
            : ToResult(result, requestedTenant: null, adoptDiscoveredTenant: true);

    /// <summary>
    /// Wraps an MSAL result as the token for <paramref name="requestedTenant"/>.
    /// A result from another tenant than the one requested is refused: a
    /// token is only ever reported under the tenant it is actually for.
    /// With no requested tenant (an unscoped, discovering sign-in) and
    /// <paramref name="adoptDiscoveredTenant"/>, the tenant the token came
    /// back from becomes the configured one.
    /// </summary>
    private MsalTokenResult ToResult(AuthenticationResult result, string? requestedTenant, bool adoptDiscoveredTenant = false)
    {
        var actualTenant = result.TenantId;
        if (IsTenantMismatch(requestedTenant, actualTenant))
        {
            AppLogger.Warn($"[MSAL] A token for tenant {actualTenant} came back when tenant {requestedTenant} was requested ({result.Account?.Username}); refusing it.");
            throw new TenantMismatchException(requestedTenant!, actualTenant!, result.Account?.Username);
        }

        if (!string.IsNullOrEmpty(actualTenant) && adoptDiscoveredTenant)
        {
            if (!string.Equals(actualTenant, _tenantId, StringComparison.OrdinalIgnoreCase))
                AppLogger.Info($"[MSAL] Tenant from auth result: {actualTenant}");
            _tenantId = actualTenant;
        }

        var tokenResult = new MsalTokenResult(
            AccessToken: result.AccessToken,
            ExpiresOnUtc: result.ExpiresOn.UtcDateTime,
            Scopes: result.Scopes?.ToArray() ?? Array.Empty<string>(),
            TenantId: !string.IsNullOrEmpty(actualTenant) ? actualTenant
                : IsSpecificTenant(requestedTenant) ? requestedTenant! : _tenantId,
            ClientId: _clientId,
            UserPrincipalName: result.Account?.Username,
            IdToken: result.IdToken,
            CorrelationId: result.CorrelationId.ToString()
        );
        TokenAcquired?.Invoke(tokenResult);
        return tokenResult;
    }

    private static bool _silentFailureLogged;

    /// <summary>Resets the MSAL silent-failure dedup flag so the next occurrence is logged.</summary>
    internal static void ResetSilentFailureLog() => _silentFailureLogged = false;

    private static void MsalLogCallback(Microsoft.Identity.Client.LogLevel level, string message, bool containsPii)
    {
        if (containsPii) return;

        // --- Benign noise: suppress entirely ---
        // WAM provider probes, empty cache probes, broker availability checks
        if (message.Contains("MsaDeviceOperationProvider")
            || message.Contains("MsaPassthroughHandler")
            || message.Contains("WAM broker plugin")
            || message.Contains("Checking broker availability")
            || message.Contains("Found 0 broker accounts")
            || message.Contains("is not found in the cache")
            || message.Contains("No Access Token found"))
            return;

        // MsalUiRequiredException / silent failure -- expected when not signed in.
        // MSAL fires this callback multiple times per silent attempt; log only once
        // per refresh cycle to avoid flooding the log.
        if (message.Contains("MsalUiRequiredException")
            || message.Contains("failed_to_acquire_token_silently")
            || message.Contains("UiRequiredException")
            || message.Contains("InteractionRequired"))
        {
            if (!_silentFailureLogged)
            {
                _silentFailureLogged = true;
                AppLogger.Info("[MSAL] Silent token acquisition failed (interaction required)");
            }
            return;
        }

        // --- Useful info: surface as Info ---
        // Token expiry, refresh, cache hits
        if (message.Contains("token expires on")
            || message.Contains("Access token expired")
            || message.Contains("Refresh token expired")
            || message.Contains("token was found in the cache")
            || message.Contains("Refreshing access token")
            || message.Contains("returned from broker"))
        {
            // Extract just the meaningful part (MSAL prefixes with timestamps/correlation IDs)
            AppLogger.Info($"[MSAL] {TrimMsalPrefix(message)}");
            return;
        }

        // --- Real errors: log as warnings ---
        if (level == Microsoft.Identity.Client.LogLevel.Error)
        {
            AppLogger.Warn($"[MSAL] {TrimMsalPrefix(message)}");
            return;
        }

        // Skip remaining Warning-level noise (dozens of lines per call)
    }

    /// <summary>
    /// Strips the verbose MSAL prefix (timestamps, correlation IDs) to keep log lines concise.
    /// MSAL messages typically start with "[timestamp - correlationId] message".
    /// </summary>
    private static string TrimMsalPrefix(string message)
    {
        var idx = message.IndexOf("] ", StringComparison.Ordinal);
        if (idx >= 0 && idx < 80)
            return message[(idx + 2)..];
        return message;
    }
}
