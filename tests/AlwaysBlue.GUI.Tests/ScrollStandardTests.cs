// Ported from Unwrapped: tests/Unwrapped.GUI.Tests/Lint/ScrollStandardTests.cs - keep near-verbatim; port fixes by diff.
// AlwaysBlue: bodies run on the shared GUI test thread (UiThread) instead of a
// thread each, because the App and its resources live there.
//
// The wheel-scrolling standard (Helpers/SmoothScroll), what it does
// and that the app keeps it. It used to be wired per view - an attached
// property on each ScrollViewer, an implicit ScrollViewer style inside each
// list - and that silently did nothing on every Wpf.Ui ListBox, whose viewer
// is a PassiveScrollViewer the implicit style never matched: Properties'
// families and table, the explorer cards and Logs all kept WPF's fixed 48px
// per wheel event, which a touchpad's stream of small events turns into a
// judder. So the behaviour is checked here on the themed controls
// themselves, and the lint keeps views from opting back out. Menus are
// scroll areas too: Wpf.Ui stacks a ContextMenu's items with no viewer at
// all, so App.xaml gives it one, and the test reads that template back.
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml.Linq;
using AlwaysBlue.Helpers;
using Xunit;

namespace AlwaysBlue.GUI.Tests;

public class ScrollStandardTests
{
    // ------------------------------------------------------------ behaviour --

    private static void Sta(Action body) => UiThread.Run(body);

    /// <summary>The app's control templates: Wpf.Ui's, as App.xaml merges them.</summary>
    private static ResourceDictionary Themed()
    {
        _ = System.IO.Packaging.PackUriHelper.UriSchemePack;   // pack:// URIs outside an Application:
        _ = Application.Current;                               // the scheme, and the application package its static constructor registers
        var res = new ResourceDictionary();
        res.MergedDictionaries.Add(new Wpf.Ui.Markup.ThemesDictionary { Theme = Wpf.Ui.Appearance.ApplicationTheme.Dark });
        res.MergedDictionaries.Add(new Wpf.Ui.Markup.ControlsDictionary());
        return res;
    }

    private static Border Host(UIElement child, double height = 200)
    {
        var host = new Border { Resources = Themed(), Width = 300, Height = height, Child = child };
        host.Measure(new Size(300, height));
        host.Arrange(new Rect(0, 0, 300, height));
        host.UpdateLayout();
        return host;
    }

    private static T First<T>(DependencyObject root) where T : DependencyObject =>
        FirstOrNull<T>(root) ?? throw new InvalidOperationException($"no {typeof(T).Name} under {root.GetType().Name}");

    private static T? FirstOrNull<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T hit) return hit;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FirstOrNull<T>(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }

    /// <summary>One wheel event the way WPF's input pipeline raises it: the tunnel, then the bubble if nothing took it.</summary>
    private static void Wheel(UIElement target, int delta, UIElement host)
    {
        var preview = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = UIElement.PreviewMouseWheelEvent };
        target.RaiseEvent(preview);
        if (!preview.Handled)
            target.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = UIElement.MouseWheelEvent });
        host.UpdateLayout();
    }

    private static ListBox Families(bool grouped)
    {
        var items = Enumerable.Range(0, 120).Select(i => new { Name = $"Family {i}", Group = $"Section {i / 12}" }).ToList();
        var view = new ListCollectionView(items);
        if (grouped) view.GroupDescriptions.Add(new PropertyGroupDescription("Group"));
        var list = new ListBox { ItemsSource = view, DisplayMemberPath = "Name" };
        if (grouped) list.GroupStyle.Add(new GroupStyle());
        return list;
    }

    [Theory]
    [InlineData(true)]    // Properties' family list: grouped, like the explorer's
    [InlineData(false)]   // Properties' table, the explorer cards, Logs: virtualized
    public void A_Themed_List_Scrolls_The_Standard_Step_In_Proportion_To_The_Wheel(bool grouped)
    {
        Sta(() =>
        {
            SmoothScroll.Install();
            var list = Families(grouped);
            var host = Host(list);
            var viewer = First<ScrollViewer>(list);
            var item = First<ListBoxItem>(list);

            Wheel(item, -120, host);
            Assert.Equal(SmoothScroll.Step, viewer.VerticalOffset, 0.5);       // one notch, in pixels - not 3 items, not 48px
            Wheel(item, -24, host);
            Assert.Equal(SmoothScroll.Step * 1.2, viewer.VerticalOffset, 0.5); // a touchpad's small delta moves a little
            Wheel(item, 144, host);
            Assert.Equal(0, viewer.VerticalOffset, 0.5);
        });
    }

    [Fact]
    public void Lists_And_Tables_Scroll_By_Pixels_And_A_Dropdown_Keeps_Its_Items()
    {
        Sta(() =>
        {
            SmoothScroll.Install();
            Assert.Equal(ScrollUnit.Pixel, VirtualizingPanel.GetScrollUnit(new ListBox()));
            Assert.Equal(ScrollUnit.Pixel, VirtualizingPanel.GetScrollUnit(new ListView()));
            Assert.Equal(ScrollUnit.Pixel, VirtualizingPanel.GetScrollUnit(new DataGrid()));
            Assert.Equal(ScrollUnit.Item, VirtualizingPanel.GetScrollUnit(new ComboBox()));

            var grid = new DataGrid { ItemsSource = Enumerable.Range(0, 200).Select(i => new { Row = i }).ToList(), IsReadOnly = true };
            ScrollViewer.SetCanContentScroll(grid, true);   // the explorer grid: virtualized
            var host = Host(grid);
            var viewer = First<ScrollViewer>(grid);
            Wheel(First<DataGridRow>(grid), -120, host);
            Assert.Equal(SmoothScroll.Step, viewer.VerticalOffset, 0.5);
        });
    }

    [Fact]
    public void A_Nested_List_Takes_The_Wheel_First_And_The_Page_Takes_It_After()
    {
        Sta(() =>
        {
            SmoothScroll.Install();
            var list = Families(grouped: false);
            list.MaxHeight = 100;
            var page = new ScrollViewer { Content = new StackPanel { Children = { list, new Border { Height = 600 } } } };
            var host = Host(page);
            var inner = First<ScrollViewer>(list);

            Wheel(First<ListBoxItem>(list), -120, host);
            Assert.Equal((SmoothScroll.Step, 0.0), (inner.VerticalOffset, page.VerticalOffset));

            inner.ScrollToEnd();
            host.UpdateLayout();
            var end = inner.VerticalOffset;
            Wheel(First<ListBoxItem>(list), -120, host);
            Assert.Equal((end, SmoothScroll.Step), (inner.VerticalOffset, page.VerticalOffset));
        });
    }

    /// <summary>
    /// The app's ContextMenu template, read out of App.xaml itself, on top of
    /// Wpf.Ui's style - so this tests the markup the app ships.
    /// </summary>
    private static Style AppContextMenuStyle(ResourceDictionary themed)
    {
        var app = XDocument.Load(Path.Combine(GuiSrcDir(), "App.xaml"));
        var style = app.Descendants().Single(e => e.Name.LocalName == "Style" && Attr(e, "TargetType") == "ContextMenu" && Attr(e, "Key") is null);
        // The base must be named: {StaticResource {x:Type ContextMenu}} from inside App.xaml's own dictionary
        // resolves to the entry being defined and comes back null, which left the menu white with black text.
        Assert.Equal("{StaticResource UiContextMenu}", Attr(style, "BasedOn"));
        var template = style.Descendants().Single(e => e.Name.LocalName == "ControlTemplate");
        var parsed = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(template.ToString());
        return new Style(typeof(ContextMenu), (Style)themed["UiContextMenu"]) { Setters = { new Setter(Control.TemplateProperty, parsed) } };
    }

    [Fact]
    public void A_Menu_Taller_Than_Its_Room_Scrolls_The_Standard_Step()
    {
        Sta(() =>
        {
            SmoothScroll.Install();
            var themed = Themed();
            var menu = new ContextMenu { Resources = themed, Style = AppContextMenuStyle(themed), MaxHeight = 300 };
            for (var i = 0; i < 40; i++) menu.Items.Add(new MenuItem { Header = $"Property {i}", IsCheckable = true });
            menu.Measure(new Size(300, 1000));                  // a menu has no parent: it is a popup's root
            menu.Arrange(new Rect(menu.DesiredSize));
            menu.UpdateLayout();
            var viewer = First<ScrollViewer>(menu);
            Assert.True(viewer.ScrollableHeight > 0, "the items past the menu's height are reachable");

            Wheel((MenuItem)menu.Items[0], -120, menu);
            Assert.Equal(SmoothScroll.Step, viewer.VerticalOffset, 0.5);
        });
    }

    [Fact]
    public void The_Menu_Paints_The_Theme_Not_The_System_Menu_Colours()
    {
        Sta(() =>
        {
            var themed = Themed();
            var menu = new ContextMenu { Resources = themed, Style = AppContextMenuStyle(themed) };
            menu.Items.Add(new MenuItem { Header = "Sync Users" });
            menu.Measure(new Size(300, 300));
            menu.Arrange(new Rect(menu.DesiredSize));
            menu.UpdateLayout();
            var border = First<Border>(menu);
            var expected = Assert.IsType<SolidColorBrush>(themed["ContextMenuBackground"]);
            var background = Assert.IsType<SolidColorBrush>(border.Background);
            Assert.Equal(expected.Color, background.Color);
            var item = (MenuItem)menu.Items[0];
            var text = First<TextBlock>(item);
            Assert.NotEqual(System.Windows.SystemColors.MenuTextColor, ((SolidColorBrush)text.Foreground).Color);
        });
    }

    [Fact]
    public void A_List_Whose_Panel_Does_Not_Virtualize_Keeps_Scrolling_By_Items()
    {
        Sta(() =>
        {
            SmoothScroll.Install();
            // Pixel by default, but a StackPanel host ignores the unit: its offsets are items, so a 50px step would jump fifty rows.
            var list = Families(grouped: false);
            list.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(StackPanel)));
            ScrollViewer.SetCanContentScroll(list, true);
            var host = Host(list);
            var viewer = First<ScrollViewer>(list);
            Wheel(First<ListBoxItem>(list), -120, host);
            Assert.InRange(viewer.VerticalOffset, 1, 3);
        });
    }

    // ----------------------------------------------------------------- lint --

    private static string GuiSrcDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "AlwaysBlue.GUI");
            if (Directory.Exists(candidate)) return candidate;
            dir = dir.Parent!;
        }
        throw new DirectoryNotFoundException("src/AlwaysBlue.GUI not found walking up from the test base directory");
    }

    private static IEnumerable<string> Authored(string pattern)
    {
        var sep = Path.DirectorySeparatorChar;
        return Directory.EnumerateFiles(GuiSrcDir(), pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{sep}obj{sep}") && !f.Contains($"{sep}bin{sep}"));
    }

    [Fact]
    public void The_App_Installs_The_Standard_At_Startup()
    {
        var app = File.ReadAllText(Path.Combine(GuiSrcDir(), "App.xaml.cs"));
        var startup = Regex.Match(app, @"override void OnStartup\(.*?\n    \}", RegexOptions.Singleline);
        Assert.True(startup.Success && startup.Value.Contains("SmoothScroll.Install();"),
            "App.OnStartup must call Helpers.SmoothScroll.Install() - it is the wheel behaviour of every list, table and ScrollViewer.");
    }

    /// <summary>Lists and tables the standard makes pixel-scrolling by default.</summary>
    private static readonly HashSet<string> Covered = new() { "ListBox", "ListView", "DataGrid" };

    private static string? Attr(XElement e, string name) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value;

    private static bool SetsPixels(XElement e) =>
        Attr(e, "VirtualizingPanel.ScrollUnit") == "Pixel"
        || e.Elements().Any(s => s.Name.LocalName == "Setter" && Attr(s, "Property") == "VirtualizingPanel.ScrollUnit" && Attr(s, "Value") == "Pixel");

    /// <summary>"ItemsControl" from TargetType="ItemsControl" or "{x:Type ItemsControl}".</summary>
    private static string TargetOf(XElement style) =>
        Regex.Match(Attr(style, "TargetType") ?? "", @"(\w+)\}?\s*$").Groups[1].Value;

    /// <summary>
    /// Item scrolling is what judders: a wheel notch jumps whole rows (whole
    /// groups, in a grouped list), whatever their height. A list that scrolls
    /// its content - virtualizes - must scroll it by pixels: ListBox, ListView
    /// and DataGrid do by default, so markup must not set them back to Item,
    /// and any other ItemsControl that turns content scrolling on (a
    /// hand-built template, like the diff window's lists) must set Pixel
    /// itself.
    /// </summary>
    [Fact]
    public void No_List_Scrolls_By_Items()
    {
        var offenders = new List<string>();
        foreach (var file in Authored("*.xaml"))
        {
            var doc = XDocument.Load(file, LoadOptions.SetLineInfo);
            string At(XElement e) => $"{Path.GetFileName(file)}:{((System.Xml.IXmlLineInfo)e).LineNumber} <{e.Name.LocalName}>";
            foreach (var e in doc.Descendants())
            {
                var name = e.Name.LocalName;
                var isSetter = name == "Setter";
                if (Attr(e, "VirtualizingPanel.ScrollUnit") == "Item"
                    || isSetter && Attr(e, "Property") == "VirtualizingPanel.ScrollUnit" && Attr(e, "Value") == "Item")
                    offenders.Add(At(e) + " sets ScrollUnit to Item");

                bool ok;
                if (Attr(e, "ScrollViewer.CanContentScroll") == "True")
                    ok = Covered.Contains(name) || SetsPixels(e);                         // on the list itself
                else if (isSetter && Attr(e, "Property") == "ScrollViewer.CanContentScroll" && Attr(e, "Value") == "True")
                    ok = e.Parent is { } style && (Covered.Contains(TargetOf(style)) || SetsPixels(style));
                else if (name == "ScrollViewer" && Attr(e, "CanContentScroll") == "True")
                {
                    // A template's own viewer: the style (or the list) the template belongs to decides the unit.
                    var owner = e.Ancestors().FirstOrDefault(a => a.Name.LocalName == "Style" || a.Name.LocalName.EndsWith(".Template"));
                    ok = owner switch
                    {
                        { Name.LocalName: "Style" } style => Covered.Contains(TargetOf(style)) || SetsPixels(style),
                        { Parent: { } list } => Covered.Contains(list.Name.LocalName) || SetsPixels(list),
                        _ => false,
                    };
                }
                else continue;
                if (!ok) offenders.Add(At(e) + " scrolls its content without VirtualizingPanel.ScrollUnit=\"Pixel\"");
            }
        }
        foreach (var file in Authored("*.cs"))
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
                if (lines[i].Contains("ScrollUnit.Item"))
                    offenders.Add($"{Path.GetFileName(file)}:{i + 1} sets ScrollUnit.Item");
        }
        Assert.True(offenders.Count == 0,
            "Lists scroll by pixels (Helpers/SmoothScroll is the app's wheel standard):\n" + string.Join("\n", offenders));
    }
}
