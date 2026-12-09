using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AlwaysBlue.Catalog;
using AlwaysBlue.Helpers;
using AlwaysBlue.Services;
using AlwaysBlue.State;
using AlwaysBlue.ViewModels;
using AlwaysBlue.Views;
using Xunit;
using Xunit.Abstractions;

namespace AlwaysBlue.GUI.Tests;

/// <summary>Filter by column (ported from Unwrapped): the operators, and/or, the value picker's values, both lists, the dialog's content and the header menu.</summary>
public class ColumnFilterTests
{
    private readonly ITestOutputHelper _out;
    public ColumnFilterTests(ITestOutputHelper output) => _out = output;

    [Theory]
    [InlineData("Google Chrome", "contains", "chrome", true)]
    [InlineData("Google Chrome", "eq", "google chrome", true)]
    [InlineData("Google Chrome", "ne", "google chrome", false)]
    [InlineData("Google Chrome", "startsWith", "goo", true)]
    [InlineData("Google Chrome", "endsWith", "rome", true)]
    [InlineData("Google Chrome", "matches", "^goo.*me$", true)]
    [InlineData("Google Chrome", "matches", "(", false)]
    [InlineData("26.10", "gt", "26.9", true)]
    [InlineData("1.10", "gt", "1.9", true)]
    [InlineData("157.0.8103.15", "ge", "157.0.8103.15", true)]
    [InlineData("156.0.8078.48", "lt", "157", true)]
    [InlineData("12", "gt", "9", true)]
    [InlineData("2026-10-28 09:00", "le", "2026-10-30", true)]
    [InlineData("2026-11-02 09:00", "le", "2026-10-30", false)]
    [InlineData("x", "exists", null, true)]
    [InlineData("", "exists", null, false)]
    [InlineData("", "notExists", null, true)]
    [InlineData(null, "contains", "a", false)]
    [InlineData(null, "ne", "a", true)]
    public void The_operators_compare_as_documented(string? actual, string op, string? expected, bool result)
        => Assert.Equal(result, FilterOps.Compare(actual, op, expected));

    [Fact]
    public void Is_one_of_matches_any_ticked_value_and_is_none_of_the_rest()
    {
        var set = new HashSet<string>(new[] { "winget", "Evergreen" }, StringComparer.OrdinalIgnoreCase);
        Assert.True(FilterOps.Compare("WINGET", "in", null, set));
        Assert.False(FilterOps.Compare("Custom", "in", null, set));
        Assert.True(FilterOps.Compare("Custom", "notIn", null, set));
        Assert.True(FilterOps.Compare(null, "notIn", null, set));
        Assert.Throws<InvalidOperationException>(() => FilterOps.Compare("x", "nope", "y"));
        Assert.Equal(14, FilterOps.All.Count);
        Assert.Equal("is one of", FilterOps.Label("in"));
    }

    private sealed record Row(string Name, string Source, string Version);

    private static readonly ListColumn<Row>[] Columns =
    {
        new("name", "Name", r => r.Name), new("source", "Source", r => r.Source), new("version", "Version", r => r.Version),
    };

    private static readonly Row[] Rows =
    {
        new("Google Chrome", "Evergreen", "157.0.8103.15"), new("Google.Chrome", "winget", "157.0.8103.15"),
        new("7-Zip", "Evergreen", "26.05"), new("Notepad++", "Chocolatey", "8.9.8.1"), new("VLC", "winget", ""),
    };

    [Fact]
    public void Conditions_join_with_and_binding_tighter_than_or_and_describe_themselves()
    {
        var f = new ColumnFilter<Row>(Columns);
        Assert.True(Rows.All(f.Matches));
        f.Set(new[]
        {
            new ColumnCondition("source", "eq", "Evergreen"),
            new ColumnCondition("version", "lt", "100", "and"),
            new ColumnCondition("source", "in", Join: "or", Values: new[] { "Chocolatey" }),
        });
        Assert.Equal(new[] { "7-Zip", "Notepad++" }, Rows.Where(f.Matches).Select(r => r.Name));
        Assert.Equal("Source is \"Evergreen\" and Version less than \"100\" or Source is one of (\"Chocolatey\")", f.Text);
        Assert.Equal("3", f.BadgeText);
        Assert.Equal(3, f.Chips.Count);
        Assert.Null(f.Chips[0].Join);
        Assert.Equal("or", f.Chips[2].Join);
        Assert.Equal("Chocolatey", f.Chips[2].Value);

        // A condition with nothing to compare, or on an unknown column, is dropped; the first one's join is ignored.
        f.Set(new[]
        {
            new ColumnCondition("source", "in", Join: "or", Values: Array.Empty<string>()),
            new ColumnCondition("nope", "eq", "x"),
            new ColumnCondition("name", "contains", "", "and"),
            new ColumnCondition("version", "notExists", Join: "or"),
        });
        Assert.Single(f.Conditions);
        Assert.Null(f.Conditions[0].Join);
        Assert.Equal(new[] { "VLC" }, Rows.Where(f.Matches).Select(r => r.Name));
        f.Clear();
        Assert.False(f.IsActive);
        Assert.Null(f.Text);
    }

    [Fact]
    public void Many_ticked_values_stay_one_pill()
    {
        var f = new ColumnFilter<Row>(Columns);
        f.Set(new[] { new ColumnCondition("source", "in", Values: new[] { "a", "b", "c" }) });
        Assert.Equal("3 values", f.Chips.Single().Value);
        Assert.Equal("is one of", f.Chips.Single().Op);
    }

    [Fact]
    public void The_value_picker_lists_every_value_the_column_holds_with_counts()
    {
        var f = new ColumnFilter<Row>(Columns);
        var values = f.Distinct(Rows, "source");
        Assert.Equal(new[] { "Chocolatey", "Evergreen", "winget" }, values.Select(v => v.Value));
        Assert.Equal(new[] { 1, 2, 2 }, values.Select(v => v.Count));
        // Blank cells are not a value (is empty is for them), and case variants merge to the first spelling.
        var versions = ColumnValueTally.From(new[] { "1.0", "", null, "1.0", "A", "a" });
        Assert.Equal(new[] { ("1.0", 2), ("A", 2) }, versions.Select(v => (v.Value, v.Count)));
        var picks = ColumnFilterDialog.Picks(values, new[] { "WINGET" });
        Assert.True(picks.Single(p => p.Value == "winget").IsChecked);
        Assert.Equal("Evergreen   (2)", picks.Single(p => p.Value == "Evergreen").Label);
    }

    [Fact]
    public void The_conditions_are_remembered_per_list()
    {
        var store = ViewPrefs.StorePath;
        ViewPrefs.StorePath = Path.Combine(Path.GetTempPath(), $"ab-viewprefs-{Guid.NewGuid():N}.json");
        try
        {
            var first = new ColumnFilter<Row>(Columns, "Test.Conditions");
            first.Set(new[] { new ColumnCondition("source", "in", Values: new[] { "winget" }) });
            var again = new ColumnFilter<Row>(Columns, "Test.Conditions");
            Assert.Equal("source", again.Conditions.Single().Column);
            Assert.Equal(new[] { "winget" }, again.Conditions.Single().ValueList);
            Assert.Equal(2, Rows.Count(again.Matches));
            // A list without a key (the tests' own filters) never touches the store.
            Assert.False(new ColumnFilter<Row>(Columns).IsActive);
        }
        finally
        {
            try { File.Delete(ViewPrefs.StorePath); } catch (IOException) { }
            ViewPrefs.StorePath = store;
        }
    }

    private static ManifestEntry Entry(string name, string id, string source, bool fragile = false)
        => new(name, id, source, "https://vendor.example/", fragile, false, "", "");

    [Fact]
    public void The_Catalog_and_Apps_filters_apply_the_column_conditions_and_the_source_bar_counts_them()
    {
        var catalog = new CatalogFilter();
        var entries = new[]
        {
            Entry("Google Chrome", "GoogleChrome", CatalogSource.EvergreenSource), Entry("Zoom", "Zoom", CatalogSource.EvergreenSource, fragile: true),
            Entry("Google Chrome", "Google.Chrome", CatalogSource.WinGetSource), Entry("Sample", "AlwaysBlueSample", CatalogSource.AlwaysBlueSource),
        };
        var changes = 0;
        catalog.Changed += () => changes++;
        catalog.ByColumn.Set(new[] { new ColumnCondition("fragile", "eq", "no"), new ColumnCondition("name", "contains", "google", "and") });
        Assert.Equal(1, changes);
        Assert.Equal(new[] { "GoogleChrome", "Google.Chrome" }, entries.Where(e => catalog.Matches(e, "")).Select(e => e.Application));
        Assert.Equal(new SourceCounts(1, 0, 1), catalog.Count(entries, ""));
        Assert.Equal(new[] { "Custom", "Evergreen", "winget" }, catalog.ByColumn.Distinct(entries, "source").Select(v => v.Value));

        var apps = new AppsFilter();
        AppRow App(string name, AppState? state) => new() { Name = name, Path = $@"C:\c\{name}.json", Entry = new CatalogEntry { Name = name, Enabled = true, Source = new SourceSpec { App = name } }, State = state };
        var rows = new[]
        {
            App("A", new AppState { LastCheckUtc = DateTimeOffset.UtcNow, CurrentVersion = "1.10" }),
            App("B", new AppState { LastErrorCode = "AB2003", CurrentVersion = "1.9" }),
            App("C", null),
        };
        apps.ByColumn.Set(new[] { new ColumnCondition("status", "in", Values: new[] { "Failed", "Never run" }) });
        Assert.Equal(new[] { "B", "C" }, rows.Where(r => apps.Matches(r, "")).Select(r => r.Name));
        apps.ByColumn.Set(new[] { new ColumnCondition("version", "gt", "1.9") });
        Assert.Equal(new[] { "A" }, rows.Where(r => apps.Matches(r, "")).Select(r => r.Name));
        Assert.Contains(AppsFilter.AppsColumns, c => c.Key == "evalGroup");
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var d in Descendants<T>(child)) yield return d;
        }
    }

    [Fact]
    public void The_dialog_reopens_on_the_conditions_and_a_header_starts_one_on_its_column()
    {
        UiThread.Run(() =>
        {
            var columns = Columns.Select(c => new ColumnFilterDialog.Column(c.Key, c.Header)).ToList();
            var f = new ColumnFilter<Row>(Columns);
            var active = new[] { new ColumnCondition("name", "contains", "chrome"), new ColumnCondition("version", "ge", "100", "or") };
            var form = ColumnFilterDialog.Build(columns, active, key => f.Distinct(Rows, key), startColumn: "source");
            Assert.Equal(3, form.RowCount);
            var host = new Border { Width = 820, Padding = new Thickness(16), Child = form.Host };
            host.SetResourceReference(Border.BackgroundProperty, "CardBgBrush");
            var errors = UiThread.Render(host, "column-filter-dialog", width: 860, height: 360, whileShown: v =>
            {
                var ops = Descendants<ComboBox>(v).Where(c => System.Windows.Automation.AutomationProperties.GetAutomationId(c) == "FilterOp").ToList();
                Assert.Equal(3, ops.Count);
                // The source column holds three values: the new condition starts as "is one of", with its picker button.
                Assert.Equal("in", ops[2].SelectedValue);
                var pickers = Descendants<Button>(v).Where(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "FilterValues").ToList();
                Assert.Equal(Visibility.Visible, pickers[2].Visibility);
                Assert.Equal(Visibility.Collapsed, pickers[0].Visibility);
            });
            Assert.Empty(UiThread.PathErrors(errors));
            // Nothing ticked yet: the header's condition is not read back; the two in force are.
            var read = form.Read();
            Assert.Equal(2, read.Count);
            Assert.Equal("or", read[1].Join);
            Assert.Equal("100", read[1].Value);
        });
    }

    [Fact]
    public void A_column_header_offers_to_filter_by_that_column()
    {
        UiThread.Run(() =>
        {
            var command = new CommunityToolkit.Mvvm.Input.RelayCommand<string?>(_ => { });
            var clear = new CommunityToolkit.Mvvm.Input.RelayCommand(() => { });
            var grid = new DataGrid();
            ColumnHeaderFilter.SetCommand(grid, command);
            ColumnHeaderFilter.SetClearCommand(grid, clear);
            var source = new DataGridTextColumn { Header = "Source" };
            ColumnHeaderFilter.SetKey(source, "source");
            var menu = ColumnHeaderFilter.MenuFor(grid, source)!;
            Assert.Equal(new[] { "Filter by Source…", "Filter by column…" }, menu.Items.OfType<MenuItem>().Select(i => (string)i.Header));
            Assert.Equal("source", menu.Items.OfType<MenuItem>().First().CommandParameter);
            ColumnHeaderFilter.SetIsActive(grid, true);
            Assert.Contains(ColumnHeaderFilter.MenuFor(grid, new DataGridTextColumn { Header = "Icon" })!.Items.OfType<MenuItem>(), i => (string)i.Header == "Clear column filters");
        });
    }

    [Fact]
    public void The_lists_show_their_conditions_in_a_strip_above_the_rows()
    {
        UiThread.Run(() =>
        {
            var g = Gui.Get();
            g.Apps.Load();
            UiThread.PumpUntil(() => !g.Apps.IsLoading && g.Apps.Rows.Cast<object>().Any(), TimeSpan.FromSeconds(20));
            g.Apps.SelectedRow = null;
            var all = g.Apps.Rows.Cast<AppRow>().Count();
            g.Apps.Filter.ByColumn.Set(new[]
            {
                new ColumnCondition("status", "in", Values: new[] { "Disabled", "Never run" }),
                new ColumnCondition("displayName", "contains", "o", "and"),
            });
            try
            {
                var shown = g.Apps.Rows.Cast<AppRow>().ToList();
                Assert.All(shown, r => Assert.Contains(r.Status, new[] { "Disabled", "Never run" }));
                Assert.True(shown.Count < all || all == 0);
                Assert.True(g.Apps.IsFiltered);
                var errors = UiThread.Render(new AppsView { DataContext = g.Apps }, "apps-column-filter", width: 1440, height: 700, whileShown: v =>
                {
                    var strip = Descendants<Border>(v).Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "ColumnFilterStrip");
                    Assert.True(strip.IsVisible);
                    Assert.Equal(2, Descendants<ItemsControl>(v).Single(i => System.Windows.Automation.AutomationProperties.GetAutomationId(i) == "ColumnFilterChips").Items.Count);
                });
                foreach (var e in errors) _out.WriteLine(e);
                Assert.Empty(UiThread.PathErrors(errors));
            }
            finally { g.Apps.Filter.ByColumn.Clear(); }
            Assert.Equal(all, g.Apps.Rows.Cast<AppRow>().Count());

            var catalog = new CatalogViewModel(g.Source, g.Jobs, g.Core, g.Apps);
            catalog.Load();
            Assert.True(UiThread.PumpUntil(() => !catalog.IsLoading && catalog.Snapshot.Count > 0, TimeSpan.FromSeconds(30)));
            catalog.Filter.ByColumn.Set(new[] { new ColumnCondition("source", "in", Values: new[] { "Custom" }) });
            try
            {
                Assert.All(catalog.Rows.Cast<ManifestEntry>(), e => Assert.Equal(CatalogSource.AlwaysBlueSource, e.Source));
                Assert.Equal(0, catalog.Counts.Evergreen);
                var errors = UiThread.Render(new CatalogView { DataContext = catalog }, "catalog-column-filter", width: 1440, height: 600, whileShown: v =>
                    Assert.True(Descendants<Border>(v).Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "ColumnFilterStrip").IsVisible));
                Assert.Empty(UiThread.PathErrors(errors));
            }
            finally { catalog.Filter.ByColumn.Clear(); }
        });
    }
}
