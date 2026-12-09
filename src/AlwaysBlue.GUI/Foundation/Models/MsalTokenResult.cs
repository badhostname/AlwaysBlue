// Ported from Wrapp: src/Wrapp.GUI/Models/MsalTokenResult.cs - keep near-verbatim; port fixes by diff.
namespace AlwaysBlue.Models;

/// <summary>
/// Holds the token data acquired by MSAL.NET, used by both the C# UI layer
/// and the PowerShell token bridge (the WrappTokenMap entries).
/// </summary>
public record MsalTokenResult(
    string AccessToken,
    DateTime ExpiresOnUtc,
    string[] Scopes,
    string TenantId,
    string ClientId,
    string? UserPrincipalName,  // null for app-only flows
    string? IdToken = null,
    string? CorrelationId = null
);
