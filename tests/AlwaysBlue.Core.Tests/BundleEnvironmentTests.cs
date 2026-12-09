// Tenants, sites and domains come from alwaysblue.json and from the bundles
// the policies use; the union is what the GUI signs into and edits.
using System.Text.Json;
using AlwaysBlue.Catalog;
using AlwaysBlue.Config;
using Xunit;

namespace AlwaysBlue.Tests;

public sealed class BundleEnvironmentTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ab-env-" + Guid.NewGuid().ToString("N"));

    public BundleEnvironmentTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch (IOException) { } }

    // The shape of the user's Chrome bundle: keyed sections with a "Comment" string beside the entries.
    private const string WrappConfig = """
    {
      "App": { "Name": "Chrome Enterprise" },
      "IntuneTenant": {
        "Comment": "tenants",
        "bfb009f8-0000-0000-0000-000000000dev": { "Comment": "Intune Tenant for Parlissi (TenantDev)", "Domain": "DEV.DOMAIN.COM", "ClientID": "", "AuthFlow": "Interactive", "CertThumbprint": "", "Architecture": "x64", "MinimumSupportedWindowsRelease": "W11_21H2", "IntuneWinPath": "\\\\DEVSHARE\\", "ScopeTags": "" },
        "d35fe7ad-0000-0000-0000-00000000prod": { "Comment": "Intune Tenant for Prod", "Domain": "PROD.DOMAIN.COM", "ClientID": "11111111-aaaa-bbbb-cccc-000000000001", "AuthFlow": "ClientCert", "CertThumbprint": "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", "Architecture": "x64", "ScopeTags": ["Workplace"] }
      },
      "SCCMSite": {
        "Comment": "sites",
        "CB1": { "Comment": "SCCM site for Tenantdev", "AppFolder": "CB1:\\Application", "DeploymentGroups": ["SDE Internal", "SDE INSA DMZ"] },
        "PCB": { "AppFolder": "PCB:\\Application", "DeploymentGroups": "Internal" }
      },
      "Domain": {
        "DEV.DOMAIN.COM": { "isDistPath": "\\\\DEVSHARE\\SCCM Packages\\Srv-apps", "AppFolder": "Google\\Chrome_Enterprise", "TagFolder": "\\\\DEVSHARE\\SCCM Packages\\Tag" }
      }
    }
    """;

    private string Bundle(string name, string json)
    {
        var dir = Path.Combine(_root, name, "Script");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Config.json"), json);
        return Path.Combine(_root, name);
    }

    [Fact]
    public void Reads_both_tenants_sites_and_domains_from_a_wrapp_bundle()
    {
        var env = BundleEnvironment.Read(Bundle("chrome", WrappConfig));
        Assert.Equal(2, env.Tenants.Count);
        var dev = env.Tenants[0];
        Assert.Equal("bfb009f8-0000-0000-0000-000000000dev", dev.Key);
        Assert.Equal("Intune Tenant for Parlissi (TenantDev)", dev.Name);
        Assert.Equal("Interactive", dev.AuthFlow);
        Assert.Null(dev.ClientId);
        var prod = env.Tenants[1];
        Assert.Equal("ClientCert", prod.AuthFlow);
        Assert.Equal("11111111-aaaa-bbbb-cccc-000000000001", prod.ClientId);
        Assert.Equal(new[] { "Workplace" }, prod.ScopeTags);
        Assert.Equal(2, env.Sites.Count);
        Assert.Equal(new[] { "SDE Internal", "SDE INSA DMZ" }, env.Sites[0].DeploymentGroups);
        Assert.Equal(new[] { "Internal" }, env.Sites[1].DeploymentGroups);
        var domain = Assert.Single(env.Domains);
        Assert.Equal(@"\\DEVSHARE\SCCM Packages\Srv-apps", domain.IsDistPath);
    }

    [Fact]
    public void Collect_merges_config_and_bundle_entries_by_key_with_the_config_winning()
    {
        var bundle = Bundle("chrome", WrappConfig);
        var cfg = new AlwaysBlueConfig();
        cfg.Tenants.Add(new TenantConfig { Key = "D35FE7AD-0000-0000-0000-00000000PROD", Name = "HoC", AuthFlow = "Interactive" });
        var chrome = new CatalogEntry { Name = "GoogleChrome", Source = new SourceSpec { App = "GoogleChrome" }, Packaging = new PackagingSpec { TemplateBundle = bundle } };
        var other = new CatalogEntry { Name = "7zip", Source = new SourceSpec { App = "7zip" }, Packaging = new PackagingSpec { TemplateBundle = Path.Combine(_root, "missing") } };

        var known = BundleEnvironment.Collect(cfg, new[] { chrome, other });

        Assert.Equal(2, known.Tenants.Count);
        var prod = known.Tenants.Single(t => t.Tenant.Key.Equals("d35fe7ad-0000-0000-0000-00000000prod", StringComparison.OrdinalIgnoreCase));
        Assert.True(prod.InConfig);
        Assert.Equal("HoC", prod.Tenant.Name);                       // the configuration's name wins
        Assert.Equal("Interactive", prod.Tenant.AuthFlow);           // and its flow
        Assert.Equal("11111111-aaaa-bbbb-cccc-000000000001", prod.Tenant.ClientId); // the bundle fills what was empty
        Assert.Equal(2, prod.Sources.Count);
        var dev = known.Tenants.Single(t => t.Tenant.Key.EndsWith("dev"));
        Assert.False(dev.InConfig);
        Assert.Equal("bundle of GoogleChrome", dev.Sources.Single().ToString());
        Assert.Empty(known.Notes);                                   // a missing template folder is simply not a bundle

        // A run of Chrome meets both of its bundle's tenants; 7zip (no bundle) meets the configured ones.
        Assert.Equal(2, known.TenantsFor(chrome).Count);
        Assert.Single(known.TenantsFor(other));
        chrome.Publish.Intune.Tenants.Add("d35fe7ad-0000-0000-0000-00000000prod");
        Assert.Single(known.TenantsFor(chrome));
    }

    [Fact]
    public void Saving_the_config_keeps_the_schema_line_and_the_notes_first()
    {
        var path = Path.Combine(_root, "alwaysblue.json");
        File.WriteAllText(path, """
        {
          "$schema": "./schemas/alwaysblue.schema.json",
          "_comment": ["keep me", "and me"],
          "Paths": { "DataRoot": "C:\\AB" },
          "Tenants": [ { "Key": "00000000-0000-0000-0000-000000000000", "Name": "HoC", "AuthFlow": "Interactive" } ]
        }
        """);
        var cfg = AlwaysBlueConfig.Load(path);
        cfg.Tenants[0].Name = "House";
        cfg.Tenants.Add(new TenantConfig { Key = "11111111-1111-1111-1111-111111111111", Name = "Lab", AuthFlow = "DeviceCode" });
        cfg.Save(path);

        var text = File.ReadAllText(path);
        Assert.StartsWith("{\r\n  \"$schema\": \"./schemas/alwaysblue.schema.json\",\r\n  \"_comment\": [", text.Replace("\n", "\r\n").Replace("\r\r", "\r"));
        using var doc = JsonDocument.Parse(text);
        Assert.Equal(2, doc.RootElement.GetProperty("Tenants").GetArrayLength());
        Assert.Equal("House", doc.RootElement.GetProperty("Tenants")[0].GetProperty("Name").GetString());
        Assert.Equal("C:\\AB", doc.RootElement.GetProperty("Paths").GetProperty("DataRoot").GetString());
        Assert.False(doc.RootElement.GetProperty("Paths").TryGetProperty("CatalogPath", out _)); // nulls are not written
        Assert.Equal(2, AlwaysBlueConfig.Load(path).Tenants.Count);
    }
}
