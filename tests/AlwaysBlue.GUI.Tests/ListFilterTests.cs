using System.Windows.Input;
using AlwaysBlue.Catalog;
using AlwaysBlue.Models;
using AlwaysBlue.Services;
using AlwaysBlue.State;
using AlwaysBlue.ViewModels;
using AlwaysBlue.Views;
using Xunit;

namespace AlwaysBlue.GUI.Tests;

/// <summary>The Catalog's and Apps' search (every column), conditions and source bar: no window needed.</summary>
public class ListFilterTests
{
    private static ManifestEntry Entry(string name, string id, string source, bool fragile = false, string? policy = null)
        => new(name, id, source, "https://vendor.example/", fragile, false, source == CatalogSource.WinGetSource ? "" : $@"C:\m\{id}.json",
            source == CatalogSource.WinGetSource ? "" : "{}")
        { PolicyName = policy };

    private static readonly ManifestEntry Chrome = Entry("Google Chrome Enterprise", "GoogleChrome", CatalogSource.EvergreenSource, policy: "GoogleChrome");
    private static readonly ManifestEntry Zoom = Entry("Zoom Workplace", "Zoom", CatalogSource.EvergreenSource, fragile: true);
    private static readonly ManifestEntry Sample = Entry("AlwaysBlue sample", "AlwaysBlueSample", CatalogSource.AlwaysBlueSource);
    private static readonly ManifestEntry WinChrome = Entry("Google Chrome", "Google.Chrome", CatalogSource.WinGetSource);
    private static readonly ManifestEntry[] All = { Chrome, Zoom, Sample, WinChrome };

    private static string[] Shown(CatalogFilter f, string search) => All.Where(e => f.Matches(e, search)).Select(e => e.Application).ToArray();

    [Fact]
    public void By_default_the_catalog_lists_every_source_and_searches_every_column()
    {
        var f = new CatalogFilter();
        Assert.False(f.ByColumn.IsActive);
        Assert.Equal(CatalogScope.All, f.Scope);
        Assert.Equal(new[] { "GoogleChrome", "Zoom", "AlwaysBlueSample", "Google.Chrome" }, Shown(f, ""));
        Assert.Equal(new[] { "GoogleChrome", "Google.Chrome" }, Shown(f, "chrome"));
        Assert.Equal(new[] { "GoogleChrome", "Google.Chrome" }, Shown(f, "  google  chrome "));
        // Every column counts: the source, the policy using it, the link.
        Assert.Equal(new[] { "Google.Chrome" }, Shown(f, "winget"));
        Assert.Equal(new[] { "GoogleChrome" }, Shown(f, "googlechrome enterprise"));
        Assert.Equal(4, Shown(f, "vendor.example").Length);
        Assert.Empty(Shown(f, "chrome zoom"));
    }

    [Fact]
    public void The_source_bar_lists_one_source_and_counts_the_matches_of_each()
    {
        var f = new CatalogFilter { Scope = CatalogScope.Custom };
        Assert.Equal(new[] { "AlwaysBlueSample" }, Shown(f, ""));
        f.Scope = CatalogScope.WinGet;
        Assert.Equal(new[] { "Google.Chrome" }, Shown(f, ""));
        Assert.Empty(Shown(f, "zoom"));

        // The numbers ignore the chosen source: they say where else the search finds something.
        Assert.Equal(new SourceCounts(2, 1, 1), f.Count(All, ""));
        var chrome = f.Count(All, "chrome");
        Assert.Equal((1, 0, 1, 2), (chrome.Evergreen, chrome.Custom, chrome.WinGet, chrome.All));
        Assert.Equal(1, chrome[CatalogScope.WinGet]);
        // ... and the column conditions.
        f.ByColumn.Set(new[] { new ColumnCondition("fragile", "eq", "no") });
        Assert.Equal(new SourceCounts(1, 1, 1), f.Count(All, ""));
    }

    [Fact]
    public void What_the_old_pane_did_is_a_condition_now()
    {
        var f = new CatalogFilter();
        // "Only apps in Apps" and "Hide fragile apps".
        f.ByColumn.Set(new[] { new ColumnCondition("inApps", "exists") });
        Assert.Equal(new[] { "GoogleChrome" }, Shown(f, ""));
        Assert.Empty(Shown(f, "zoom"));
        f.ByColumn.Set(new[] { new ColumnCondition("fragile", "ne", "yes") });
        Assert.Equal(new[] { "GoogleChrome", "AlwaysBlueSample", "Google.Chrome" }, Shown(f, ""));
        // "Search in ID" with "Exact": a condition on the ID column.
        f.ByColumn.Set(new[] { new ColumnCondition("id", "eq", "googlechrome") });
        Assert.Equal(new[] { "GoogleChrome" }, Shown(f, ""));
        f.ByColumn.Clear();
        Assert.Equal(4, Shown(f, "").Length);
    }

    [Fact]
    public void A_change_raises_Changed_once()
    {
        var f = new CatalogFilter();
        var changes = 0;
        f.Changed += () => changes++;
        f.Scope = CatalogScope.WinGet;
        f.Scope = CatalogScope.WinGet; // unchanged
        f.ByColumn.Set(new[] { new ColumnCondition("name", "contains", "x") });
        Assert.Equal(2, changes);
    }
    // ---------------- Apps ----------------

    private static AppRow Row(string name, ProviderKind provider, string app, bool enabled = true, AppState? state = null, bool valid = true)
        => new()
        {
            Name = name,
            Path = $@"C:\catalog\{name}.json",
            Entry = valid ? new CatalogEntry { Name = name, DisplayName = name + " app", Enabled = enabled, Source = new SourceSpec { Provider = provider, App = app } } : null,
            State = state,
        };

    private static readonly AppRow Seven = Row("7zip", ProviderKind.Evergreen, "7zip", state: new AppState { LastCheckUtc = DateTimeOffset.UtcNow });
    private static readonly AppRow Npp = Row("NotepadPlusPlus", ProviderKind.Evergreen, "NotepadPlusPlus", state: new AppState { LastErrorCode = "AB2003" });
    private static readonly AppRow Win = Row("7zipWinGet", ProviderKind.WinGet, "7zip.7zip");
    private static readonly AppRow Off = Row("1Password", ProviderKind.Evergreen, "1Password", enabled: false);
    private static readonly AppRow Broken = Row("Broken", ProviderKind.Evergreen, "x", valid: false);
    private static readonly AppRow[] Rows = { Seven, Npp, Win, Off, Broken };

    private static string[] Shown(AppsFilter f, string search) => Rows.Where(r => f.Matches(r, search)).Select(r => r.Name).ToArray();

    [Fact]
    public void Needs_attention_is_one_condition_on_the_status_column()
    {
        Assert.Equal(new[] { "Succeeded", "Failed", "Never run", "Disabled", "Invalid" }, Rows.Select(r => r.Status));
        var f = new AppsFilter();
        Assert.Equal(5, Shown(f, "").Length);
        f.NeedsAttention();
        Assert.Equal(new[] { "NotepadPlusPlus", "Broken" }, Shown(f, ""));
        Assert.Equal("Status is one of (\"Failed\", \"Degraded\", \"Invalid\")", f.ByColumn.Text);
        f.ByColumn.Set(new[] { new ColumnCondition("source", "ne", "winget"), new ColumnCondition("status", "ne", "Disabled", "and") });
        Assert.Equal(new[] { "7zip", "NotepadPlusPlus", "Broken" }, Shown(f, ""));
        f.ByColumn.Clear();
        Assert.Equal(5, Shown(f, "").Length);
    }

    [Fact]
    public void A_new_version_not_taken_yet_is_a_status_and_one_condition_on_its_own_column()
    {
        // Home's "new versions not taken" (StatusSummary): enabled, no error, the last check saw more than the current version.
        var now = DateTimeOffset.UtcNow;
        var fresh = Row("Zoom", ProviderKind.Evergreen, "Zoom", state: new AppState { LastCheckUtc = now, CurrentVersion = "6.0", LastSeenVersion = "6.1" });
        var taken = Row("PuTTY", ProviderKind.Evergreen, "PuTTY", state: new AppState { LastCheckUtc = now, CurrentVersion = "0.83", LastSeenVersion = "0.83" });
        var failed = Row("Chrome", ProviderKind.Evergreen, "GoogleChrome", state: new AppState { LastCheckUtc = now, LastSeenVersion = "141", LastErrorCode = "AB3005" });
        var off = Row("Zotero", ProviderKind.Evergreen, "Zotero", enabled: false, state: new AppState { LastCheckUtc = now, LastSeenVersion = "7.0" });
        var rows = new[] { fresh, taken, failed, off, Broken };
        Assert.Equal(new[] { "New version", "Succeeded", "Failed", "Disabled", "Invalid" }, rows.Select(r => r.Status));
        Assert.Equal(new[] { true, false, false, false, false }, rows.Select(r => r.HasNewVersion));
        Assert.Contains("found 6.1, not taken yet", fresh.StatusDetail);
        Assert.Contains("New version", AppsFilter.Statuses);

        var f = new AppsFilter();
        f.NewVersions();
        Assert.Equal(new[] { "Zoom" }, rows.Where(r => f.Matches(r, "")).Select(r => r.Name));
        Assert.Equal("New version waiting is \"yes\"", f.ByColumn.Text);
        f.ByColumn.Clear();
        Assert.Equal(new[] { "Zoom" }, rows.Where(r => f.Matches(r, "new version")).Select(r => r.Name));
    }

    [Fact]
    public void Apps_search_looks_in_every_column()
    {
        var f = new AppsFilter();
        Assert.Equal(new[] { "NotepadPlusPlus" }, Shown(f, "notepad failed"));
        Assert.Equal(new[] { "7zipWinGet" }, Shown(f, "winget"));
        Assert.Equal(new[] { "7zipWinGet" }, Shown(f, "7zip.7zip"));
        Assert.Equal(new[] { "NotepadPlusPlus" }, Shown(f, "AB2003"));
        Assert.Equal(new[] { "1Password" }, Shown(f, "1password app"));
        Assert.Equal(new[] { "Broken" }, Shown(f, "invalid"));
    }
    // ---------------- small rules ----------------

    [Theory]
    [InlineData("Succeeded", StatusTone.Success)]
    [InlineData("Failed", StatusTone.Error)]
    [InlineData("Invalid", StatusTone.Error)]
    [InlineData("Degraded", StatusTone.Warning)]
    [InlineData("Paused", StatusTone.Warning)]
    [InlineData("Running", StatusTone.Running)]
    [InlineData("In progress", StatusTone.Running)]
    [InlineData("Never run", StatusTone.Info)]
    [InlineData("Disabled", StatusTone.Neutral)]
    [InlineData(null, StatusTone.Neutral)]
    public void Each_status_word_has_one_tone(string? status, StatusTone tone)
    {
        Assert.Equal(tone, StatusTones.For(status));
        Assert.False(string.IsNullOrEmpty(StatusTones.Glyph(tone)));
        Assert.Equal($"Status{tone}BgBrush", StatusTones.BackgroundKey(tone));
    }

    [Fact]
    public void Typing_a_character_goes_to_the_search_but_space_enter_and_shortcuts_do_not()
    {
        Assert.True(TypeToSearch_IsSearchText("g", ModifierKeys.None));
        Assert.True(TypeToSearch_IsSearchText("7", ModifierKeys.Shift));
        Assert.False(TypeToSearch_IsSearchText(" ", ModifierKeys.None));
        Assert.False(TypeToSearch_IsSearchText("\r", ModifierKeys.None));
        Assert.False(TypeToSearch_IsSearchText("c", ModifierKeys.Control));
        Assert.False(TypeToSearch_IsSearchText("", ModifierKeys.None));

        static bool TypeToSearch_IsSearchText(string text, ModifierKeys m) => AlwaysBlue.Helpers.TypeToSearch.IsSearchText(text, m);
    }

    [Fact]
    public void Ctrl_and_a_digit_open_the_views_in_rail_order()
    {
        Assert.Equal(NavigationSection.Home, MainWindow.ShortcutSection(Key.D1, ModifierKeys.Control));
        Assert.Equal(NavigationSection.Catalog, MainWindow.ShortcutSection(Key.D2, ModifierKeys.Control));
        Assert.Equal(NavigationSection.Apps, MainWindow.ShortcutSection(Key.NumPad3, ModifierKeys.Control));
        Assert.Equal(NavigationSection.Runs, MainWindow.ShortcutSection(Key.D4, ModifierKeys.Control));
        Assert.Equal(NavigationSection.Activity, MainWindow.ShortcutSection(Key.D5, ModifierKeys.Control));
        Assert.Equal(NavigationSection.Settings, MainWindow.ShortcutSection(Key.D8, ModifierKeys.Control));
        Assert.Null(MainWindow.ShortcutSection(Key.D9, ModifierKeys.Control));
        Assert.Null(MainWindow.ShortcutSection(Key.D2, ModifierKeys.None));
        Assert.Null(MainWindow.ShortcutSection(Key.D2, ModifierKeys.Control | ModifierKeys.Shift));
    }
}
