using System.Windows;
using System.Windows.Controls;
using AlwaysBlue.Services;

namespace AlwaysBlue.Views;

public partial class AppIcon : UserControl
{
    public static readonly DependencyProperty VisualProperty =
        DependencyProperty.Register(nameof(Visual), typeof(AppVisual), typeof(AppIcon), new PropertyMetadata(null));

    public static readonly DependencyProperty SizeProperty =
        DependencyProperty.Register(nameof(Size), typeof(double), typeof(AppIcon), new PropertyMetadata(20.0, (d, _) => ((AppIcon)d).OnSizeChanged()));

    public AppIcon()
    {
        InitializeComponent();
        OnSizeChanged();
    }

    /// <summary>The app's picture and its loader (null: the glyph only).</summary>
    public AppVisual? Visual
    {
        get => (AppVisual?)GetValue(VisualProperty);
        set => SetValue(VisualProperty, value);
    }

    /// <summary>Width and height in pixels.</summary>
    public double Size
    {
        get => (double)GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    public static readonly DependencyProperty GlyphSizeProperty =
        DependencyProperty.Register(nameof(GlyphSize), typeof(double), typeof(AppIcon), new PropertyMetadata(14.0));

    /// <summary>The glyph's font size, from Size.</summary>
    public double GlyphSize
    {
        get => (double)GetValue(GlyphSizeProperty);
        private set => SetValue(GlyphSizeProperty, value);
    }

    private void OnSizeChanged() => GlyphSize = Math.Max(10, Math.Round(Size * 0.7));
}
