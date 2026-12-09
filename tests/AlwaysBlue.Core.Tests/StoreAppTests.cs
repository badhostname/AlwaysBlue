using AlwaysBlue.Catalog;
using AlwaysBlue.Config;
using AlwaysBlue.Logging;
using AlwaysBlue.Pipeline;
using AlwaysBlue.PowerShell;
using AlwaysBlue.Sources;
using AlwaysBlue.State;
using Xunit;

namespace AlwaysBlue.Tests;

/// <summary>Microsoft Store apps: no download, no package; Publish adds Intune's Store app type. No tenant is touched.</summary>
public class StoreAppTests
{
    private static CatalogEntry StoreEntry() => new()
    {
        Name = "CompanyPortal",
        DisplayName = "Company Portal",
        Source = new SourceSpec { Provider = ProviderKind.Store, App = "9WZDNCRFJ3PZ" },
        Packaging = new PackagingSpec { Enabled = false },
        Publish = new PublishSpec { Enabled = true },
        Assignment = new AssignmentSpec { EvaluationGroup = "AB-Eval-CompanyPortal", Intent = "available" },
    };

    private static VersionCandidate Candidate(string scope = "user") => new()
    {
        Version = "2026.10.5",
        Uri = "https://apps.microsoft.com/detail/9WZDNCRFJ3PZ",
        Provider = SourceKinds.Store.DiscoverCommand,
        Scope = scope,
        Publisher = "Microsoft Corporation",
        Raw = new Dictionary<string, string?>
        {
            ["PackageIdentifier"] = "9WZDNCRFJ3PZ", ["PackageName"] = "Company Portal", ["Description"] = "Intune's app",
            ["IconUrl"] = "https://store-images.example/icon", ["PrivacyUrl"] = "https://example.test/privacy", ["InformationUrl"] = null,
        },
    };

    private static AppRunContext Context(CatalogEntry e, AlwaysBlueConfig cfg, VersionCandidate? c = null) => new()
    {
        Entry = e,
        State = new AppState { Name = e.Name },
        Config = cfg,
        Options = new RunOptions(),
        Log = new MemoryLog(),
        Job = NullJobSink.Instance.Begin("test"),
        Candidate = c ?? Candidate(),
    };

    [Fact]
    public void The_Store_kind_downloads_nothing_and_every_other_kind_does()
    {
        Assert.False(SourceKinds.Downloads(ProviderKind.Store));
        Assert.Equal("Get-AlwaysBlueStoreApp -ProductId 9WZDNCRFJ3PZ", SourceKinds.Store.Describe("9WZDNCRFJ3PZ"));
        Assert.Equal("Product ID", SourceKinds.Store.IdLabel);
        foreach (var kind in Enum.GetValues<ProviderKind>().Where(k => k != ProviderKind.Store))
            Assert.True(SourceKinds.Downloads(kind), $"{kind} should download");
    }

    [Fact]
    public void A_Store_version_has_only_its_publish_to_finish()
    {
        var e = StoreEntry();
        var cfg = new AlwaysBlueConfig();
        cfg.Features.Publish = true;
        var vs = new VersionState { Version = "2026.10.5" };
        Assert.Equal(StageNames.Publish, DiscoverStage.UnfinishedStage(e, vs, cfg));
        vs.Stages[StageNames.Publish] = new StageRecord { Status = StageStatus.Succeeded };
        Assert.Null(DiscoverStage.UnfinishedStage(e, vs, cfg));

        // Publish off (in the policy or the config): nothing is left to do, so the next check is "nothing new".
        cfg.Features.Publish = false;
        Assert.Null(DiscoverStage.UnfinishedStage(e, new VersionState { Version = "2026.10.5" }, cfg));
    }

    [Fact]
    public void Validation_skips_the_download_checks_and_says_when_nothing_is_assigned()
    {
        var e = StoreEntry();
        var issues = CatalogStore.Validate(e);
        Assert.DoesNotContain(issues, i => i.FieldPath.StartsWith("Integrity", StringComparison.Ordinal));
        Assert.DoesNotContain(issues, i => i.FieldPath.StartsWith("Packaging", StringComparison.Ordinal));
        Assert.DoesNotContain(issues, i => i.Severity == "Error");

        e.Packaging.Enabled = true;
        e.Assignment.EvaluationGroup = null;
        issues = CatalogStore.Validate(e);
        Assert.Contains(issues, i => i.FieldPath == "Packaging.Enabled" && i.Severity == "Warning");
        Assert.Contains(issues, i => i.FieldPath == "Assignment.EvaluationGroup" && i.Severity == "Warning");
        // Packaging on is only a warning for a Store app: no template, detection or bundle is asked for.
        Assert.DoesNotContain(issues, i => i.Severity == "Error");
    }

    [Fact]
    public void The_publish_parameters_come_from_the_Store_the_policy_and_the_config()
    {
        var cfg = new AlwaysBlueConfig();
        cfg.Tenants.Add(new TenantConfig { Key = " 00000000-0000-0000-0000-000000000001 ", Name = "Test", AuthFlow = "ClientSecret" });
        cfg.Tenants.Add(new TenantConfig { Key = "00000000-0000-0000-0000-000000000002", Name = "Other" });
        var e = StoreEntry();
        var p = PublishStage.StoreParameters(Context(e, cfg), dryRun: true);
        Assert.Equal("9WZDNCRFJ3PZ", p["ProductId"]);
        Assert.Equal("Company Portal", p["DisplayName"]);
        Assert.Equal("Microsoft Corporation", p["Publisher"]);
        Assert.Equal("user", p["RunAsAccount"]);
        Assert.Equal("AB-Eval-CompanyPortal", p["AssignmentGroup"]);
        Assert.Equal("available", p["Intent"]);
        Assert.Equal("2026.10.5", p["Version"]);
        Assert.Equal(e.AlwaysBlueId.ToString(), p["AlwaysBlueId"]);
        Assert.Null(p["InformationUrl"]);
        Assert.Equal(true, p["Validate"]);
        // No tenants in the policy: every tenant in alwaysblue.json.
        Assert.Equal(new[] { "00000000-0000-0000-0000-000000000001", "00000000-0000-0000-0000-000000000002" }, (string[])p["TenantIds"]!);

        // The policy narrows the tenants; a machine-wide app installs as system; required stays required.
        e.Publish.Intune.Tenants.Add("00000000-0000-0000-0000-000000000002");
        e.Assignment.Intent = "Required";
        p = PublishStage.StoreParameters(Context(e, cfg, Candidate(scope: "machine")), dryRun: false);
        Assert.Equal(new[] { "00000000-0000-0000-0000-000000000002" }, (string[])p["TenantIds"]!);
        Assert.Equal("system", p["RunAsAccount"]);
        Assert.Equal("required", p["Intent"]);

        var none = Assert.Throws<AlwaysBlueException>(() => PublishStage.StoreParameters(Context(StoreEntry(), new AlwaysBlueConfig()), dryRun: true));
        Assert.Equal(ErrorCodes.ValidationPublishRouting, none.Code);
    }

    [Fact(Timeout = 120000)]
    public async Task A_Store_app_read_from_saved_answers_maps_onto_the_candidate()
    {
        var repo = RepoLocator.FindRepoRoot();
        Assert.NotNull(repo);
        var o = new RunspaceHostOptions { MaxRunspaces = 1 };
        o.ModulePaths.Add(Path.Combine(repo!, "modules", "AlwaysBlue.Sources.Store", "AlwaysBlue.Sources.Store.psd1"));
        using var host = new RunspaceHost(o, new MemoryLog());
        var r = await host.InvokeAsync("param($Path) $ErrorActionPreference = 'Stop'; Get-AlwaysBlueStoreApp -ProductId 9WZDNCRFJ3PZ -ManifestPath $Path",
            new Dictionary<string, object?> { ["Path"] = Path.Combine(repo!, "tests", "AlwaysBlue.Sources.Tests", "Fixtures", "Store") });
        Assert.False(r.HadErrors, r.ErrorText);
        var c = VersionCandidateMapper.FromPsObject(r.Output.Single(), SourceKinds.Store.DiscoverCommand);
        Assert.Equal("2026.10.5", c.Version);
        Assert.Equal("user", c.Scope);
        Assert.Equal("msstore", c.Type);
        Assert.Equal("Microsoft Corporation", c.Publisher);
        Assert.Equal("9WZDNCRFJ3PZ", c.Raw["PackageIdentifier"]);
        Assert.Equal("UpdateDate", c.Raw["VersionSource"]);
        Assert.StartsWith("https://store-images.s-microsoft.com/", c.Raw["IconUrl"]);
    }
}
