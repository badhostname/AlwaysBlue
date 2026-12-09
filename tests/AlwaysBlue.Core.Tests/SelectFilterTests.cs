using System.Text.Json;
using AlwaysBlue.Catalog;
using Xunit;

namespace AlwaysBlue.Tests;

/// <summary>
/// The policy filter's C# reading (the previews) against the table Select-AlwaysBlueCandidate is also tested with
/// (tests/Shared/select-conditions.json), so what the editor marks is what a run keeps.
/// </summary>
public class SelectFilterTests
{
    public static IEnumerable<object[]> Cases()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(TablePath()));
        foreach (var c in doc.RootElement.GetProperty("Cases").EnumerateArray())
            yield return new object[] { c.GetProperty("Name").GetString()! };
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Keeps_the_candidates_the_shared_table_expects(string name)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(TablePath()));
        var candidates = doc.RootElement.GetProperty("Candidates").EnumerateArray()
            .Select(o => (IReadOnlyDictionary<string, string?>)o.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString(), StringComparer.OrdinalIgnoreCase))
            .ToList();
        var c = doc.RootElement.GetProperty("Cases").EnumerateArray().Single(x => x.GetProperty("Name").GetString() == name);
        var select = c.TryGetProperty("Select", out var s)
            ? s.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString(), StringComparer.OrdinalIgnoreCase)
            : null;
        var where = c.TryGetProperty("Where", out var w) ? w.Deserialize<List<SelectCondition>>() : null;
        var expect = c.GetProperty("Expect").EnumerateArray().Select(v => v.GetString()).ToList();

        var kept = candidates.Where(x => SelectFilter.Matches(x, select, where)).Select(x => x["Version"]).ToList();
        Assert.Equal(expect, kept);
    }

    [Fact]
    public void Validation_names_an_unknown_operator_and_a_bad_regex()
    {
        var e = new CatalogEntry { Name = "X", AlwaysBlueId = Guid.NewGuid(), Source = new SourceSpec { App = "X" } };
        e.Source.Where = new List<SelectCondition>
        {
            new("Version", "below", "2.0"),
            new("InstallerName", "matches", "("),
            new("Version", "lt", ""),
        };
        var issues = CatalogStore.Validate(e);
        Assert.Contains(issues, i => i.FieldPath == "Source.Where[0].Op" && i.Severity == "Error" && i.Message.Contains("'below'"));
        Assert.Contains(issues, i => i.FieldPath == "Source.Where[1].Value" && i.Severity == "Error" && i.Message.StartsWith("Invalid regex"));
        Assert.Contains(issues, i => i.FieldPath == "Source.Where[2].Value" && i.Severity == "Warning");
    }

    [Fact]
    public void Validation_warns_about_a_filter_on_a_ProductCode_or_any_GUID_which_holds_the_app_on_one_release()
    {
        // Power BI's policy pinned the ProductCode of 2.159.883.0, so 2.159.1231.0 (a new ProductCode) was never taken.
        var e = new CatalogEntry { Name = "X", AlwaysBlueId = Guid.NewGuid(), Source = new SourceSpec { App = "X" } };
        e.Source.Select = new Dictionary<string, string?>
        {
            ["ProductCode"] = "{dcbbd1e2-a175-4488-a309-568a0303ba12}",
            ["ReleaseId"] = "386fa4e9-d066-497f-88ad-c16b9994ed2c",
            ["UpgradeCode"] = "{06A19F6F-68BC-44A6-B3D3-26F72DE5068D}",   // the same in every release
            ["Architecture"] = "x64",
        };
        var issues = CatalogStore.Validate(e);
        Assert.Contains(issues, i => i.FieldPath == "Source.Select.ProductCode" && i.Severity == "Warning" && i.Message.Contains("newer versions are never taken"));
        Assert.Contains(issues, i => i.FieldPath == "Source.Select.ReleaseId" && i.Severity == "Warning");
        Assert.DoesNotContain(issues, i => i.FieldPath == "Source.Select.UpgradeCode");
        Assert.DoesNotContain(issues, i => i.FieldPath == "Source.Select.Architecture");
    }

    [Fact]
    public void Where_is_left_out_of_the_file_when_empty_and_read_back_when_present()
    {
        var e = new CatalogEntry { Name = "X", Source = new SourceSpec { App = "X" } };
        Assert.DoesNotContain("\"Where\"", JsonSerializer.Serialize(e, CatalogStore.JsonOptions));
        e.Source.Where = new List<SelectCondition> { new("Type", "in") { Values = new List<string> { "msi", "exe" } } };
        var json = JsonSerializer.Serialize(e, CatalogStore.JsonOptions);
        var back = JsonSerializer.Deserialize<CatalogEntry>(json, CatalogStore.JsonOptions)!;
        var c = Assert.Single(back.Source.Where!);
        Assert.Equal(("Type", "in"), (c.Property, c.Op));
        Assert.Equal(new[] { "msi", "exe" }, c.Values);
        Assert.Null(c.Value);
        // The hashtables handed to Select-AlwaysBlueCandidate -Where.
        var h = Assert.Single(SelectFilter.ToPowerShell(back.Source.Where)!);
        Assert.Equal(new[] { "msi", "exe" }, (string[])h["Values"]!);
        Assert.Null(SelectFilter.ToPowerShell(new[] { new SelectCondition("Version", "lt", "") }));
    }

    private static string TablePath()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "AlwaysBlue.slnx"))) return Path.Combine(d.FullName, "tests", "Shared", "select-conditions.json");
        throw new DirectoryNotFoundException("the repository root (AlwaysBlue.slnx) was not found above the test folder");
    }
}
