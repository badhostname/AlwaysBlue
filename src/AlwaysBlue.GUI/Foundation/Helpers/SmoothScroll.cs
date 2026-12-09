// Ported from Unwrapped: src/Unwrapped.GUI/Foundation/Helpers/SmoothScroll.cs - keep near-verbatim; port fixes by diff.
// Ported from Wrapp: src/Wrapp.GUI/Helpers/SmoothScroll.cs, then made the
// app-wide standard (2026-10-02): Wrapp attaches the wheel step per viewer,
// which never reached a Wpf.Ui ListBox (see Install). The wheel arithmetic
// is unchanged; the inner-first rule gained EndTolerance (Wrapp lacks it).
// Port fixes to either by diff. AlwaysBlue: + Wrapp 1.0.6's open-dropdown check.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AlwaysBlue.Helpers;

/// <summary>
/// The app's one wheel-scrolling standard. Every <see cref="ScrollViewer"/> in
/// every window - a page, a dialog, a list's or a table's own viewer, one
/// built in code - scrolls <see cref="Step"/> device-independent pixels per
/// wheel notch, in proportion to the wheel's delta (a precision touchpad's
/// small deltas move a little each, instead of WPF's fixed 48px per event,
/// which is what made lists judder), and a nested scrollable that can still
/// move gets the wheel before the viewer around it. Lists and tables scroll by
/// pixels, not by whole items or groups.
///
/// <para>Installed once, in <c>App.OnStartup</c>. Views do nothing: there is
/// no attached property to set and nothing to forget, and
/// <c>ScrollStandardTests</c> fails if a view opts back into item scrolling.</para>
/// </summary>
public static class SmoothScroll
{
    /// <summary>Pixels scrolled per standard wheel notch (delta 120).</summary>
    public const double Step = 50.0;

    private static int _installed;

    /// <summary>
    /// Applies the standard to every ScrollViewer and every list in the app.
    /// Idempotent. Must run before the first window is built.
    /// <para>A class handler, not a style or an attached property, because the
    /// themed controls' viewers are not all <see cref="ScrollViewer"/>: a
    /// Wpf.Ui ListBox's is a <c>Wpf.Ui.Controls.PassiveScrollViewer</c>, which
    /// an implicit <c>Style TargetType="ScrollViewer"</c> never matches - the
    /// per-view pattern this replaces silently did nothing on every ListBox
    /// (Properties' families and table, the explorer cards, Logs). Class
    /// handlers run for subclasses too.</para>
    /// <para>Pixel scrolling is the type default for ListBox (and so ListView)
    /// and DataGrid, the way WPF itself makes it TreeView's; markup that sets
    /// the unit locally still wins, and the lint test forbids setting it back
    /// to Item. An item-unit list (a ComboBox's dropdown) keeps WPF's wheel.</para>
    /// </summary>
    public static void Install()
    {
        if (Interlocked.Exchange(ref _installed, 1) == 1) return;
        EventManager.RegisterClassHandler(typeof(ScrollViewer), UIElement.PreviewMouseWheelEvent,
            new MouseWheelEventHandler(OnPreviewMouseWheel));
        VirtualizingPanel.ScrollUnitProperty.OverrideMetadata(typeof(ListBox), new FrameworkPropertyMetadata(ScrollUnit.Pixel));
        VirtualizingPanel.ScrollUnitProperty.OverrideMetadata(typeof(DataGrid), new FrameworkPropertyMetadata(ScrollUnit.Pixel));
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer sv) return;

        // Item-scrolling viewers measure offsets in items, not pixels -- a fixed
        // pixel step would be nonsensical there, so leave their default behavior.
        // EXCEPTION: a virtualized list with VirtualizingPanel.ScrollUnit="Pixel"
        // keeps CanContentScroll=true (virtualization needs it) but its offsets
        // ARE pixels - the gentle step applies there exactly like on a plain
        // viewer (every ListBox and DataGrid, by the default above).
        if (sv.CanContentScroll && !HasPixelScrollUnit(sv)) return;

        // A wheel over an open dropdown list belongs to the list alone. This
        // TUNNEL handler on the page viewer runs before the list's own
        // scroller sees the event; scrolling the page here would slide it out
        // from under the open popup (which cannot follow), even when the list
        // itself has nothing left to scroll. (Wrapp 1.0.6, def6be2.)
        if (ScrollBubbling.WheelIsOverOpenDropDown(e)) return;

        // INNER-FIRST: this handler runs during the TUNNEL phase on the OUTER
        // viewer, i.e. BEFORE any nested scrollable (a read-only preview
        // TextBox's internal viewer, a fixed-height JSON wrapper) ever sees
        // the event. Handling unconditionally made every nested preview dead
        // to the wheel (the field-reported Inventory/Settings bug). When a
        // nested scrollable between the wheel target and this viewer can
        // still move in the wheel's direction, stand aside -- the class
        // handler runs again on that viewer and it scrolls; once it's
        // exhausted, we scroll.
        if (NestedScrollableCanConsume(sv, e.OriginalSource, e.Delta)) return;

        sv.ScrollToVerticalOffset(sv.VerticalOffset - (e.Delta / 120.0) * Step);
        e.Handled = true;
    }

    /// <summary>Pixel-unit virtualized list: offsets are pixels despite
    /// CanContentScroll being true (its templated parent is the ItemsControl
    /// carrying the attached ScrollUnit). Only a virtualizing panel reads the
    /// unit: a list hosted in a plain StackPanel scrolls by items whatever it
    /// says, and a pixel step there would jump fifty items.</summary>
    private static bool HasPixelScrollUnit(ScrollViewer sv)
        => sv.TemplatedParent is ItemsControl ic
           && VirtualizingPanel.GetScrollUnit(ic) == ScrollUnit.Pixel
           && sv.Content is ItemsPresenter presenter
           && System.Windows.Media.VisualTreeHelper.GetChildrenCount(presenter) > 0
           && System.Windows.Media.VisualTreeHelper.GetChild(presenter, 0) is VirtualizingPanel;

    /// <summary>
    /// Less than this left to scroll is the end. A virtualized list's offset
    /// and its scrollable height are sums of row heights that differ in the
    /// last bits (5254.4 against 5254.400000000001): compared exactly, an
    /// exhausted list kept claiming the wheel and the page around it never
    /// scrolled again.
    /// </summary>
    private const double EndTolerance = 0.5;

    /// <summary>
    /// True when a ScrollViewer strictly between <paramref name="originalSource"/>
    /// and <paramref name="outer"/> can still scroll in the wheel's direction.
    /// Walks the visual tree (logical hops for content elements like Run).
    /// </summary>
    private static bool NestedScrollableCanConsume(
        ScrollViewer outer, object originalSource, int delta)
    {
        var node = originalSource as DependencyObject;
        while (node is not null && !ReferenceEquals(node, outer))
        {
            if (node is ScrollViewer inner && inner.ScrollableHeight > EndTolerance)
            {
                var canScrollUp   = delta > 0 && inner.VerticalOffset > EndTolerance;
                var canScrollDown = delta < 0 && inner.VerticalOffset < inner.ScrollableHeight - EndTolerance;
                if (canScrollUp || canScrollDown) return true;
            }
            node = node is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }
        return false;
    }
}
