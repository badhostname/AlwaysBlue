// Ported from Wrapp: src/Wrapp.GUI/Services/TenantBinding.cs - keep near-verbatim; port fixes by diff.
namespace AlwaysBlue.Services;

/// <summary>
/// How a sign-in relates to the tenant it was initialised with.
/// </summary>
public enum TenantBinding
{
    /// <summary>
    /// The tenant supplies the client settings and which cached account to
    /// prefer; the sign-in itself is unscoped and the service adopts the
    /// tenant the token comes back from. Sign in with any account, discover
    /// its tenant.
    /// </summary>
    Discover,

    /// <summary>
    /// The request is made for exactly this tenant and a token for any
    /// other tenant is refused. A run, a tenant row's sign-in: the tenant
    /// is the target, not a suggestion. AlwaysBlue, like Wrapp: the account
    /// button discovers, the run gate, a tenant row and Test connection pin.
    /// </summary>
    Pinned,
}
