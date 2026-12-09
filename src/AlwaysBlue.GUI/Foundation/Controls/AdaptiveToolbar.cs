// AlwaysBlue: a toolbar that fits the width it is given, so a view header never cuts its buttons off.
// Children sit left to right, centred, Spacing apart. When they do not fit:
//   1. fields marked Shrinks (a search box, a path) give up width, rightmost first, from their preferred width (MaxWidth, or
//      what they ask for) down to their MinWidth;
//   2. children with a CompactOrder turn compact, lowest order first: IsCompact (inherited) is set on them,
//      and the ToolbarLabel / ToolbarIcon styles (SharedStyles.xaml) hide the words and keep the icon.
// The tooltip and AutomationProperties.Name still say what a compact button does.
// HeaderPanel measures the right content with the width it really has, so this panel sees that width.
using System.Windows;
using System.Windows.Controls;

namespace AlwaysBlue.Controls;

public sealed class AdaptiveToolbar : Panel
{
    public static readonly DependencyProperty SpacingProperty =
        DependencyProperty.Register(nameof(Spacing), typeof(double), typeof(AdaptiveToolbar),
            new FrameworkPropertyMetadata(8.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>The gap between two visible children.</summary>
    public double Spacing
    {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    /// <summary>When a child turns compact: 1 first, then 2 and so on. 0 (the default) never does.</summary>
    public static readonly DependencyProperty CompactOrderProperty =
        DependencyProperty.RegisterAttached("CompactOrder", typeof(int), typeof(AdaptiveToolbar),
            new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    public static int GetCompactOrder(DependencyObject d) => (int)d.GetValue(CompactOrderProperty);
    public static void SetCompactOrder(DependencyObject d, int value) => d.SetValue(CompactOrderProperty, value);

    /// <summary>A field that gives up width (down to its MinWidth) before any button turns compact.</summary>
    public static readonly DependencyProperty ShrinksProperty =
        DependencyProperty.RegisterAttached("Shrinks", typeof(bool), typeof(AdaptiveToolbar),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    public static bool GetShrinks(DependencyObject d) => (bool)d.GetValue(ShrinksProperty);
    public static void SetShrinks(DependencyObject d, bool value) => d.SetValue(ShrinksProperty, value);

    /// <summary>Set by the panel on a child it made compact; inherited, so a label anywhere inside can hide.</summary>
    public static readonly DependencyProperty IsCompactProperty =
        DependencyProperty.RegisterAttached("IsCompact", typeof(bool), typeof(AdaptiveToolbar),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetIsCompact(DependencyObject d) => (bool)d.GetValue(IsCompactProperty);
    public static void SetIsCompact(DependencyObject d, bool value) => d.SetValue(IsCompactProperty, value);

    private double[] _widths = Array.Empty<double>();

    protected override Size MeasureOverride(Size availableSize)
    {
        var children = InternalChildren;
        var n = children.Count;
        _widths = new double[n];
        var height = availableSize.Height;
        var unbounded = new Size(double.PositiveInfinity, height);

        // Everything at its widest first.
        for (var i = 0; i < n; i++)
        {
            var c = children[i];
            if (GetIsCompact(c)) { c.ClearValue(IsCompactProperty); InvalidateTree(c); }
            c.Measure(unbounded);
            _widths[i] = Preferred(c);
        }

        var total = Total(children);
        if (!double.IsPositiveInfinity(availableSize.Width) && total > availableSize.Width)
        {
            // 1. Fields give up width, the rightmost first (a log path trims before the search box narrows).
            var excess = total - availableSize.Width;
            for (var i = n - 1; i >= 0 && excess > 0; i--)
            {
                var c = children[i];
                if (c.Visibility == Visibility.Collapsed || !GetShrinks(c)) continue;
                var floor = c is FrameworkElement fe ? fe.MinWidth + fe.Margin.Left + fe.Margin.Right : 0;
                var give = Math.Min(excess, Math.Max(0, _widths[i] - floor));
                _widths[i] -= give;
                excess -= give;
            }
            total = Total(children);

            // 2. Buttons turn compact, lowest order first, until the row fits.
            var order = Enumerable.Range(0, n)
                .Where(i => children[i].Visibility != Visibility.Collapsed && GetCompactOrder(children[i]) > 0)
                .OrderBy(i => GetCompactOrder(children[i])).ThenByDescending(i => i);
            foreach (var i in order)
            {
                if (total <= availableSize.Width) break;
                var c = children[i];
                SetIsCompact(c, true);
                InvalidateTree(c);
                c.Measure(unbounded);
                _widths[i] = Preferred(c);
                total = Total(children);
            }
        }

        // Fields are measured at the width they get, so a TextBox or a trimming TextBlock lays out to it.
        var tallest = 0.0;
        for (var i = 0; i < n; i++)
        {
            var c = children[i];
            if (GetShrinks(c)) c.Measure(new Size(_widths[i], height));
            tallest = Math.Max(tallest, c.DesiredSize.Height);
        }
        return new Size(total, tallest);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var children = InternalChildren;
        var x = 0.0;
        var first = true;
        for (var i = 0; i < children.Count && i < _widths.Length; i++)
        {
            var c = children[i];
            if (c.Visibility == Visibility.Collapsed) continue;
            if (!first) x += Spacing;
            first = false;
            var h = Math.Min(c.DesiredSize.Height, finalSize.Height);
            c.Arrange(new Rect(x, (finalSize.Height - h) / 2, _widths[i], h));
            x += _widths[i];
        }
        return finalSize;
    }

    /// <summary>
    /// A label hidden deep inside a button invalidates only its own parent, and Measure on the button returns its
    /// old size while the button itself is not dirty: mark the whole (small) subtree, so the next Measure walks it
    /// now, inside this pass, and leaves nothing queued for another one.
    /// </summary>
    private static void InvalidateTree(DependencyObject d)
    {
        if (d is UIElement u) u.InvalidateMeasure();
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++)
            InvalidateTree(System.Windows.Media.VisualTreeHelper.GetChild(d, i));
    }

    /// <summary>A field's preferred width is its MaxWidth when it states one; anything else asks for what it measured.</summary>
    private static double Preferred(UIElement c)
    {
        if (c.Visibility == Visibility.Collapsed) return 0;
        if (GetShrinks(c) && c is FrameworkElement fe && !double.IsPositiveInfinity(fe.MaxWidth))
            return fe.MaxWidth + fe.Margin.Left + fe.Margin.Right;
        return c.DesiredSize.Width;
    }

    private double Total(UIElementCollection children)
    {
        double total = 0;
        var visible = 0;
        for (var i = 0; i < children.Count; i++)
        {
            if (children[i].Visibility == Visibility.Collapsed) continue;
            total += _widths[i];
            visible++;
        }
        return total + Math.Max(0, visible - 1) * Spacing;
    }
}
