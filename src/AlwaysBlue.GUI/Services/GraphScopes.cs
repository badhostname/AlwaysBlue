// AlwaysBlue: the delegated Graph permissions a publish needs, and no more.
// Wrapp asks for its whole set up front (apps, configuration, RBAC, groups,
// all ReadWrite); AlwaysBlue only creates and assigns mobile apps, so it asks
// for the mobile-apps scope, Group.Read.All to turn an evaluation group's name
// into its id, and the RBAC read scope only for a tenant that uses scope tags
// (IntuneWin32App looks a tag's id up under deviceManagement/roleScopeTags).
// Coverage follows Unwrapped's ConsentState: Entra consent is literal per
// scope string, but for READ access a ReadWrite grant on the same resource
// serves, so a tenant that granted Wrapp's set needs no new consent.
using AlwaysBlue.Config;

namespace AlwaysBlue.Services;

public static class GraphScopes
{
    /// <summary>Create, upload, update and assign Win32 and Store apps (deviceAppManagement/mobileApps).</summary>
    public const string MobileApps = "DeviceManagementApps.ReadWrite.All";
    /// <summary>Resolve an evaluation group's display name to its id (v1.0/groups).</summary>
    public const string Groups = "Group.Read.All";
    /// <summary>Resolve a scope tag's name to its id (deviceManagement/roleScopeTags); only for tenants with ScopeTags.</summary>
    public const string ScopeTags = "DeviceManagementRBAC.Read.All";

    /// <summary>What every sign-in asks for: enough to publish an app and assign it. offline_access is MSAL's.</summary>
    public static readonly string[] Publish = { MobileApps, Groups };

    /// <summary>The scopes a sign-in for this tenant asks for: <see cref="Publish"/>, plus <see cref="ScopeTags"/> when the tenant stamps scope tags.</summary>
    public static string[] For(TenantConfig? tenant)
        => tenant is { ScopeTags.Count: > 0 } && tenant.ScopeTags.Any(t => !string.IsNullOrWhiteSpace(t))
            ? Publish.Append(ScopeTags).ToArray()
            : Publish;

    /// <summary>MSAL sometimes returns a scope as a full resource URI ("https://graph.microsoft.com/User.Read"); compare on the short name.</summary>
    public static string Normalize(string scope)
    {
        var i = scope.LastIndexOf('/');
        return i >= 0 ? scope[(i + 1)..] : scope;
    }

    /// <summary>The scopes of <paramref name="required"/> that nothing in <paramref name="granted"/> covers (see <see cref="Covers"/>).</summary>
    public static string[] Missing(IEnumerable<string> granted, IEnumerable<string> required)
    {
        var have = granted.Select(Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return required.Where(r => !Covers(have, r)).ToArray();
    }

    /// <summary>
    /// True when a granted scope serves <paramref name="required"/>: the literal string, or for a Read
    /// requirement the ReadWrite grant on the same resource (and for groups the GroupMember and Directory
    /// umbrellas). A ReadWrite requirement is served by nothing but itself.
    /// </summary>
    public static bool Covers(IEnumerable<string> granted, string required)
    {
        var have = granted as ISet<string> ?? granted.Select(Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Satisfiers(required).Any(have.Contains);
    }

    /// <summary>Every granted scope string that would satisfy <paramref name="scope"/>; the literal first.</summary>
    public static IEnumerable<string> Satisfiers(string scope)
    {
        scope = Normalize(scope);
        yield return scope;
        const string read = ".Read.All";
        if (!scope.EndsWith(read, StringComparison.OrdinalIgnoreCase)) yield break;
        var resource = scope[..^read.Length];
        yield return resource + ".ReadWrite.All";
        if (string.Equals(resource, "Group", StringComparison.OrdinalIgnoreCase))
        {
            yield return "GroupMember.Read.All";
            yield return "GroupMember.ReadWrite.All";
            yield return "Directory.Read.All";
            yield return "Directory.ReadWrite.All";
        }
    }

    /// <summary>"DeviceManagementApps.ReadWrite.All and Group.Read.All" for a message.</summary>
    public static string Words(IEnumerable<string> scopes)
    {
        var list = scopes.ToList();
        return list.Count switch
        {
            0 => "",
            1 => list[0],
            _ => string.Join(", ", list.Take(list.Count - 1)) + " and " + list[^1],
        };
    }
}
