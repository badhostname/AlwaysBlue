using AlwaysBlue.Catalog;
using AlwaysBlue.Services;
using Xunit;

namespace AlwaysBlue.Tests;

public class CatalogToolingTests
{
    private static CandidateView C(string version, string arch, string type, string channel, string uri)
        => new(version, uri, arch, type, channel, null, null, null, null, null, null,
            new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["Version"] = version, ["Architecture"] = arch, ["Type"] = type, ["Channel"] = channel, ["URI"] = uri, ["Size"] = "123",
            }, false);

    [Fact]
    public void DistinguishingSelect_takes_the_properties_that_vary()
    {
        var all = new[]
        {
            C("156.0", "x64", "msi", "Extended", "https://x/a.msi"),
            C("156.0", "x64", "zip", "Extended", "https://x/b.zip"),
            C("157.0", "x64", "msi", "Beta", "https://x/c.msi"),
            C("156.0", "x86", "msi", "Extended", "https://x/d.msi"),
        };
        var select = CatalogTooling.DistinguishingSelect(all, all[1]);
        Assert.Equal(3, select.Count);
        Assert.Equal("x64", select["Architecture"]);
        Assert.Equal("zip", select["Type"]);
        Assert.Equal("Extended", select["Channel"]);
        Assert.False(select.ContainsKey("Version"));
        Assert.False(select.ContainsKey("URI"));
        Assert.False(select.ContainsKey("Size"));
    }

    [Fact]
    public void DistinguishingSelect_never_pins_a_value_that_changes_every_release()
    {
        // GoogleChromeHeadlessShell: Revision differs per channel, but it is a build
        // number - a filter on it drops every future release.
        static CandidateView H(string version, string revision, string channel) =>
            new(version, $"https://x/{channel}.zip", "x64", "zip", channel, null, null, null, null, null, null,
                new Dictionary<string, string?> { ["Version"] = version, ["Revision"] = revision, ["Channel"] = channel, ["Architecture"] = "x64", ["Build"] = version.Split('.')[2] }, false);
        var all = new[] { H("141.0.7390.66", "1706539", "Stable"), H("142.0.7444.3", "1716200", "Beta"), H("143.0.7469.0", "1719001", "Dev") };
        var select = CatalogTooling.DistinguishingSelect(all, all[0]);
        Assert.Equal("Stable", Assert.Single(select).Value);
        Assert.False(select.ContainsKey("Revision"));
        Assert.False(select.ContainsKey("Build"));
    }

    [Fact]
    public void DistinguishingSelect_never_pins_dates_or_filler_values()
    {
        // GoogleChrome's Evergreen output: StartDate and EndDate differ per channel and change every release.
        static CandidateView G(string version, string channel, string start, string end) =>
            new(version, $"https://x/{channel}.zip", "x64", "zip", channel, null, null, null, null, null, null,
                new Dictionary<string, string?> { ["Version"] = version, ["Channel"] = channel, ["Architecture"] = "x64", ["Type"] = "zip", ["StartDate"] = start, ["EndDate"] = end }, false);
        var all = new[]
        {
            G("156.0.8078.48", "Extended", "2026-10-20 7:56:54 PM", "N/A"),
            G("157.0.8103.6", "Stable", "2026-10-21 6:10:00 PM", "N/A"),
            G("158.0.8120.2", "Beta", "2026-10-19 1:00:00 AM", "2026-11-02 1:00:00 AM"),
        };
        var select = CatalogTooling.DistinguishingSelect(all, all[0]);
        Assert.Equal("Extended", Assert.Single(select).Value);
    }

    [Fact]
    public void DistinguishingSelect_never_pins_a_product_code_or_a_value_that_carries_the_version()
    {
        // DYMO Connect from winget: one x64 exe per release; the rows differ only in version, ProductCode, date and
        // file name. A filter on the ProductCode matched this release and nothing after it.
        static CandidateView D(string version, string productCode) =>
            new(version, $"https://x/DCDSetup{version}-X64.exe", "x64", "exe", null, null, null, null, $"DCDSetup{version}-X64.exe", null, null,
                new Dictionary<string, string?>
                {
                    ["Version"] = version, ["Architecture"] = "x64", ["Type"] = "exe", ["Scope"] = "machine", ["ProductCode"] = productCode,
                    ["InstallerName"] = $"DCDSetup{version}-X64", ["UpgradeCode"] = "041F9580-8584-4987-9564-F76786B755BB",
                    ["PackageGuid"] = productCode.Trim('{', '}'),
                }, false);
        var all = new[]
        {
            D("1.6.4.6", "{660AEF9C-DC09-4C8F-BB44-7C49335EDF34}"),
            D("1.6.3.11", "{1D2B4C6E-8A0F-4B3D-9E1C-2F4A6B8C0D1E}"),
            D("1.6.2.9", "{9F8E7D6C-5B4A-4392-8170-6F5E4D3C2B1A}"),
        };
        Assert.Empty(CatalogTooling.DistinguishingSelect(all, all[0]));
    }

    [Fact]
    public void DistinguishingSelect_needs_no_filter_for_a_single_candidate()
        => Assert.Empty(CatalogTooling.DistinguishingSelect(new[] { C("1.0", "x64", "msi", "", "u") }, C("1.0", "x64", "msi", "", "u")));

    [Fact]
    public void DiffJson_lists_changed_leaves_by_path()
    {
        var before = """{ "App": { "Version": "24_09", "DotVersion": "24.09", "Name": "7-Zip" }, "Script": { "Packages": [ { "AppName": "7-Zip 24.09" } ] } }""";
        var after = """{ "App": { "Version": "25_01", "DotVersion": "25.01", "Name": "7-Zip" }, "Script": { "Packages": [ { "AppName": "7-Zip 25.01" } ] }, "New": true }""";
        var changes = CatalogTooling.DiffJson(before, after);
        Assert.Contains(changes, c => c.Path == "App.Version" && c.Before == "24_09" && c.After == "25_01");
        Assert.Contains(changes, c => c.Path == "Script.Packages[0].AppName" && c.After == "7-Zip 25.01");
        Assert.Contains(changes, c => c.Path == "New" && c.Before is null && c.After == "true");
        Assert.DoesNotContain(changes, c => c.Path == "App.Name");
    }

    [Fact]
    public void DiffLines_reports_changed_lines()
    {
        var changes = CatalogTooling.DiffLines("Script/InstallScript.ps1", "a\r\nmsiexec /i {{MSIFile}}\r\nc", "a\nmsiexec /i 7z.msi\nc");
        var only = Assert.Single(changes);
        Assert.Equal(2, only.Line);
        Assert.Equal("msiexec /i 7z.msi", only.After);
    }

    [Fact]
    public void Clone_is_deep_and_keeps_the_schema_line()
    {
        var e = new CatalogEntry { Schema = "../schemas/catalog-entry.schema.json", Name = "X", Source = new SourceSpec { App = "X" } };
        e.Source.Select["Architecture"] = "x64";
        var copy = e.Clone();
        copy.Source.Select["Architecture"] = "x86";
        copy.Packaging.Prepare.Keep.Add("*.mst");
        Assert.Equal("x64", e.Source.Select["Architecture"]);
        Assert.Empty(e.Packaging.Prepare.Keep);
        Assert.Equal("../schemas/catalog-entry.schema.json", copy.Schema);
    }

    [Fact]
    public void ReadAll_returns_entries_with_errors_and_unparsable_files()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ab-readall-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "Good.json"), """{ "$schema": "s.json", "Name": "Good", "Source": { "App": "Good" }, "Packaging": { "Enabled": false } }""");
            File.WriteAllText(Path.Combine(dir, "Bad.json"), """{ "Name": "Bad", "Source": { "App": "" }, "Packaging": { "Enabled": false } }""");
            File.WriteAllText(Path.Combine(dir, "Broken.json"), "{ nope");
            var files = new CatalogStore(dir).ReadAll();
            Assert.Equal(3, files.Count);
            Assert.False(files.Single(f => f.Name == "Good").HasErrors);
            Assert.Equal("s.json", files.Single(f => f.Name == "Good").Entry!.Schema);
            Assert.True(files.Single(f => f.Name == "Bad").HasErrors);
            Assert.NotNull(files.Single(f => f.Name == "Bad").Entry);
            Assert.Null(files.Single(f => f.Name == "Broken").Entry);

            // Save keeps "$schema" as the first property.
            var store = new CatalogStore(dir);
            store.Save(files.Single(f => f.Name == "Good").Entry!);
            Assert.StartsWith("{\r\n  \"$schema\": \"s.json\"", File.ReadAllText(Path.Combine(dir, "Good.json")).Replace("\r\n", "\n").Replace("\n", "\r\n"));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
