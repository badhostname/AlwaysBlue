// Ported from Unwrapped: src/Unwrapped.GUI/Controls/HeaderPanel.cs - keep near-verbatim; port fixes by diff.
// AlwaysBlue: layout panel for a view header. Children in order:
// [title] [fixed... e.g. the info button] [right content]. The right
// content is measured FIRST, with the width left after the fixed children
// and a reserve for the title; the title takes whatever remains and trims.
// So a long title never pushes the toolbar off the edge (the "Export is
// eclipsed" bug), and a toolbar that can adapt (AdaptiveToolbar) sees the
// real width it has instead of the infinite width a Grid's Auto column
// hands out. A collapsed title reserves nothing, and the right content then
// spans everything after the fixed children (it may stretch inside).
using System.Windows;
using System.Windows.Controls;

namespace AlwaysBlue.Controls;

public sealed class HeaderPanel : Panel
{
    /// <summary>Width reserved for the title before the right content is asked to shrink.</summary>
    public static readonly DependencyProperty TitleMinWidthProperty =
        DependencyProperty.Register(nameof(TitleMinWidth), typeof(double), typeof(HeaderPanel),
            new FrameworkPropertyMetadata(140.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double TitleMinWidth
    {
        get => (double)GetValue(TitleMinWidthProperty);
        set => SetValue(TitleMinWidthProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var children = InternalChildren;
        int n = children.Count;
        if (n == 0) return new Size(0, 0);

        var unbounded = new Size(double.PositiveInfinity, availableSize.Height);
        double height = 0;

        // Fixed middle children first (unbounded - they're small and rigid).
        double fixedWidth = 0;
        for (int i = 1; i < n - 1; i++)
        {
            children[i].Measure(unbounded);
            fixedWidth += children[i].DesiredSize.Width;
            height = Math.Max(height, children[i].DesiredSize.Height);
        }

        var title = children[0];
        UIElement? right = n >= 2 ? children[n - 1] : null;
        bool bounded = !double.IsPositiveInfinity(availableSize.Width);

        double rightWidth = 0;
        if (right is not null)
        {
            var reserve = title.Visibility == Visibility.Collapsed ? 0 : TitleMinWidth;
            var rightAvail = bounded
                ? Math.Max(0, availableSize.Width - fixedWidth - reserve)
                : double.PositiveInfinity;
            right.Measure(new Size(rightAvail, availableSize.Height));
            rightWidth = right.DesiredSize.Width;
            height = Math.Max(height, right.DesiredSize.Height);
        }

        var titleAvail = bounded
            ? Math.Max(0, availableSize.Width - fixedWidth - rightWidth)
            : double.PositiveInfinity;
        title.Measure(new Size(titleAvail, availableSize.Height));
        height = Math.Max(height, title.DesiredSize.Height);

        var width = title.DesiredSize.Width + fixedWidth + rightWidth;
        return new Size(bounded ? Math.Min(width, availableSize.Width) : width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var children = InternalChildren;
        int n = children.Count;
        if (n == 0) return finalSize;

        double x = 0;
        // Title, then the fixed children, left to right.
        for (int i = 0; i < Math.Max(1, n - 1); i++)
        {
            var w = children[i].DesiredSize.Width;
            children[i].Arrange(new Rect(x, 0, w, finalSize.Height));
            x += w;
        }
        if (n >= 2)
        {
            // Right content hugs the right edge, never overlapping what's left
            // of it; with no title it takes the whole rest of the row.
            var right = children[n - 1];
            if (children[0].Visibility == Visibility.Collapsed)
            {
                right.Arrange(new Rect(x, 0, Math.Max(0, finalSize.Width - x), finalSize.Height));
                return finalSize;
            }
            var w = right.DesiredSize.Width;
            var rx = Math.Max(x, finalSize.Width - w);
            right.Arrange(new Rect(rx, 0, w, finalSize.Height));
        }
        return finalSize;
    }
}
