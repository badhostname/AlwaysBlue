// The catalog rules for the psadt-v4 built-in template, the template list the GUI and the catalog share,
// and the health check's code-signing certificate lookup (no certificate is ever created here).
using AlwaysBlue.Catalog;
using AlwaysBlue.Config;
using AlwaysBlue.Pipeline;
using AlwaysBlue.Services;
using Xunit;

namespace AlwaysBlue.Tests;

public class PsadtAndSigningRulesTests
{
    private static CatalogEntry BuiltIn(string template, DetectionMode mode, string installArgs = "", string? path = null) => new()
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
            Detection = new DetectionSpec { Mode = mode, Path = path },
        },
    };

    private static IEnumerable<string> Errors(CatalogEntry e) => CatalogStore.Validate(e).Where(i => i.Severity == "Error").Select(i => i.FieldPath);
    private static IEnumerable<string> Warnings(CatalogEntry e) => CatalogStore.Validate(e).Where(i => i.Severity == "Warning").Select(i => i.FieldPath);

    [Fact]
    public void Psadt_v4_is_a_built_in_template_that_takes_either_installer()
    {
        Assert.Contains("psadt-v4", CatalogStore.BuiltInTemplates);
        Assert.Empty(Errors(BuiltIn("psadt-v4", DetectionMode.FromTemplate)));
        Assert.Empty(Errors(BuiltIn("PSADT-V4", DetectionMode.Msi, "/qn")));
        Assert.Empty(Errors(BuiltIn("psadt-v4", DetectionMode.FileVersion, "/S", path: @"%ProgramFiles%\App\app.exe")));
    }

    [Fact]
    public void Psadt_v4_warns_when_detection_or_silent_switch_may_not_fit_an_exe()
    {
        Assert.Contains("Packaging.Detection.Mode", Warnings(BuiltIn("psadt-v4", DetectionMode.FromTemplate)));
        Assert.Contains("Packaging.InstallArgs", Warnings(BuiltIn("psadt-v4", DetectionMode.FromTemplate)));
        Assert.DoesNotContain("Packaging.Detection.Mode", Warnings(BuiltIn("psadt-v4", DetectionMode.Msi, "/qn")));
        Assert.DoesNotContain("Packaging.InstallArgs", Warnings(BuiltIn("psadt-v4", DetectionMode.Msi, "/qn")));
    }

    [Fact]
    public void An_unknown_built_in_template_is_an_error()
        => Assert.Contains("Packaging.Template", Errors(BuiltIn("psadt-v3", DetectionMode.Msi)));

    [Fact]
    public void Every_built_in_template_exists_in_the_repository()
    {
        var repo = RepoLocator.FindRepoRoot();
        Assert.NotNull(repo);
        foreach (var t in CatalogStore.BuiltInTemplates)
            Assert.True(File.Exists(Path.Combine(repo!, "templates", "bundles", t, "template.json")), $"{t}/template.json");
        Assert.True(File.Exists(Path.Combine(repo!, "templates", "bundles", "psadt-v4", "Invoke-AppDeployToolkit.ps1")));
        Assert.True(File.Exists(Path.Combine(repo!, "templates", "bundles", "psadt-v4", "Script", "Config.json")));
    }

    [Fact]
    public void Signing_has_its_own_fatal_code()
        => Assert.Equal("AB9005", ErrorCodes.FatalSigning);

    [Fact]
    public void A_certificate_nobody_has_is_not_found()
        => Assert.Null(HealthCheck.FindCertificate("0000000000000000000000000000000000000000"));
}
