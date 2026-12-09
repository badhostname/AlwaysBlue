using System.Management.Automation;
using AlwaysBlue.Catalog;
using AlwaysBlue.Logging;
using AlwaysBlue.Pipeline;
using AlwaysBlue.PowerShell;
using AlwaysBlue.Sources;
using Xunit;

namespace AlwaysBlue.Tests;

/// <summary>The source contract: every kind is registered, and what each returns maps onto VersionCandidate.</summary>
public class SourceContractTests
{
    [Fact]
    public void Every_provider_kind_has_a_source_with_its_commands()
    {
        foreach (var kind in Enum.GetValues<ProviderKind>())
        {
            var s = SourceKinds.For(kind);
            Assert.Equal(kind, s.Kind);
            Assert.StartsWith("Get-", s.DiscoverCommand);
            Assert.StartsWith("Save-", s.SaveCommand);
            Assert.False(string.IsNullOrWhiteSpace(s.IdLabel));
        }
        Assert.Equal(Enum.GetValues<ProviderKind>().Length, SourceKinds.All.Count);
    }

    [Fact]
    public void The_discover_expression_passes_AppParams_only_to_sources_that_take_them()
    {
        Assert.Contains("Get-EvergreenApp -Name $Name -AppParams $AppParams", SourceKinds.Evergreen.DiscoverExpression);
        Assert.Equal("@(Get-AlwaysBlueWinGetVersion -PackageIdentifier $Name)", SourceKinds.WinGet.DiscoverExpression);
        Assert.Equal("Get-AlwaysBlueWinGetVersion -PackageIdentifier 7zip.7zip", SourceKinds.WinGet.Describe("7zip.7zip"));
        Assert.True(SourceKinds.WinGet.Capabilities.Sha256Always);
        Assert.True(SourceKinds.AlwaysBlue.Capabilities.CanBeFragile);
        Assert.False(SourceKinds.WinGet.Capabilities.CanBeFragile);
    }

    [Fact]
    public void An_Evergreen_object_maps_onto_the_candidate_with_no_field_lost()
    {
        var o = new PSObject();
        void Add(string name, object? value) => o.Properties.Add(new PSNoteProperty(name, value));
        Add("Version", " 26.05 ");
        Add("Architecture", "x64");
        Add("Type", "msi");
        Add("Channel", "Stable");
        Add("Language", "en-US");
        Add("Platform", "Windows");
        Add("Release", "General");
        Add("Date", new DateTime(2026, 10, 20, 0, 0, 0, DateTimeKind.Utc));
        Add("Sha256", "ABCDEF");
        Add("Size", 12345L);
        Add("Revision", "1706539");
        Add("URI", "https://example.test/7z2605-x64.msi");

        var c = VersionCandidateMapper.FromPsObject(o, "Get-EvergreenApp");

        Assert.Equal("26.05", c.Version);
        Assert.Equal("https://example.test/7z2605-x64.msi", c.Uri);
        Assert.Equal("x64", c.Architecture);
        Assert.Equal("msi", c.Type);
        Assert.Equal("Stable", c.Channel);
        Assert.Equal("en-US", c.Language);
        Assert.Equal("Windows", c.Platform);
        Assert.Equal("General", c.Release);
        Assert.Equal(new DateTimeOffset(2026, 10, 20, 0, 0, 0, TimeSpan.Zero), c.Date);
        Assert.Equal("abcdef", c.Sha256);
        Assert.Equal(12345L, c.Size);
        Assert.Equal("7z2605-x64.msi", c.EffectiveFilename);
        Assert.Null(c.Scope);
        // Raw keeps every property the source returned, including the ones VersionCandidate has no field for.
        foreach (var p in o.Properties) Assert.True(c.Raw.ContainsKey(p.Name), $"Raw lost {p.Name}");
        Assert.Equal("1706539", c.Raw["Revision"]);
    }

    [Fact(Timeout = 120000)]
    public async Task A_winget_installer_read_from_saved_manifests_maps_onto_the_candidate()
    {
        var repo = Config.RepoLocator.FindRepoRoot();
        Assert.NotNull(repo);
        var o = new RunspaceHostOptions { MaxRunspaces = 1 };
        o.ModulePaths.Add(Path.Combine(repo!, "modules", "AlwaysBlue.Sources.WinGet", "AlwaysBlue.Sources.WinGet.psd1"));
        o.ModulePaths.Add(Path.Combine(repo!, "modules", "AlwaysBlue.Pipeline", "AlwaysBlue.Pipeline.psd1"));
        using var host = new RunspaceHost(o, new MemoryLog());
        var r = await host.InvokeAsync(@"
param($Path)
$ErrorActionPreference = 'Stop'
$all = @(Get-AlwaysBlueWinGetVersion -PackageIdentifier 7zip.7zip -ManifestPath $Path)
($all | Select-AlwaysBlueCandidate -Select @{ Architecture = 'x64'; Type = 'msi' }).Candidate",
            new Dictionary<string, object?> { ["Path"] = Path.Combine(repo!, "tests", "AlwaysBlue.Sources.Tests", "Fixtures", "7zip.7zip") });
        Assert.False(r.HadErrors, r.ErrorText);

        var c = VersionCandidateMapper.FromPsObject(r.Output.Single(), SourceKinds.WinGet.DiscoverCommand);
        Assert.Equal("26.05", c.Version);
        Assert.Equal("https://github.com/ip7z/7zip/releases/download/26.05/7z2605-x64.msi", c.Uri);
        Assert.Equal("3fe4ab99fa15629c652944309a2b2bc6e41fc933fc6b63f5df1ebcf3aea68263", c.Sha256);
        Assert.Equal("x64", c.Architecture);
        Assert.Equal("msi", c.Type);
        Assert.Equal("wix", c.InstallerType);
        Assert.Equal("machine", c.Scope);
        Assert.Equal("Igor Pavlov", c.Publisher);
        Assert.Equal(new DateTimeOffset(2026, 10, 21, 0, 0, 0, TimeSpan.Zero), c.Date);
        Assert.EndsWith(Path.Combine("7zip.7zip", "26.05"), c.ManifestUrl);
        Assert.Equal("{23170F69-40C1-2702-2605-000001000000}", c.Raw["ProductCode"]);
    }

    [Fact(Timeout = 120000)]
    public async Task A_Chocolatey_installer_read_from_saved_packages_maps_onto_the_candidate()
    {
        var repo = Config.RepoLocator.FindRepoRoot();
        Assert.NotNull(repo);
        var o = new RunspaceHostOptions { MaxRunspaces = 1 };
        o.ModulePaths.Add(Path.Combine(repo!, "modules", "AlwaysBlue.Sources.Chocolatey", "AlwaysBlue.Sources.Chocolatey.psd1"));
        o.ModulePaths.Add(Path.Combine(repo!, "modules", "AlwaysBlue.Pipeline", "AlwaysBlue.Pipeline.psd1"));
        using var host = new RunspaceHost(o, new MemoryLog());
        var fixtures = Path.Combine(repo!, "tests", "AlwaysBlue.Sources.Tests", "Fixtures", "Chocolatey");
        var r = await host.InvokeAsync(@"
param($Root)
$ErrorActionPreference = 'Stop'
$zip = @(Get-AlwaysBlueChocolateyVersion -PackageId 7zip.install -FeedPath (Join-Path $Root '7zip.install'))
($zip | Select-AlwaysBlueCandidate -Select @{ Architecture = 'x64'; Type = 'exe' }).Candidate
$code = @(Get-AlwaysBlueChocolateyVersion -PackageId vscode.install -FeedPath (Join-Path $Root 'vscode.install') -VersionCount 1)
($code | Select-AlwaysBlueCandidate -Select @{ Architecture = 'x64' }).Candidate",
            new Dictionary<string, object?> { ["Root"] = fixtures });
        Assert.False(r.HadErrors, r.ErrorText);
        Assert.Equal(2, r.Output.Count);

        var c = VersionCandidateMapper.FromPsObject(r.Output[0], SourceKinds.Chocolatey.DiscoverCommand);
        Assert.Equal("26.5.0", c.Version);
        Assert.Equal("https://github.com/ip7z/7zip/releases/download/26.05/7z2605-x64.exe", c.Uri);
        Assert.Equal("fd99e86f57d8f429ef5ed045bf98315af962e2309b0f1ba87a147a44c71647d0", c.Sha256);
        Assert.Equal("x64", c.Architecture);
        Assert.Equal("exe", c.Type);
        Assert.Equal("7z2605-x64.exe", c.EffectiveFilename);
        Assert.Equal("Verification", c.Raw["InstallerSource"]);
        Assert.Equal("/S", c.Raw["SilentArgs"]);
        Assert.NotNull(c.Date);

        // A URL with no file name gets one, so the download keeps its extension.
        var code = VersionCandidateMapper.FromPsObject(r.Output[1], SourceKinds.Chocolatey.DiscoverCommand);
        Assert.Equal("vscode.install-1.143.1-x64.exe", code.EffectiveFilename);
        Assert.Equal("Script", code.Raw["InstallerSource"]);
        Assert.Equal("Get-AlwaysBlueChocolateyVersion -PackageId googlechrome", SourceKinds.Chocolatey.Describe("googlechrome"));
        Assert.False(SourceKinds.Chocolatey.Capabilities.Sha256Always);
    }

    [Fact(Timeout = 120000)]
    public async Task A_winget_package_description_read_from_saved_manifests_maps_onto_the_metadata_record()
    {
        var repo = Config.RepoLocator.FindRepoRoot();
        Assert.NotNull(repo);
        var o = new RunspaceHostOptions { MaxRunspaces = 1 };
        o.ModulePaths.Add(Path.Combine(repo!, "modules", "AlwaysBlue.Sources.WinGet", "AlwaysBlue.Sources.WinGet.psd1"));
        using var host = new RunspaceHost(o, new MemoryLog());
        var tooling = new Services.CatalogTooling(host);
        var info = await tooling.GetWinGetPackageInfoAsync("Google.Chrome", null, CancellationToken.None,
            Path.Combine(repo!, "tests", "AlwaysBlue.Sources.Tests", "Fixtures", "Google.Chrome"));
        Assert.NotNull(info);
        Assert.Equal("Google.Chrome", info!.Id);
        Assert.Equal("156.0.8078.48", info.Version);
        Assert.Equal("Google LLC", info.Publisher);
        Assert.Equal("https://www.google.com/chrome/", info.Homepage);
        Assert.Equal("Freeware", info.License);
        Assert.StartsWith("Chrome is the official web browser", info.Description);

        var ex = await Assert.ThrowsAsync<AlwaysBlueException>(() => tooling.GetWinGetPackageInfoAsync("Contoso.Tool", "9.9.9", CancellationToken.None,
            Path.Combine(repo!, "tests", "AlwaysBlue.Sources.Tests", "Fixtures", "Contoso.Tool")));
        Assert.Equal("AB2001", ex.Code);
        Assert.Equal(ErrorClass.Provider, ex.Class);
    }
}
