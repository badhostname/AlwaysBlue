// The catalog rules for built-in templates and detection, and how a
// PowerShell error from an AlwaysBlue cmdlet becomes the exception the run
// reports (the code once, no script position).
using AlwaysBlue.Catalog;
using AlwaysBlue.Pipeline;
using AlwaysBlue.PowerShell;
using Xunit;

namespace AlwaysBlue.Tests;

public class PackagingRulesTests
{
    private static CatalogEntry BuiltIn(string template, DetectionMode mode, string installArgs = "", string? path = null, string? pattern = null) => new()
    {
        Name = "App",
        DisplayName = "App",
        Source = new SourceSpec { App = "App" },
        Packaging = new PackagingSpec
        {
            Enabled = true,
            Source = PackagingSource.BuiltIn,
            Template = template,
            InstallArgs = installArgs,
            Detection = new DetectionSpec { Mode = mode, Path = path, DisplayNamePattern = pattern },
        },
    };

    private static IEnumerable<string> Errors(CatalogEntry e) => CatalogStore.Validate(e).Where(i => i.Severity == "Error").Select(i => i.FieldPath);
    private static IEnumerable<string> Warnings(CatalogEntry e) => CatalogStore.Validate(e).Where(i => i.Severity == "Warning").Select(i => i.FieldPath);

    [Fact]
    public void Appease_msi_detects_by_its_msi_unless_told_otherwise()
        => Assert.DoesNotContain("Packaging.Detection.Mode", Errors(BuiltIn("appease-msi", DetectionMode.FromTemplate)));

    [Fact]
    public void Appease_exe_needs_a_detection_it_can_do_and_wants_a_silent_switch()
    {
        Assert.Contains("Packaging.Detection.Mode", Errors(BuiltIn("appease-exe", DetectionMode.FromTemplate, "/S")));
        Assert.Contains("Packaging.Detection.Mode", Errors(BuiltIn("appease-exe", DetectionMode.Msi, "/S")));
        Assert.Contains("Packaging.InstallArgs", Warnings(BuiltIn("appease-exe", DetectionMode.FileVersion, "", path: @"%ProgramFiles%\App\app.exe")));
        Assert.Empty(Errors(BuiltIn("appease-exe", DetectionMode.FileVersion, "/S", path: @"%ProgramFiles%\App\app.exe")));
    }

    [Fact]
    public void Built_in_needs_a_template_name()
        => Assert.Contains("Packaging.Template", Errors(BuiltIn("", DetectionMode.Msi)));

    [Fact]
    public void Detection_modes_need_their_inputs()
    {
        Assert.Contains("Packaging.Detection.Path", Errors(BuiltIn("appease-exe", DetectionMode.FileVersion, "/S")));
        Assert.Contains("Packaging.Detection.DisplayNamePattern", Errors(BuiltIn("appease-exe", DetectionMode.RegistryDisplayVersion, "/S")));
        Assert.Contains("Packaging.Detection.DisplayNamePattern", Errors(BuiltIn("appease-exe", DetectionMode.RegistryDisplayVersion, "/S", pattern: "^Notepad++(")));
        Assert.Empty(Errors(BuiltIn("appease-exe", DetectionMode.RegistryDisplayVersion, "/S", pattern: @"^Notepad\+\+")));
    }

    [Fact]
    public void A_cmdlet_error_keeps_its_code_once_and_drops_the_prefix_from_the_message()
    {
        var r = new PsInvocationResult();
        r.Errors.Add("[AB4006] Path too long for IntuneWinAppUtil (260 characters; the limit is 259): C:\\x\\y.ps1.");
        r.ErrorIds.Add("AB4006,New-AlwaysBluePackage");
        var ex = PsErrors.ToException(r, ErrorCodes.ValidationWrap, "New-AlwaysBluePackage");
        Assert.Equal("AB4006", ex.Code);
        Assert.Equal(ErrorClass.Validation, ex.Class);
        Assert.StartsWith("Path too long", ex.Message);
        Assert.Equal(1, ex.ToString().Split("[AB4006]").Length - 1);
    }

    [Fact]
    public void The_previous_version_published_last_supplies_one_app_per_tenant()
    {
        var state = new AlwaysBlue.State.AppState { Name = "App" };
        AlwaysBlue.State.VersionState V(string version, DateTimeOffset published, params (string Key, string Id)[] ids)
        {
            var v = new AlwaysBlue.State.VersionState { Version = version, DiscoveredUtc = published };
            v.Stages[StageNames.Publish] = new AlwaysBlue.State.StageRecord { Status = AlwaysBlue.State.StageStatus.Succeeded, CompletedUtc = published };
            foreach (var (k, id) in ids) v.PublishIds[k] = id;
            return v;
        }
        state.Versions["24.09"] = V("24.09", DateTimeOffset.Parse("2026-09-01"), ("Intune:t1:7-Zip 24.09", "old-1"));
        state.Versions["25.01"] = V("25.01", DateTimeOffset.Parse("2026-10-01"), ("Intune:t1:7-Zip 25.01", "app-1"), ("Intune:t2:7-Zip 25.01 x64", "a"), ("Intune:t2:7-Zip 25.01 x86", "b"));
        state.Versions["26.05"] = new AlwaysBlue.State.VersionState { Version = "26.05", DiscoveredUtc = DateTimeOffset.Parse("2026-10-21") };

        var ids = PublishStage.PreviousAppIds(state, "26.05");
        Assert.Equal("app-1", ids["t1"]);          // the latest earlier publication, not 24.09's
        Assert.False(ids.ContainsKey("t2"));       // two apps in that tenant: not guessed
        Assert.Empty(PublishStage.PreviousAppIds(new AlwaysBlue.State.AppState(), "1.0"));
    }

    [Fact]
    public void Tenant_parameters_hand_the_module_references_only_and_the_dpapi_folder()
    {
        var cfg = new AlwaysBlue.Config.AlwaysBlueConfig();
        cfg.Paths.DataRoot = @"D:\AlwaysBlue\data";
        cfg.Tenants.Add(new AlwaysBlue.Config.TenantConfig { Key = " t1 ", Name = "Prod", AuthFlow = "ClientSecret", ClientId = "cid", ClientSecret = "secret:intune-prod" });
        cfg.Tenants.Add(new AlwaysBlue.Config.TenantConfig { Key = "", AuthFlow = "ClientCert" });
        cfg.Secrets.Provider = "Dpapi";
        typeof(AlwaysBlue.Config.PathsConfig).GetMethod("Resolve", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(cfg.Paths, new object?[] { null });

        var tenants = PublishStage.TenantParameters(cfg);
        var t = Assert.IsType<System.Collections.Hashtable>(Assert.Single(tenants));
        Assert.Equal("t1", t["Key"]);
        Assert.Equal("ClientSecret", t["AuthFlow"]);
        Assert.Equal("cid", t["ClientId"]);
        Assert.Equal("secret:intune-prod", t["ClientSecret"]);   // the reference; the module resolves it

        var secrets = PublishStage.SecretsParameter(cfg);
        Assert.Equal("Dpapi", secrets["Provider"]);
        Assert.Equal(Path.Combine(@"D:\AlwaysBlue\data", "State", "secrets"), secrets["Path"]);
        Assert.Equal(Path.Combine(@"D:\AlwaysBlue\data", "State", "secrets"), PublishStage.DpapiPath(cfg));
    }

    [Fact]
    public void The_previous_version_is_looked_up_by_lineage_only_when_the_state_knows_none_and_the_mode_needs_it()
    {
        var none = new Dictionary<string, string>();
        var known = new Dictionary<string, string> { ["t1"] = "app-1" };
        Assert.True(PublishStage.NeedsPreviousLookup(new IntunePublishSpec { Mode = IntunePublishMode.NewVersion, Supersede = true }, none));
        Assert.True(PublishStage.NeedsPreviousLookup(new IntunePublishSpec { Mode = IntunePublishMode.UpdateContent }, none));
        Assert.False(PublishStage.NeedsPreviousLookup(new IntunePublishSpec { Mode = IntunePublishMode.NewVersion, Supersede = false }, none));
        Assert.False(PublishStage.NeedsPreviousLookup(new IntunePublishSpec { Mode = IntunePublishMode.Stage }, none));
        Assert.False(PublishStage.NeedsPreviousLookup(new IntunePublishSpec { Mode = IntunePublishMode.NewVersion, Supersede = true }, known));
    }

    [Fact]
    public void A_foreign_error_is_prefixed_with_its_context()
    {
        var r = new PsInvocationResult();
        r.Errors.Add("Cannot find path 'C:\\nope' because it does not exist.");
        r.ErrorIds.Add("PathNotFound,Microsoft.PowerShell.Commands.GetItemCommand");
        var ex = PsErrors.ToException(r, ErrorCodes.ValidationWrap, "New-AlwaysBluePackage");
        Assert.Equal(ErrorCodes.ValidationWrap, ex.Code);
        Assert.StartsWith("New-AlwaysBluePackage: Cannot find path", ex.Message);
    }
}
