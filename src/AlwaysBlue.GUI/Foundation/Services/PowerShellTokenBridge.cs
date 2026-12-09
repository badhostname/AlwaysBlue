// Ported from Wrapp: src/Wrapp.GUI/Services/PowerShellTokenBridge.cs - keep near-verbatim; port fixes by diff.
// AlwaysBlue: only the map-entry builder is kept. InjectToken / InjectMsalApp /
// InjectMsalTokenMap are not needed: AlwaysBlue.Core's RunspaceHost asks its
// TokenMapProvider before every call and sets $Global:WrappTokenMap itself.
using System.Management.Automation;
using AlwaysBlue.Models;

namespace AlwaysBlue.Services;

/// <summary>
/// Builds the per-tenant entries of <c>$Global:WrappTokenMap</c>. The field
/// names are a CONTRACT with Wrapp.Packager's Use-WrappTenantToken (module
/// side) and with RunspaceHost's wrapper -- renaming any of them silently
/// breaks auth inside a run.
/// </summary>
public static class PowerShellTokenBridge
{
    /// <summary>The property names of one map entry, in the order they are added.</summary>
    public static readonly string[] EntryProperties =
        { "AccessToken", "ExpiresOnUtc", "Scopes", "ClientId", "TenantId", "RefreshHandle" };

    /// <summary>
    /// Builds the <c>$Token</c> PSObject Use-WrappTenantToken reads. The C#
    /// property names map to the PS-side reads.
    /// </summary>
    internal static PSObject BuildTokenPSObject(MsalTokenResult token)
    {
        var o = new PSObject();
        o.Properties.Add(new PSNoteProperty("AccessToken", token.AccessToken));
        o.Properties.Add(new PSNoteProperty("ExpiresOnUtc", DateTime.SpecifyKind(token.ExpiresOnUtc, DateTimeKind.Utc)));
        o.Properties.Add(new PSNoteProperty("Scopes", token.Scopes));
        o.Properties.Add(new PSNoteProperty("ClientId", token.ClientId));
        return o;
    }

    /// <summary>
    /// One <c>$Global:WrappTokenMap</c> entry: the token fields plus the
    /// routing key (TenantId) and the per-tenant refresh handle (a GUID
    /// string, or null when no refresh is registered).
    /// </summary>
    public static PSObject BuildTokenMapEntry(MsalTokenResult token, Guid? refreshHandle)
    {
        var entry = BuildTokenPSObject(token);
        entry.Properties.Add(new PSNoteProperty("TenantId", token.TenantId));
        entry.Properties.Add(new PSNoteProperty("RefreshHandle", refreshHandle?.ToString("D")));
        return entry;
    }
}
