// A policy's own checks (Integrity.Checks) and the installer version switch: what the file holds, what validation says.
using System.Text.Json;
using AlwaysBlue.Catalog;
using Xunit;

namespace AlwaysBlue.Tests;

public class IntegrityChecksTests
{
    [Fact]
    public void A_policy_without_the_new_fields_reads_as_before_and_writes_the_defaults()
    {
        var e = JsonSerializer.Deserialize<CatalogEntry>("""{ "Name": "X", "Source": { "App": "X" }, "Integrity": { "Sha256": "Required" } }""", CatalogStore.JsonOptions)!;
        Assert.Equal(InstallerVersionPolicy.Default, e.Integrity.InstallerVersion);
        Assert.Empty(e.Integrity.Checks);
        var json = JsonSerializer.Serialize(e, CatalogStore.JsonOptions);
        Assert.Contains("\"InstallerVersion\": \"Default\"", json);
        Assert.DoesNotContain("MsiVersion", json);
    }

    [Theory]
    [InlineData("Required", InstallerVersionPolicy.Default)]   // it meant "an MSI must match", which Default still does
    [InlineData("Warn", InstallerVersionPolicy.Warn)]
    [InlineData("Ignore", InstallerVersionPolicy.Ignore)]
    public void The_old_MsiVersion_name_is_read_and_written_back_as_InstallerVersion(string old, InstallerVersionPolicy expected)
    {
        var e = JsonSerializer.Deserialize<CatalogEntry>($$"""{ "Name": "X", "Source": { "App": "X" }, "Integrity": { "MsiVersion": "{{old}}" } }""", CatalogStore.JsonOptions)!;
        Assert.Equal(expected, e.Integrity.InstallerVersion);
        var json = JsonSerializer.Serialize(e, CatalogStore.JsonOptions);
        Assert.Contains($"\"InstallerVersion\": \"{expected}\"", json);
        Assert.DoesNotContain("MsiVersion", json);
    }

    [Fact]
    public void Checks_round_trip_and_validation_names_what_is_missing()
    {
        var e = new CatalogEntry { Name = "Chrome", AlwaysBlueId = Guid.NewGuid(), Source = new SourceSpec { App = "GoogleChrome" }, Packaging = new PackagingSpec { Enabled = false } };
        e.Integrity.InstallerVersion = InstallerVersionPolicy.Ignore;
        e.Integrity.Checks.Add(new IntegrityCheck { Do = IntegrityCheckAction.TextVersion, Archive = "*.zip", In = "VERSION.file", Pattern = @"(\d+(\.\d+){3})", OnMismatch = MismatchAction.Adopt });
        e.Integrity.Checks.Add(new IntegrityCheck { Do = IntegrityCheckAction.Hash, Archive = "*.zip", In = "Installers/setup.msi", Value = new string('a', 64) });
        var back = JsonSerializer.Deserialize<CatalogEntry>(JsonSerializer.Serialize(e, CatalogStore.JsonOptions), CatalogStore.JsonOptions)!;
        Assert.Equal(2, back.Integrity.Checks.Count);
        Assert.Equal(MismatchAction.Adopt, back.Integrity.Checks[0].OnMismatch);
        Assert.Equal("VERSION.file", back.Integrity.Checks[0].In);
        Assert.Equal(InstallerVersionPolicy.Ignore, back.Integrity.InstallerVersion);
        Assert.DoesNotContain(CatalogStore.Validate(back), i => i.Severity == "Error");

        e.Integrity.Checks.Clear();
        e.Integrity.Checks.Add(new IntegrityCheck { Do = IntegrityCheckAction.TextVersion, Archive = "*.zip" });            // no In
        e.Integrity.Checks.Add(new IntegrityCheck { Do = IntegrityCheckAction.TextVersion, In = "v.txt", Pattern = "(" });  // bad regex
        e.Integrity.Checks.Add(new IntegrityCheck { Do = IntegrityCheckAction.Hash, In = "x", Value = "nope" });            // not a hash
        e.Integrity.Checks.Add(new IntegrityCheck { Do = IntegrityCheckAction.Script });                                   // nothing to run
        e.Integrity.Checks.Add(new IntegrityCheck { Do = IntegrityCheckAction.Signature, In = "x", OnMismatch = MismatchAction.Adopt });
        var issues = CatalogStore.Validate(e);
        Assert.Contains(issues, i => i.FieldPath == "Integrity.Checks[0]" && i.Message.Contains("needs In"));
        Assert.Contains(issues, i => i.FieldPath == "Integrity.Checks[1]" && i.Message.Contains("regex"));
        Assert.Contains(issues, i => i.FieldPath == "Integrity.Checks[2]" && i.Message.Contains("SHA-256"));
        Assert.Contains(issues, i => i.FieldPath == "Integrity.Checks[3]" && i.Message.Contains("Inline or File"));
        Assert.Contains(issues, i => i.FieldPath == "Integrity.Checks[4]" && i.Severity == "Warning");

        e.Integrity.Checks.Clear();
        e.Integrity.Sha256 = Sha256Policy.Ignore;
        e.Integrity.Authenticode = AuthenticodePolicy.None;
        Assert.Contains(CatalogStore.Validate(e), i => i.FieldPath == "Integrity.Sha256" && i.Message.Contains("Neither"));
    }
}
