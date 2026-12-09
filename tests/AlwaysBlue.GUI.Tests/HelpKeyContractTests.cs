// The help contract (same discipline as Wrapp): every help key referenced in
// XAML or code exists in Help/HelpContent.xaml. A missing key is a XAML
// parse failure at the moment the view opens, so it is caught here instead.
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace AlwaysBlue.GUI.Tests;

public class HelpKeyContractTests
{
    private static readonly Regex Defined = new(@"x:Key=""(Help\.[A-Za-z0-9.]+)""", RegexOptions.Compiled);

    // {StaticResource Help.X}, {DynamicResource Help.X}, HelpKey="Help.X", and "Help.X" string literals in code.
    private static readonly Regex Used = new(
        @"(?:StaticResource|DynamicResource)\s+(Help\.[A-Za-z0-9.]+)|HelpKey=""(Help\.[A-Za-z0-9.]+)""|""(Help\.[A-Za-z0-9]+(?:\.[A-Za-z0-9]+)+)""",
        RegexOptions.Compiled);

    internal static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AlwaysBlue.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("AlwaysBlue.slnx not found above the test output.");
    }

    [Fact]
    public void Every_referenced_help_key_exists()
    {
        var gui = Path.Combine(RepoRoot(), "src", "AlwaysBlue.GUI");
        var defined = Defined.Matches(File.ReadAllText(Path.Combine(gui, "Help", "HelpContent.xaml")))
            .Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);

        var missing = new List<string>();
        foreach (var file in Directory.EnumerateFiles(gui, "*.*", SearchOption.AllDirectories)
                     .Where(f => (f.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                                 && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                                 && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")))
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                if (lines[i].TrimStart().StartsWith("///", StringComparison.Ordinal)) continue;
                foreach (Match m in Used.Matches(lines[i]))
                {
                    var key = m.Groups.Cast<Group>().Skip(1).First(g => g.Success).Value;
                    if (!defined.Contains(key)) missing.Add($"{Path.GetRelativePath(gui, file)}:{i + 1}  {key}");
                }
            }
        }

        Assert.True(missing.Count == 0, "Help keys referenced but not defined in HelpContent.xaml:\n" + string.Join("\n", missing));
    }

    [Fact]
    public void Help_dictionary_has_no_duplicate_keys()
    {
        var xaml = File.ReadAllText(Path.Combine(RepoRoot(), "src", "AlwaysBlue.GUI", "Help", "HelpContent.xaml"));
        var duplicates = Defined.Matches(xaml).GroupBy(m => m.Groups[1].Value).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.True(duplicates.Count == 0, "Duplicate help keys: " + string.Join(", ", duplicates));
    }
}
