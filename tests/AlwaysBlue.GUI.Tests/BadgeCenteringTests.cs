using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AlwaysBlue.Services;
using AlwaysBlue.Views;
using Xunit;
using Xunit.Abstractions;

namespace AlwaysBlue.GUI.Tests;

/// <summary>
/// The glyph or number inside a round badge sits in its middle: each badge is rendered eight times larger, the pixels
/// of its foreground colour are found, and the middle of that ink is compared with the middle of the badge.
/// </summary>
public class BadgeCenteringTests
{
    private readonly ITestOutputHelper _out;
    public BadgeCenteringTests(ITestOutputHelper output) => _out = output;

    private const int Scale = 8;

    /// <summary>The ink's offset from the badge's centre, in unscaled pixels (x, y).</summary>
    private (double Dx, double Dy) InkOffset(FrameworkElement badge, Color ink, string name)
    {
        var scaled = new Border { Padding = new Thickness(4), Child = badge, LayoutTransform = new ScaleTransform(Scale, Scale) };
        var host = new Border { Background = Brushes.Magenta, Child = scaled, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        var window = new Window { Content = host, SizeToContent = SizeToContent.WidthAndHeight, Left = -30000, Top = -30000, WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        try
        {
            UiThread.Pump(TimeSpan.FromMilliseconds(150));
            host.UpdateLayout();
            var w = (int)Math.Ceiling(host.ActualWidth);
            var h = (int)Math.Ceiling(host.ActualHeight);
            var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(host);
            var px = new byte[w * h * 4];
            bmp.CopyPixels(px, w * 4, 0);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using (var f = File.Create(Path.Combine(UiThread.RenderDir, $"badge-{name}.png"))) encoder.Save(f);

            // The badge's box, in host pixels.
            // In host pixels: the transform to the host includes the 8x scale.
            var origin = badge.TransformToAncestor(host).Transform(new Point(0, 0));
            double boxL = origin.X, boxT = origin.Y, boxW = badge.ActualWidth * Scale, boxH = badge.ActualHeight * Scale;
            int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var i = (y * w + x) * 4;
                    var (b, g, r) = (px[i], px[i + 1], px[i + 2]);
                    if (Math.Abs(r - ink.R) + Math.Abs(g - ink.G) + Math.Abs(b - ink.B) > 60) continue;
                    // Inside the outline: a badge's 1 px ring may share the ink's colour.
                    if (x < boxL + 1.5 * Scale || x > boxL + boxW - 1.5 * Scale || y < boxT + 1.5 * Scale || y > boxT + boxH - 1.5 * Scale) continue;
                    minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                }
            Assert.True(maxX >= 0, $"{name}: no ink found");
            var dx = ((minX + maxX) / 2.0 - (boxL + boxW / 2)) / Scale;
            var dy = ((minY + maxY) / 2.0 - (boxT + boxH / 2)) / Scale;
            _out.WriteLine($"{name}: box {badge.ActualWidth:0.#}x{badge.ActualHeight:0.#}, ink {(maxX - minX) / (double)Scale:0.#}x{(maxY - minY) / (double)Scale:0.#}, offset x {dx:+0.00;-0.00} y {dy:+0.00;-0.00}");
            return (dx, dy);
        }
        finally { window.Content = null; window.Close(); }
    }

    private static Color Brush(string key) => ((SolidColorBrush)Application.Current.FindResource(key)).Color;

    [Fact]
    public void The_check_and_the_numbers_sit_in_the_middle_of_their_badges()
    {
        UiThread.Run(() =>
        {
            var failures = new List<string>();
            // Within the half pixel that snapping to whole pixels (to keep the text sharp) allows, plus anti-aliasing at the edge.
            void Check(string name, FrameworkElement badge, string inkKey, double tolerance = 0.6)
            {
                var (dx, dy) = InkOffset(badge, Brush(inkKey), name);
                if (Math.Abs(dx) > tolerance || Math.Abs(dy) > tolerance) failures.Add($"{name}: off by x {dx:0.00}, y {dy:0.00} px");
            }

            foreach (var tone in new[] { StatusTone.Success, StatusTone.Error, StatusTone.Warning, StatusTone.Info })
                Check($"compact-{tone}", new StatusBadge { Compact = true, Tone = tone, Text = tone.ToString() }, StatusTones.ForegroundKey(tone));

            foreach (var n in new[] { "1", "3", "7", "12" })
            {
                // The Filter button's badge, as the views build it.
                var number = new InkCenteredText { Text = n };
                number.SetResourceReference(FrameworkElement.StyleProperty, "CountBadgeNumber");
                number.SetResourceReference(InkCenteredText.ForegroundProperty, "AccentFgBrush");
                var count = new Border { Child = number };
                count.SetResourceReference(FrameworkElement.StyleProperty, "CountBadge");
                count.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
                Check($"count-{n}", count, "AccentFgBrush");

                // A nav bubble (MainWindow's NavBubble: 16 px, number 10 SemiBold).
                var bubbleNumber = new InkCenteredText { Text = n, FontSize = 10, FontWeight = FontWeights.SemiBold };
                bubbleNumber.SetResourceReference(InkCenteredText.ForegroundProperty, "StatusErrorFgBrush");
                var bubble = new Border { CornerRadius = new CornerRadius(8), MinWidth = 16, Height = 16, Padding = new Thickness(4, 0, 4, 0), Child = bubbleNumber };
                bubble.SetResourceReference(Border.BackgroundProperty, "StatusErrorBgBrush");
                Check($"bubble-{n}", bubble, "StatusErrorFgBrush");
            }
            Assert.True(failures.Count == 0, string.Join("\n", failures));
        });
    }
}
