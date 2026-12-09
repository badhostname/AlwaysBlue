// Ported from Wrapp: src/Wrapp.GUI/Services/Infrastructure/MsalRefreshRegistry.cs - keep near-verbatim; port fixes by diff.
// AlwaysBlue: the context carries the tenant id (the refresh is pinned to the
// tenant the entry is for, a guest account's home tenant would answer
// otherwise), a refresh raises Refreshed so the AuthSession's copy of the
// token follows the one the run now holds, a re-sign-in updates the entry
// under the SAME handle (the run keeps $Global:WrappMsalRefreshHandle for its
// whole length), and SignInRequired lets the GUI ask the technician when a
// silent refresh cannot renew a token mid-run.
using System.Collections.Concurrent;
using Microsoft.Identity.Client;

namespace AlwaysBlue.Services;

/// <summary>
/// Security hardening: holds live <see cref="IPublicClientApplication"/>
/// + <see cref="IAccount"/> + scope references keyed by an opaque GUID handle,
/// so the running PowerShell scripts never see the MSAL objects directly.
///
/// <para>PS scripts call the <c>Invoke-WrappTokenRefresh</c> cmdlet with the
/// handle (Wrapp.Packager's Invoke-TokenRefreshIfNeeded, tier 1); the cmdlet
/// looks up the tuple here and performs the refresh in C#. The handle alone
/// is useless without registry access.</para>
///
/// <para>Lifecycle: AlwaysBlue keeps one entry per signed-in tenant, replaced
/// on every acquisition, released on sign-out and on exit
/// (<see cref="UnregisterAll"/>).</para>
/// </summary>
public static class MsalRefreshRegistry
{
    private static readonly ConcurrentDictionary<Guid, RefreshContext> _entries = new();

    /// <summary>Raised (on the cmdlet's thread) after a refresh through a handle succeeded.</summary>
    public static event Action<Guid, AuthenticationResult>? Refreshed;

    /// <summary>
    /// Records a (IPCA, account, scopes, tenant) tuple and returns an opaque handle.
    /// </summary>
    public static Guid Register(IPublicClientApplication app, IAccount? account, string[] scopes, string? tenantId = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(scopes);
        var handle = Guid.NewGuid();
        _entries[handle] = new RefreshContext(app, account, scopes, tenantId);
        return handle;
    }

    /// <summary>
    /// Replaces the tuple behind an existing handle (a fresh sign-in for the same tenant), so a run
    /// that already holds the handle keeps a working one. False when the handle is not registered.
    /// </summary>
    public static bool Update(Guid handle, IPublicClientApplication app, IAccount? account, string[] scopes, string? tenantId = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(scopes);
        if (!_entries.ContainsKey(handle)) return false;
        _entries[handle] = new RefreshContext(app, account, scopes, tenantId);
        return true;
    }

    /// <summary>
    /// The GUI's answer when a silent refresh needs the technician (the sign-in ran out mid-run):
    /// a fresh token for the handle's tenant, signed in with a prompt, or null when nobody can
    /// (the service, a cancelled prompt). Null when no GUI is there: the module falls back to its
    /// own tiers (Connect-MSIntuneGraph -Refresh, then its own interactive sign-in).
    /// </summary>
    public static Func<Guid, string?, Task<AlwaysBlue.Models.MsalTokenResult?>>? SignInRequired { get; set; }

    /// <summary>
    /// Removes the handle's entry. Idempotent - safe to call even if the
    /// handle was already removed or never registered.
    /// </summary>
    public static void Unregister(Guid handle)
        => _entries.TryRemove(handle, out _);

    /// <summary>Releases every handle (app exit).</summary>
    public static void UnregisterAll() => _entries.Clear();

    /// <summary>Handles registered right now (diagnostics and tests).</summary>
    public static int Count => _entries.Count;

    /// <summary>
    /// Looks up the tuple registered for <paramref name="handle"/>. Returns
    /// <c>false</c> when the handle is unknown (caller treats this as
    /// "refresh capability not available" and falls back to the next tier).
    /// </summary>
    internal static bool TryGet(Guid handle, out RefreshContext context)
        => _entries.TryGetValue(handle, out context!);

    internal static void NotifyRefreshed(Guid handle, AuthenticationResult result)
        => Refreshed?.Invoke(handle, result);

    internal readonly record struct RefreshContext(
        IPublicClientApplication App,
        IAccount? Account,
        string[] Scopes,
        string? TenantId);
}
