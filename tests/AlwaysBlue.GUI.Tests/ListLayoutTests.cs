using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AlwaysBlue.Services;
using AlwaysBlue.State;
using AlwaysBlue.ViewModels;
using AlwaysBlue.Views;
using Xunit;
using Xunit.Abstractions;

namespace AlwaysBlue.GUI.Tests;

/// <summary>
/// Tables keep every column readable when the window shrinks, slowly or in one jump: a DataGrid takes width from a
/// fixed column down to its MinWidth (20 px when none is set), so every column states one and a narrow table scrolls
/// sideways instead. The Apps status pill always fits its column.
/// </summary>
public class ListLayoutTests
{
    private readonly ITestOutputHelper _out;
    public ListLayoutTests(ITestOutputHelper output) => _out = output;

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
    public void Every_table_column_in_every_view_states_a_minimum_width()
    {
        var views = Path.Combine(Config.RepoLocator.FindRepoRoot()!, "src", "AlwaysBlue.GUI", "Views");
        var missing = new List<string>();
        foreach (var file in Directory.EnumerateFiles(views, "*.xaml", SearchOption.AllDirectories))
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
                if (System.Text.RegularExpressions.Regex.IsMatch(lines[i], @"<DataGrid(Template|Text|CheckBox)Column[\s>/]") && !lines[i].Contains("MinWidth"))
                    missing.Add($"{Path.GetFileName(file)}:{i + 1}: {lines[i].Trim()}");
        }
        Assert.True(missing.Count == 0, "Columns without MinWidth (a quick resize squeezes them to 20 px):\n" + string.Join("\n", missing));
    }

    [Fact]
    public void The_info_button_sits_right_after_the_title_whatever_the_subtitle_says()
    {
        UiThread.Run(() =>
        {
            double? first = null;
            foreach (var subtitle in new[] { null, "**8** apps", "**16,399** apps: **598** Evergreen, **2** custom, **15,799** winget · **3** in Apps · read 21:29" })
            {
                var header = new AlwaysBlue.Controls.ViewHeader { Title = "Catalog", HelpKey = "Help.Catalog.Overview", Subtitle = subtitle };
                UiThread.Render(header, "view-header", width: 900, height: 80, whileShown: v =>
                {
                    var title = header.TitleText;
                    var info = header.InfoButton;
                    var titleRight = title.TransformToAncestor(header).Transform(new Point(title.ActualWidth, 0)).X;
                    var infoLeft = info.TransformToAncestor(header).Transform(new Point(0, 0)).X;
                    _out.WriteLine($"subtitle '{subtitle}': title ends at {titleRight:0.#}, info at {infoLeft:0.#}");
                    Assert.InRange(infoLeft - titleRight, 0, 12);
                    first ??= infoLeft;
                    Assert.Equal(first.Value, infoLeft, 1);
                    // The info button is on the title's line, not centred on both lines.
                    var titleMid = title.TransformToAncestor(header).Transform(new Point(0, title.ActualHeight / 2)).Y;
                    var infoMid = info.TransformToAncestor(header).Transform(new Point(0, info.ActualHeight / 2)).Y;
                    Assert.InRange(Math.Abs(titleMid - infoMid), 0, 3);
                });
            }
        });
    }

    [Fact]
    public void The_status_column_fits_its_widest_pill_after_a_sudden_resize()
    {
        UiThread.Run(() =>
        {
            // The widest pill any row can show.
            var widest = 0.0;
            foreach (var word in AppsFilter.Statuses.Append("Running"))
            {
                var badge = new StatusBadge { Text = word };
                badge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                widest = Math.Max(widest, badge.DesiredSize.Width);
            }
            _out.WriteLine($"widest pill {widest:0.#} px");

            var g = Gui.Get();
            g.Apps.Load();
            UiThread.PumpUntil(() => !g.Apps.IsLoading && g.Apps.Rows.Cast<object>().Any(), TimeSpan.FromSeconds(20));
            g.Apps.SelectedRow = null;
            var errors = UiThread.Render(new AppsView { DataContext = g.Apps }, "apps-narrow-after-jump", width: 1440,
                whileShown: v =>
                {
                    // The fixed-size host the view lays out in (UiThread.Sized): resizing it is resizing the window.
                    var window = (FrameworkElement)v.Parent;
                    // One jump from wide to narrow, as a fast drag of the window edge delivers it, then back and down again.
                    foreach (var w in new[] { 1440.0, 980.0, 1300.0, 900.0 })
                    {
                        window.Width = w;
                        v.UpdateLayout();
                    }
                    // A fast drag: many small steps, the layout catching up only now and then.
                    for (var w = 1440.0; w >= 880; w -= 13)
                    {
                        window.Width = w;
                        if ((int)w % 3 == 0) v.UpdateLayout();
                        UiThread.Pump(TimeSpan.FromMilliseconds(1));
                    }
                    for (var w = 880.0; w <= 1200; w += 29) { window.Width = w; UiThread.Pump(TimeSpan.FromMilliseconds(1)); }
                    for (var w = 1200.0; w >= 900; w -= 41) { window.Width = w; v.UpdateLayout(); }
                    v.UpdateLayout();
                    var grid = Descendants<DataGrid>(v).Single(d => System.Windows.Automation.AutomationProperties.GetAutomationId(d) == "AppsGrid");
                    foreach (var c in grid.Columns)
                    {
                        _out.WriteLine($"{c.Header}: {c.ActualWidth:0.#} (min {c.MinWidth:0.#})");
                        Assert.True(c.ActualWidth + 0.5 >= c.MinWidth, $"{c.Header} is {c.ActualWidth:0.#} px, under its minimum {c.MinWidth:0.#}");
                    }
                    var status = grid.Columns[0];
                    Assert.True(status.ActualWidth >= widest + 8, $"the Status column is {status.ActualWidth:0.#} px; the widest pill needs {widest:0.#} px");
                    foreach (var badge in Descendants<StatusBadge>(grid).Where(b => !b.Compact && b.IsVisible))
                        Assert.True(badge.ActualWidth + 0.5 >= badge.DesiredSize.Width, $"a '{badge.Text}' pill is clipped ({badge.ActualWidth:0.#} of {badge.DesiredSize.Width:0.#} px)");
                });
            Assert.Empty(UiThread.PathErrors(errors));
        });
    }
}
