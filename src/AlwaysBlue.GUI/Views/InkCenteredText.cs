// AlwaysBlue: text centred by its ink, for the glyph or number inside a round badge. A TextBlock centres its line
// box, whose side bearings and descender space leave a check mark 1.5 px left and the digits half a pixel low in a
// 12-16 px circle. Wrapp and Unwrapped avoid it by drawing a Fluent symbol that holds its own circle
// (CheckmarkCircle24); AlwaysBlue's badges draw the circle themselves, so this element measures the glyphs' outline
// and draws the text with that outline's middle on its own middle, snapped to whole pixels so it stays crisp.
// BadgeCenteringTests renders each badge eight times larger and checks the ink's position.
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace AlwaysBlue.Views;

public sealed class InkCenteredText : FrameworkElement
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(InkCenteredText),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontFamilyProperty = System.Windows.Documents.TextElement.FontFamilyProperty.AddOwner(typeof(InkCenteredText),
        new FrameworkPropertyMetadata(SystemFonts.MessageFontFamily, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontSizeProperty = System.Windows.Documents.TextElement.FontSizeProperty.AddOwner(typeof(InkCenteredText),
        new FrameworkPropertyMetadata(SystemFonts.MessageFontSize, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontWeightProperty = System.Windows.Documents.TextElement.FontWeightProperty.AddOwner(typeof(InkCenteredText),
        new FrameworkPropertyMetadata(FontWeights.Normal, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ForegroundProperty = System.Windows.Documents.TextElement.ForegroundProperty.AddOwner(typeof(InkCenteredText),
        new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public FontFamily FontFamily { get => (FontFamily)GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }
    public double FontSize { get => (double)GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    public FontWeight FontWeight { get => (FontWeight)GetValue(FontWeightProperty); set => SetValue(FontWeightProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    private FormattedText? Format()
    {
        if (string.IsNullOrEmpty(Text)) return null;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        return new FormattedText(Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily, FontStyles.Normal, FontWeight, FontStretches.Normal), FontSize, Foreground, dpi);
    }

    /// <summary>The ink's size, so the badge around it is sized by what is drawn.</summary>
    protected override Size MeasureOverride(Size availableSize)
    {
        var ft = Format();
        if (ft is null) return new Size(0, 0);
        var ink = ft.BuildGeometry(new Point(0, 0)).Bounds;
        return ink.IsEmpty ? new Size(ft.Width, ft.Height) : new Size(Math.Ceiling(ink.Width), Math.Ceiling(ink.Height));
    }

    protected override void OnRender(DrawingContext dc)
    {
        var ft = Format();
        if (ft is null) return;
        var ink = ft.BuildGeometry(new Point(0, 0)).Bounds;
        if (ink.IsEmpty) return;
        // The origin that puts the ink's middle on this element's middle, snapped to whole device pixels.
        var dpi = VisualTreeHelper.GetDpi(this);
        double Snap(double v, double scale) => Math.Round(v * scale) / scale;
        var x = Snap(RenderSize.Width / 2 - (ink.Left + ink.Width / 2), dpi.DpiScaleX);
        var y = Snap(RenderSize.Height / 2 - (ink.Top + ink.Height / 2), dpi.DpiScaleY);
        dc.DrawText(ft, new Point(x, y));
    }
}
