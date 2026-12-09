// The delegated permissions a publish asks for (the mobile-apps set, never Wrapp's full set) and how a
// token's granted scopes are judged against them: Read is covered by ReadWrite on the same resource,
// ReadWrite by nothing but itself, groups also by the GroupMember and Directory umbrellas.
using AlwaysBlue.Config;
using AlwaysBlue.Services;
using Xunit;

namespace AlwaysBlue.GUI.Tests;

public class GraphScopesTests
{
    [Fact]
    public void A_sign_in_asks_for_the_mobile_apps_set_and_rbac_read_only_with_scope_tags()
    {
        Assert.Equal(new[] { "DeviceManagementApps.ReadWrite.All", "Group.Read.All" }, GraphScopes.Publish);
        Assert.Same(GraphScopes.Publish, MsalAuthService.DelegatedScopes);
        Assert.DoesNotContain(GraphScopes.Publish, s => s.StartsWith("DeviceManagementConfiguration", StringComparison.Ordinal));
        Assert.DoesNotContain(GraphScopes.Publish, s => s.Contains("RBAC", StringComparison.Ordinal));
        Assert.DoesNotContain(GraphScopes.Publish, s => s.Equals("offline_access", StringComparison.OrdinalIgnoreCase));

        Assert.Equal(GraphScopes.Publish, GraphScopes.For(null));
        Assert.Equal(GraphScopes.Publish, GraphScopes.For(new TenantConfig { Key = "t" }));
        Assert.Equal(GraphScopes.Publish, GraphScopes.For(new TenantConfig { Key = "t", ScopeTags = new List<string> { " " } }));
        Assert.Equal(new[] { "DeviceManagementApps.ReadWrite.All", "Group.Read.All", "DeviceManagementRBAC.Read.All" },
            GraphScopes.For(new TenantConfig { Key = "t", ScopeTags = new List<string> { "Helpdesk" } }));
    }

    [Fact]
    public void Coverage_is_read_by_readwrite_never_the_other_way()
    {
        // A tenant that granted Wrapp's set needs no new consent.
        var wrapp = new[] { "DeviceManagementApps.ReadWrite.All", "DeviceManagementConfiguration.ReadWrite.All", "DeviceManagementRBAC.ReadWrite.All", "Group.Read.All" };
        Assert.Empty(GraphScopes.Missing(wrapp, GraphScopes.For(new TenantConfig { Key = "t", ScopeTags = new List<string> { "Helpdesk" } })));

        // Read does not cover ReadWrite; ReadWrite covers Read.
        Assert.Equal(new[] { "DeviceManagementApps.ReadWrite.All" }, GraphScopes.Missing(new[] { "DeviceManagementApps.Read.All", "Group.Read.All" }, GraphScopes.Publish));
        Assert.Empty(GraphScopes.Missing(new[] { "DeviceManagementApps.ReadWrite.All", "Group.ReadWrite.All" }, GraphScopes.Publish));
        Assert.Empty(GraphScopes.Missing(new[] { "DeviceManagementApps.ReadWrite.All", "Directory.Read.All" }, GraphScopes.Publish));
        Assert.Empty(GraphScopes.Missing(new[] { "DeviceManagementApps.ReadWrite.All", "GroupMember.Read.All" }, GraphScopes.Publish));
        Assert.Equal(new[] { "Group.Read.All" }, GraphScopes.Missing(new[] { "DeviceManagementApps.ReadWrite.All", "User.Read" }, GraphScopes.Publish));

        // Full resource URIs and case are normalised; an Unwrapped-style read-only grant lacks the write scope.
        Assert.Empty(GraphScopes.Missing(new[] { "https://graph.microsoft.com/devicemanagementapps.readwrite.all", "https://graph.microsoft.com/Group.Read.All" }, GraphScopes.Publish));
        Assert.Equal("Group.Read.All", GraphScopes.Normalize("https://graph.microsoft.com/Group.Read.All"));

        Assert.Equal(new[] { "Group.Read.All", "Group.ReadWrite.All", "GroupMember.Read.All", "GroupMember.ReadWrite.All", "Directory.Read.All", "Directory.ReadWrite.All" }, GraphScopes.Satisfiers("Group.Read.All"));
        Assert.Equal(new[] { "DeviceManagementApps.ReadWrite.All" }, GraphScopes.Satisfiers("DeviceManagementApps.ReadWrite.All"));
        Assert.Equal(new[] { "User.Read" }, GraphScopes.Satisfiers("User.Read"));
    }

    [Fact]
    public void Missing_permissions_are_said_in_words()
    {
        Assert.Equal("", GraphScopes.Words(Array.Empty<string>()));
        Assert.Equal("Group.Read.All", GraphScopes.Words(new[] { "Group.Read.All" }));
        Assert.Equal("A, B and C", GraphScopes.Words(new[] { "A", "B", "C" }));
        var status = new TenantAuthStatus(new TenantConfig { Key = "t", Name = "Contoso", AuthFlow = "Interactive" }, Models.AuthFlow.Interactive, TenantAuthState.SignedIn,
            "tech@contoso.com", DateTime.UtcNow.AddHours(1), new[] { "DeviceManagementApps.ReadWrite.All" });
        Assert.True(status.LacksPermissions);
        Assert.Contains("has not granted DeviceManagementApps.ReadWrite.All", status.Text);
        Assert.Contains("administrator", status.Text);
        var fine = status with { MissingScopes = Array.Empty<string>() };
        Assert.False(fine.LacksPermissions);
        Assert.DoesNotContain("granted", fine.Text);
        // Not signed in: nothing is missing, whatever is passed.
        Assert.False((status with { State = TenantAuthState.SignedOut }).LacksPermissions);
    }
}
