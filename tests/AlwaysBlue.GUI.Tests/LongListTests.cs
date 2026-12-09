using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using AlwaysBlue.ViewModels;
using AlwaysBlue.Views;
using Xunit;
using Xunit.Abstractions;

namespace AlwaysBlue.GUI.Tests;

/// <summary>Long lists: the scroll bar thumb keeps a usable size, and the value picker keeps its width while scrolling.</summary>
public class LongListTests
{
    private readonly ITestOutputHelper _out;
    public LongListTests(ITestOutputHelper output) => _out = output;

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
    public void The_thumb_of_a_long_list_is_never_shorter_than_32_px_and_the_arrows_keep_their_size()
    {
        UiThread.Run(() =>
        {
            var list = new ListBox { Height = 320, Width = 300, ItemsSource = Enumerable.Range(0, 20000).Select(i => $"Value.{i}").ToList() };
            UiThread.Render(list, "long-list-thumb", width: 300, height: 320, whileShown: v =>
            {
                var bar = Descendants<ScrollBar>(v).First(b => b.Orientation == Orientation.Vertical);
                var thumb = Descendants<Thumb>(bar).First();
                _out.WriteLine($"thumb {thumb.ActualWidth:0.#}x{thumb.ActualHeight:0.#}, track {Descendants<Track>(bar).First().ActualHeight:0.#}");
                Assert.InRange(thumb.ActualHeight, 31.5, 40);
                // The key also names the arrow buttons' height in WPF's own template; the Fluent one keeps them small.
                Assert.All(Descendants<RepeatButton>(bar).Where(r => r.ActualHeight > 0 && r.ActualHeight < 40), r => Assert.True(r.ActualHeight <= 16, $"an arrow is {r.ActualHeight}px"));

                // Dragging: the halfway value puts the thumb halfway down what the track leaves it.
                bar.Value = bar.Maximum / 2;
                bar.UpdateLayout();
                var track = Descendants<Track>(bar).First();
                var top = thumb.TranslatePoint(new Point(0, 0), track).Y;
                Assert.InRange(top, (track.ActualHeight - thumb.ActualHeight) / 2 - 2, (track.ActualHeight - thumb.ActualHeight) / 2 + 2);
            });
        });
    }

    [Fact]
    public void The_value_picker_width_comes_from_every_value_not_the_rows_on_screen()
    {
        UiThread.Run(() =>
        {
            // Short values on top, the longest near the bottom: sizing to the rows on screen would widen it on the way down.
            var values = Enumerable.Range(0, 3000).Select(i => new ColumnValue($"App.{i}", 1)).ToList();
            const string longest = "Microsoft.VisualStudio.2022.BuildTools.Preview.Extra";
            values.Insert(2990, new ColumnValue(longest, 2));
            var host = new Border();
            var picker = ColumnFilterDialog.BuildValuePicker(host, new ColumnFilterDialog.Column("id", "ID"), values, new List<string>(), () => { });
            host.Child = picker.Card;
            var widths = new List<double>();
            var errors = UiThread.Render(new Grid { Children = { host }, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top },
                "picker-long-values", width: 700, height: 520, whileShown: _ =>
                {
                    picker.Card.UpdateLayout();
                    widths.Add(picker.Card.ActualWidth);
                    picker.List.ScrollIntoView(picker.List.Items.Cast<ColumnFilterDialog.ValuePick>().Single(v => v.Value == longest));
                    UiThread.Pump(TimeSpan.FromMilliseconds(200));
                    picker.Card.UpdateLayout();
                    widths.Add(picker.Card.ActualWidth);

                    // The longest value is on screen now, drawn whole.
                    var text = Descendants<TextBlock>(picker.List).Single(t => t.Text.StartsWith(longest, StringComparison.Ordinal));
                    var full = new FormattedText(text.Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch), text.FontSize, Brushes.Black,
                        VisualTreeHelper.GetDpi(text).PixelsPerDip).WidthIncludingTrailingWhitespace;
                    _out.WriteLine($"card {string.Join(" -> ", widths.Select(w => w.ToString("0.#")))}, text {text.ActualWidth:0.#} of {full:0.#}");
                    Assert.True(text.ActualWidth >= full - 0.5, $"the longest value is cut: {text.ActualWidth:0.#} of {full:0.#}");
                });
            Assert.Empty(UiThread.PathErrors(errors));
            Assert.Equal(widths[0], widths[1]);
            Assert.True(widths[0] > ColumnFilterDialog.PickerMinWidth);

            // A search narrows the rows, not the card.
            Assert.Equal(ColumnFilterDialog.PickerMinWidth, ColumnFilterDialog.PickerWidth(new[] { "a" }, new Typeface("Segoe UI"), 13, 1));
            Assert.Equal(ColumnFilterDialog.PickerMaxWidth, ColumnFilterDialog.PickerWidth(new[] { new string('W', 300) }, new Typeface("Segoe UI"), 13, 1));
        });
    }
}
