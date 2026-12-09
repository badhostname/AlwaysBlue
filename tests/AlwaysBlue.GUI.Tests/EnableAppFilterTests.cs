using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AlwaysBlue.Services;
using AlwaysBlue.ViewModels;
using AlwaysBlue.Views.Dialogs;
using Xunit;

namespace AlwaysBlue.GUI.Tests;

/// <summary>The Add to Apps form's filter: no assumed values, and a single download needs none.</summary>
public class EnableAppFilterTests
{
    private static EnableAppViewModel Form(Gui.Services g, params CandidateView[] candidates)
    {
        var m = new ManifestEntry("IZArc", "IZArc.IZArc", CatalogSource.WinGetSource, "https://www.izarc.org/", false, true, @"C:\x\IZArc.IZArc.json", "{}");
        var e = new EnableAppViewModel(g.Core, m, Array.Empty<string>());
        foreach (var c in candidates) e.Candidates.Add(new CandidateRow(c));
        return e;
    }

    [Fact]
    public void Add_filter_starts_from_what_the_download_has_not_from_x64()
    {
        UiThread.Run(() =>
        {
            var g = Gui.Get();
            // iZArc: one x86 installer. An assumed Architecture = x64 matched nothing and the first run failed.
            var izarc = Form(g, Gui.Candidate("4.6", "x86", "exe", ""));
            izarc.AddSelectRowCommand.Execute(null);
            var row = Assert.Single(izarc.SelectRows);
            Assert.Equal(("Architecture", "x86"), (row.Key, row.Value));
            Assert.True(izarc.Candidates[0].IsMatch);

            // Before Check versions there is nothing to start from: an empty line to fill in.
            var blank = Form(g);
            blank.AddSelectRowCommand.Execute(null);
            Assert.Equal(("", ""), (blank.SelectRows[0].Key, blank.SelectRows[0].Value));
        });
    }

    private static CandidateView Dymo(string version) =>
        new(version, $"https://x/DCDSetup{version}-X64.exe", "x64", "exe", null, null, null, null, $"DCDSetup{version}-X64.exe", null, null,
            new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { ["Version"] = version, ["Architecture"] = "x64", ["Type"] = "exe" }, false);

    [Fact]
    public void An_operator_line_marks_what_a_run_keeps_and_is_stored_as_Where()
    {
        UiThread.Run(() =>
        {
            // DYMO: stay on 1.x while 2.0 is tried elsewhere.
            var form = Form(Gui.Get(), Dymo("2.0.1"), Dymo("1.10.0"), Dymo("1.9.3"));
            form.AddSelectRowCommand.Execute(null);
            var row = form.SelectRows[0];
            row.Key = "Version";
            row.Op = "lt";
            row.Value = "2.0";
            Assert.Equal(new[] { false, true, true }, form.Candidates.Select(c => c.IsMatch));
            Assert.Equal("1.10.0", Assert.Single(form.Candidates, c => c.IsChosen).Version);

            // "has a value" takes none: the value box hides.
            row.Op = "exists";
            Assert.False(row.ShowValue);

            var (select, where) = FilterRow.ToFilter(new[]
            {
                new FilterRow(" Architecture ", " x64 "),
                new FilterRow("Version", "2.0", "lt"),
                new FilterRow("Type", "msi, exe", "in"),
                new FilterRow("", "ignored", "ne"),
            });
            Assert.Equal("x64", select["architecture"]);
            Assert.Equal(2, where!.Count);
            Assert.Equal(("Version", "lt", "2.0"), (where[0].Property, where[0].Op, where[0].Value));
            Assert.Equal(new[] { "msi", "exe" }, where[1].Values);
            var back = FilterRow.FromFilter(select, where).ToList();
            Assert.Equal(new[] { "eq", "lt", "in" }, back.Select(r => r.Op));
            Assert.Equal("msi, exe", back[2].Value);
            Assert.Null(FilterRow.ToFilter(new[] { new FilterRow("Architecture", "x64") }).Where);
        });
    }

    /// <summary>One wheel event the way WPF's input pipeline raises it (ScrollStandardTests' helper): the tunnel, then the bubble if nothing took it.</summary>
    private static void Wheel(UIElement target, int delta, UIElement host)
    {
        var preview = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = UIElement.PreviewMouseWheelEvent };
        target.RaiseEvent(preview);
        if (!preview.Handled)
            target.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = UIElement.MouseWheelEvent });
        host.UpdateLayout();
    }

    private static T First<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T hit) return hit;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) return t;
            try { return First<T>(child); } catch (InvalidOperationException) { }
        }
        throw new InvalidOperationException($"no {typeof(T).Name} under {root.GetType().Name}");
    }

    [Fact]
    public void The_wheel_over_the_candidates_table_scrolls_the_table_then_the_form()
    {
        UiThread.Run(() =>
        {
            Helpers.SmoothScroll.Install();
            // Twelve rows: taller than the table's 300 px, so the table scrolls first; the form around it scrolls once the table is at its end.
            var many = Enumerable.Range(0, 12).Select(i => Gui.Candidate($"1.{i}", "x64", "msi", "Stable")).ToArray();
            var form = Form(Gui.Get(), many);
            var view = new EnableAppDialog { DataContext = form };
            UiThread.Render(view, "enable-wheel", 820, 520, whileShown: v =>
            {
                var grid = First<DataGrid>(v);
                var inner = First<ScrollViewer>(grid);
                var outer = (ScrollViewer)((UserControl)v).Content;
                Assert.True(inner.ScrollableHeight > 0, "the table has more rows than its height shows");
                Assert.True(outer.ScrollableHeight > 0, "the form is taller than the window");
                var row = First<DataGridRow>(grid);

                // The app-wide DataGrid style forwards the wheel to the page (ScrollBubbling); this table opts out, so the rows past its height are reachable.
                Wheel(row, -120, v);
                Assert.Equal((Helpers.SmoothScroll.Step, 0.0), (inner.VerticalOffset, outer.VerticalOffset));

                inner.ScrollToEnd();
                v.UpdateLayout();
                Wheel(row, -120, v);
                Assert.Equal(Helpers.SmoothScroll.Step, outer.VerticalOffset, 0.5);
            });
        });
    }

    [Fact]
    public void Use_on_the_only_download_says_no_filter_is_needed()
    {
        UiThread.Run(() =>
        {
            var izarc = Form(Gui.Get(), Gui.Candidate("4.6", "x86", "exe", ""));
            izarc.UseCandidateCommand.Execute(izarc.Candidates[0]);
            Assert.Empty(izarc.SelectRows);
            Assert.Contains("Only one download is on offer", izarc.Status);
        });
    }
}
