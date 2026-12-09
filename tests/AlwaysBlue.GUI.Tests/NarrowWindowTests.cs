// Nothing is cut off when the window is narrow. Each section view renders at the narrowest content area the window
// allows (its 1180 px minimum less the 168 px rail), and the header toolbars much narrower still. A button, field,
// dropdown or switch fails the test when it runs past its view or is clipped by a container, unless it sits in a
// list that scrolls sideways (it can be scrolled to). The header toolbars (AdaptiveToolbar) narrow their fields and
// turn their buttons to icons before that happens.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using AlwaysBlue.Controls;
using AlwaysBlue.Models;
using AlwaysBlue.Services;
using AlwaysBlue.ViewModels;
using AlwaysBlue.Views;
using Xunit;
using Xunit.Abstractions;

namespace AlwaysBlue.GUI.Tests;

public class NarrowWindowTests
{
    /// <summary>The window's minimum width (MainWindow.MinWidth) less the expanded rail.</summary>
    private const double NarrowestContent = 1180 - 168;

    private readonly ITestOutputHelper _out;
    public NarrowWindowTests(ITestOutputHelper output) => _out = output;

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var d in Descendants<T>(child)) yield return d;
        }
    }

    private static IEnumerable<DependencyObject> Ancestors(DependencyObject e, DependencyObject stop)
    {
        for (var p = VisualTreeHelper.GetParent(e); p is not null && !ReferenceEquals(p, stop); p = VisualTreeHelper.GetParent(p))
            yield return p;
    }

    private static string Describe(FrameworkElement e)
    {
        var id = System.Windows.Automation.AutomationProperties.GetAutomationId(e);
        var name = System.Windows.Automation.AutomationProperties.GetName(e);
        var text = e switch
        {
            ContentControl { Content: string s } => s,
            TextBox t => t.Text,
            _ => null,
        };
        return $"{e.GetType().Name} '{(id is { Length: > 0 } ? id : name is { Length: > 0 } ? name : text ?? e.Name)}'";
    }

    /// <summary>The controls a technician uses that do not fully show inside the view, horizontally.</summary>
    internal static List<string> CutOff(FrameworkElement view)
    {
        var found = new List<string>();
        foreach (var e in Descendants<Control>(view))
        {
            if (e is not (ButtonBase or TextBox or ComboBox) || e is DataGridColumnHeader || !e.IsVisible || e.ActualWidth < 1) continue;
            var ancestors = Ancestors(e, view).ToList();
            // A control's own parts (a scroll bar's arrows, a combo's toggle) and lists that scroll sideways are fine.
            if (ancestors.Any(a => a is ScrollBar or ComboBox or DataGridColumnHeader or DatePicker)) continue;
            if (ancestors.OfType<ScrollViewer>().Any(s => s.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled && s.ScrollableWidth > 0)) continue;

            var bounds = e.TransformToAncestor(view).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight));
            var clip = new Rect(0, 0, view.ActualWidth, double.MaxValue);
            foreach (var a in ancestors.Prepend(e).OfType<FrameworkElement>())
            {
                var area = a.ClipToBounds || a is ScrollContentPresenter
                    ? new Rect(0, 0, a.ActualWidth, a.ActualHeight)
                    : LayoutInformation.GetLayoutClip(a)?.Bounds;
                if (area is not { } r || r.IsEmpty) continue;
                var inView = a.TransformToAncestor(view).TransformBounds(r);
                clip = new Rect(Math.Max(clip.Left, inView.Left), 0, Math.Max(0, Math.Min(clip.Right, inView.Right) - Math.Max(clip.Left, inView.Left)), double.MaxValue);
            }
            if (bounds.Left < clip.Left - 1 || bounds.Right > clip.Right + 1)
                found.Add($"{Describe(e)} spans {bounds.Left:0}-{bounds.Right:0}, visible {clip.Left:0}-{clip.Right:0}");
        }
        return found;
    }

    private void AssertNothingCutOff(string name, FrameworkElement view)
    {
        var cut = CutOff(view);
        foreach (var c in cut) _out.WriteLine($"{name}: {c}");
        Assert.True(cut.Count == 0, $"{name}: cut off at {view.ActualWidth:0}px:\n" + string.Join("\n", cut));
    }

    private void Check(string name, FrameworkElement view, double width, double height = 900, Func<bool>? until = null, Action<FrameworkElement>? prepare = null)
    {
        var errors = UiThread.Render(view, name, width, height, until, TimeSpan.FromSeconds(30), v =>
        {
            prepare?.Invoke(v);
            UiThread.Pump(TimeSpan.FromMilliseconds(150));
            v.UpdateLayout();
            AssertNothingCutOff(name, v);
        });
        var paths = UiThread.PathErrors(errors);
        Assert.True(paths.Count == 0, $"{name}: binding path errors:\n" + string.Join("\n", paths));
        _out.WriteLine($"{name}: nothing cut off at {width:0}px ({System.IO.Path.Combine(UiThread.RenderDir, name + ".png")})");
    }

    [Fact]
    public void Every_section_fits_the_narrowest_window()
    {
        UiThread.Run(() =>
        {
            var g = Gui.Get();
            var w = NarrowestContent;

            var home = new HomeViewModel(g.Catalog, g.Core);
            Check("narrow-home", new HomeView { DataContext = home }, w, until: () => home.AwaitingCount != "—");

            g.Catalog.Load();
            Check("narrow-catalog", new CatalogView { DataContext = g.Catalog }, w,
                until: () => !g.Catalog.IsLoading && g.Catalog.Snapshot.Count > 0,
                prepare: _ => g.Catalog.SelectedEntry = g.Catalog.Snapshot.FirstOrDefault(e => e.InCatalog) ?? g.Catalog.Snapshot.First());

            g.Apps.Load();
            UiThread.PumpUntil(() => !g.Apps.IsLoading && g.Apps.Rows.Cast<object>().Any(), TimeSpan.FromSeconds(20));
            var rows = g.Apps.Rows.Cast<AppRow>().ToList();
            g.Apps.SelectedRow = rows.FirstOrDefault(r => r.Entry?.Packaging.Prepare.Steps.Count > 0) ?? rows.First(r => r.Entry is not null);
            Check("narrow-apps", new AppsView { DataContext = g.Apps }, w, height: 2600, prepare: v =>
            {
                foreach (var x in Descendants<Expander>(v)) x.IsExpanded = true;
            });
            // Several apps selected: the bar above the table.
            if (rows.Count > 1)
            {
                g.Apps.SetSelectedRows(rows.Take(2));
                Check("narrow-apps-selection", new AppsView { DataContext = g.Apps }, w);
                g.Apps.SetSelectedRows(Array.Empty<AppRow>());
            }

            var runs = new RunsViewModel(g.Jobs, g.Core);
            Check("narrow-runs", new RunsView { DataContext = runs }, w);
            runs.ShowHistory = true;
            Check("narrow-runs-history", new RunsView { DataContext = runs }, w);

            var activity = new ActivityViewModel(g.Core);
            foreach (var tab in new[] { ActivityTab.Apps, ActivityTab.Timeline, ActivityTab.Runs })
            {
                activity.Tab = tab;
                Check($"narrow-activity-{tab.ToString().ToLowerInvariant()}", new ActivityView { DataContext = activity }, w, until: () => !activity.IsLoading);
            }
            activity.Tab = ActivityTab.Apps;

            g.Bundles.RefreshKnown();
            Check("narrow-bundles", new BundlesView { DataContext = g.Bundles }, w);
            Check("narrow-logs", new LogsView { DataContext = new LogsViewModel() }, w);
            Check("narrow-settings", new SettingsView(new SettingsViewModel(new AppSettings(), g.Core.Config)), w, height: 1400, prepare: v =>
            {
                foreach (var x in Descendants<Expander>(v)) x.IsExpanded = true;
            });
        });
    }

    [Fact]
    public void Header_toolbars_turn_to_icons_before_anything_is_cut_off()
    {
        UiThread.Run(() =>
        {
            var g = Gui.Get();
            g.Catalog.Load();
            g.Apps.Load();
            UiThread.PumpUntil(() => !g.Catalog.IsLoading && !g.Apps.IsLoading, TimeSpan.FromSeconds(30));
            var views = new (string Name, Func<FrameworkElement> Make)[]
            {
                ("runs", () => new RunsView { DataContext = new RunsViewModel(g.Jobs, g.Core) }),
                ("apps", () => new AppsView { DataContext = g.Apps }),
                ("catalog", () => new CatalogView { DataContext = g.Catalog }),
                ("logs", () => new LogsView { DataContext = new LogsViewModel() }),
                ("activity", () => new ActivityView { DataContext = new ActivityViewModel(g.Core) }),
            };
            foreach (var (name, make) in views)
            {
                var wide = 0.0;
                // The header alone: its toolbar is all that is measured here, at widths far below the window's minimum.
                foreach (var width in new[] { 1440.0, NarrowestContent, 760.0, 560.0 })
                {
                    var view = make();
                    UiThread.Render(view, $"toolbar-{name}-{width:0}", width, 120, whileShown: v =>
                    {
                        var header = Descendants<ViewHeader>(v).First();
                        var bar = Descendants<AdaptiveToolbar>(header).Single();
                        var compact = bar.Children.Cast<UIElement>().Count(AdaptiveToolbar.GetIsCompact);
                        var right = bar.TransformToAncestor(v).Transform(new Point(bar.ActualWidth, 0)).X;
                        _out.WriteLine($"{name} at {width:0}: toolbar {bar.ActualWidth:0}px ends at {right:0}, {compact} compact element(s)");
                        Assert.True(right <= v.ActualWidth - 15, $"{name} at {width:0}: the toolbar ends at {right:0}, past the header's padding");
                        var cut = CutOff(header);
                        Assert.True(cut.Count == 0, $"{name} at {width:0}:\n" + string.Join("\n", cut));
                        // Wide, every button keeps its words; narrow, the fields narrow and buttons turn to icons.
                        if (width >= 1440) { Assert.Equal(0, compact); wide = bar.ActualWidth; }
                        if (width <= 560) Assert.True(bar.ActualWidth < wide - 50, $"{name} at {width:0}: the toolbar did not give way ({bar.ActualWidth:0} of {wide:0}px)");
                    });
                }
            }
        });
    }

    [Fact]
    public void The_runs_toolbar_keeps_its_words_at_the_default_window_size()
    {
        UiThread.Run(() =>
        {
            var g = Gui.Get();
            // MainWindow's default width, 1240, less the rail: the size the user saw cut off.
            UiThread.Render(new RunsView { DataContext = new RunsViewModel(g.Jobs, g.Core) }, "toolbar-runs-default", 1240 - 168, 200, whileShown: v =>
            {
                var bar = Descendants<AdaptiveToolbar>(v).Single();
                Assert.DoesNotContain(bar.Children.Cast<UIElement>(), AdaptiveToolbar.GetIsCompact);
                Assert.Empty(CutOff(v));
                var run = Descendants<Button>(v).Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "RunsRunNow");
                Assert.Contains(Descendants<TextBlock>(run), t => t.Text == "Run scheduled apps now" && t.IsVisible);
            });
        });
    }
}
