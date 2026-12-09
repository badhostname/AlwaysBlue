// Form dialogs shown the way the app shows them - FluentDialog.CreateForm, a
// Wpf.Ui ContentDialog in a ContentDialogHost - in a wide and in a narrow
// off-screen window. A form must fit: nothing inside it may reach past its
// right edge, and the form itself must lie inside the window. Renders land
// in renders\form-<name>-<width>.png.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AlwaysBlue.Services;
using AlwaysBlue.ViewModels;
using AlwaysBlue.Views.Dialogs;
using ContentDialogHost = Wpf.Ui.Controls.ContentDialogHost;
using Xunit;
using Xunit.Abstractions;

namespace AlwaysBlue.GUI.Tests;

public class FormDialogTests
{
    private readonly ITestOutputHelper _out;
    public FormDialogTests(ITestOutputHelper output) => _out = output;

    public static IEnumerable<object[]> Cases() =>
        from form in new[] { "newapp", "enable", "versions", "evaluation", "details" }
        from width in new[] { 1440, 900 }
        select new object[] { form, width };

    /// <summary>The form and the width the app asks for it (CatalogViewModel / PolicyEditorViewModel).</summary>
    private static (FrameworkElement Form, string Title, double Width) Make(string form)
    {
        var g = Gui.Get();
        switch (form)
        {
            case "newapp":
                var n = new NewAppFunctionViewModel(g.Core) { IsLoading = false };
                n.Patterns.Add(new AppPattern("GitHubRelease", "The latest release of a GitHub repository: the newest release's assets, filtered by file type, with the version from the tag.",
                    new[] { "Repository" }, "owner/repo, for example PowerShell/PowerShell", null, @"\.msi$|\.exe$", @"(\d+(\.\d+){1,3})",
                    "New-AlwaysBlueApp -Name PowerShell -Pattern GitHubRelease -Repository PowerShell/PowerShell -MatchFileTypes '\\.msi$'"));
                n.SelectedPattern = n.Patterns[0];
                n.Error = "App ID: letters, digits, '.', '-' and '_' only, e.g. ContosoAgent. It names the custom app's script and manifest.";
                return (new NewAppFunctionDialog { DataContext = n }, "New custom app", 760);
            case "enable":
                var m = new ManifestEntry("Google Chrome", "GoogleChrome", CatalogSource.EvergreenSource, "https://chromeenterprise.google/", false, true, @"C:\x\GoogleChrome.json", "{}");
                var e = new EnableAppViewModel(g.Core, m, Array.Empty<string>());
                foreach (var c in new[] { Gui.Candidate("141.0.7390.66", "x64", "msi", "Stable", true), Gui.Candidate("141.0.7390.66", "x86", "msi", "Stable") })
                    e.Candidates.Add(new CandidateRow(c) { IsChosen = c.IsChosen });
                // A filter with an operator line, so the overflow check covers the operator column.
                e.SelectRows.Add(new FilterRow("Architecture", "x64"));
                e.SelectRows.Add(new FilterRow("Type", "msi, exe", "in"));
                return (new EnableAppDialog { DataContext = e }, "Add Google Chrome to Apps", 860);
            case "details":
                // Edit details for a custom app with nothing set yet: the placeholders show winget's values, the icon list search is empty (no metadata).
                var app = new AlwaysBlue.Metadata.CatalogApp("AlwaysBlue", "AWSWickr", "AWS Wickr", "https://aws.amazon.com/wickr/");
                var now = new AlwaysBlue.Metadata.AppMetadata { Source = "AlwaysBlue", App = "AWSWickr", Publisher = "Amazon Web Services", Homepage = "https://aws.amazon.com/wickr/", IconOrigin = "icon database (wickr)" };
                var d = new EditDetailsViewModel(app, "AWS Wickr", now, new AlwaysBlue.Metadata.AppDetails(null, "End-to-end encrypted messaging for teams.", null, null, null, null), null, null)
                { IconUrl = "https://example.com/not-an-address", Error = "An icon address starts with https:// or http://. For a file on this PC or a share, use Browse." };
                return (new EditDetailsDialog { DataContext = d }, d.Title, 720);
            case "evaluation":
                var ev = new EvaluationViewModel("GoogleChrome", "141.0.7390.66", AlwaysBlue.State.EvaluationStatus.InProgress,
                    new[] { "tech@contoso.com" }, "2026-10-20 09:12 tech@contoso.com: installed on the pilot ring, no complaints so far")
                { NotesText = "Opened a document, printed, signed out.", Error = "Assign to: 'bob' is not a user principal name (name@domain). Type one per line, or 'me'." };
                return (new EvaluationDialog { DataContext = ev }, "Evaluate GoogleChrome 141.0.7390.66", 640);
            default:
                var preview = new DiscoveryPreview(new[] { Gui.Candidate("141.0.7390.66", "x64", "msi", "Stable"), Gui.Candidate("140.0.7339.214", "x64", "msi", "Extended") },
                    "2 candidates", false, "141.0.7390.66", "NewVersion", "newer than 140.0.7339.214");
                return (new VersionsDialog { DataContext = new VersionsViewModel(preview, new Dictionary<string, string?> { ["Channel"] = "Stable" }, null) }, "Versions for GoogleChrome", 860);
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_form_fits_its_dialog(string formName, int windowWidth)
    {
        UiThread.Run(() =>
        {
            var host = new ContentDialogHost();
            var window = new Window
            {
                Content = UiThread.Sized(new Grid { Children = { host } }, windowWidth, 900),
                Width = windowWidth, Height = 900, Left = -30000, Top = -30000,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false,
            };
            window.SetResourceReference(Window.BackgroundProperty, "AppBgBrush");
            window.Show();
            UiThread.Pump(TimeSpan.FromMilliseconds(150));

            var (form, title, width) = Make(formName);
            var dialog = FluentDialog.CreateForm(host, title, form, "Create", "Cancel", width, 760);
            var shown = dialog.ShowAsync();
            try
            {
                Assert.True(UiThread.PumpUntil(() => form.IsLoaded && form.ActualWidth > 0, TimeSpan.FromSeconds(10)), "the form never laid out");
                UiThread.Pump(TimeSpan.FromMilliseconds(400));

                var overflow = Overflow(form);
                var inWindow = form.TransformToAncestor(window).TransformBounds(new Rect(form.RenderSize));
                _out.WriteLine($"{formName} @ {windowWidth}: form {form.ActualWidth:0} wide, x {inWindow.Left:0}..{inWindow.Right:0}");
                foreach (var o in overflow) _out.WriteLine("  " + o);
                var render = SaveRender(window, $"form-{formName}-{windowWidth}");
                var faint = FaintCheckBoxes(form, window, render);

                Assert.True(inWindow.Left >= 0 && inWindow.Right <= ((FrameworkElement)window.Content).ActualWidth, $"the form ({inWindow}) leaves the window ({((FrameworkElement)window.Content).ActualWidth:0} wide)");
                Assert.True(form.DesiredSize.Width <= form.ActualWidth + 1, $"the form wants {form.DesiredSize.Width:0}px but got {form.ActualWidth:0}px: its right edge is cut off");
                Assert.True(overflow.Count == 0, "content reaches past the form's right edge:\n" + string.Join("\n", overflow));
                Assert.True(faint.Count == 0, "empty checkboxes that do not stand out from the dialog:\n" + string.Join("\n", faint));
            }
            finally
            {
                dialog.Hide();
                UiThread.PumpUntil(() => shown.IsCompleted, TimeSpan.FromSeconds(5));
                window.Close();
            }
        });
    }

    /// <summary>Visible elements whose right edge passes the form's, or that were arranged narrower than they asked.</summary>
    private static List<string> Overflow(FrameworkElement form)
    {
        var found = new List<string>();
        void Walk(DependencyObject node, bool scrollsSideways)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            {
                var child = VisualTreeHelper.GetChild(node, i);
                var sideways = scrollsSideways || child is ScrollViewer { HorizontalScrollBarVisibility: not ScrollBarVisibility.Disabled } sv && sv.ScrollableWidth > 0;
                if (child is FrameworkElement fe && fe.IsVisible && fe.ActualWidth > 0 && !scrollsSideways)
                {
                    var right = fe.TransformToAncestor(form).TransformBounds(new Rect(fe.RenderSize)).Right;
                    if (right > form.ActualWidth + 1)
                        found.Add($"{Describe(fe)} ends at {right:0}px, the form at {form.ActualWidth:0}px");
                }
                Walk(child, sideways);
            }
        }
        Walk(form, false);
        return found.Take(10).ToList();
    }

    /// <summary>
    /// Empty checkboxes whose outline is barely different from the dialog
    /// behind it, measured on the render: the outline's pixel against one a
    /// few pixels to its left. (AppBorderBrush on a dark dialog differed by 2.)
    /// </summary>
    private static List<string> FaintCheckBoxes(FrameworkElement form, Window window, System.Windows.Media.Imaging.BitmapSource render)
    {
        const int MinDifference = 48;   // largest channel difference, 0-255
        var faint = new List<string>();
        int[] Pixel(double x, double y)
        {
            var px = new byte[4];
            render.CopyPixels(new Int32Rect((int)x, (int)y, 1, 1), px, 4, 0);
            return new[] { px[2], px[1], px[0] }.Select(b => (int)b).ToArray();   // BGRA -> RGB
        }
        foreach (var cb in Descendants<CheckBox>(form).Where(c => c.IsVisible && c.IsChecked != true))
        {
            if (cb.Template.FindName("CheckBorder", cb) is not Border box) continue;
            var r = box.TransformToAncestor(window).TransformBounds(new Rect(box.RenderSize));
            var y = r.Top + r.Height / 2;
            var outline = Pixel(r.Left + 0.75, y);
            var surface = Pixel(r.Left - 4, y);
            var diff = outline.Zip(surface, (a, b) => Math.Abs(a - b)).Max();
            if (diff < MinDifference)
                faint.Add($"{Describe(cb.Content as FrameworkElement ?? cb)}: outline differs from the dialog by {diff}");
        }
        return faint;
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

    private static string Describe(FrameworkElement fe) =>
        fe.GetType().Name
        + (string.IsNullOrEmpty(fe.Name) ? "" : $" '{fe.Name}'")
        + (fe is TextBlock t ? $" \"{(t.Text.Length > 40 ? t.Text[..40] + "..." : t.Text)}\"" : "")
        + (System.Windows.Automation.AutomationProperties.GetAutomationId(fe) is { Length: > 0 } id ? $" #{id}" : "");

    private static System.Windows.Media.Imaging.BitmapSource SaveRender(Window window, string name)
    {
        var root = (FrameworkElement)window.Content;
        var w = (int)Math.Ceiling(root.ActualWidth);
        var h = (int)Math.Ceiling(root.ActualHeight);
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(window.Background ?? Brushes.Black, null, new Rect(0, 0, w, h));
            dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, w, h));
        }
        bitmap.Render(visual);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var file = System.IO.File.Create(System.IO.Path.Combine(UiThread.RenderDir, name + ".png"));
        encoder.Save(file);
        return bitmap;
    }
}
