// The open-dropdown scroll guard reaches every ComboBox of the policy editor, including the ones that are
// Collapsed when the view loads (a field shown only for some choices, a detail shown on selection): WPF never
// raises Loaded on those, so the guard also hooks a ComboBox on the press or focus that must come before its
// list opens. Nothing here opens a list (a Popup is a real window on the desktop); the hook itself is checked.
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AlwaysBlue.Helpers;
using AlwaysBlue.ViewModels;
using AlwaysBlue.Views;
using Xunit;

namespace AlwaysBlue.GUI.Tests;

public class DropDownGuardTests
{
    /// <summary>True when the guard's handler is on the ComboBox's DropDownOpened (kept in its EventHandlersStore).</summary>
    private static bool Guarded(ComboBox cb)
    {
        var key = typeof(ComboBox).GetField("DropDownOpenedKey", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        var store = typeof(UIElement).GetProperty("EventHandlersStore", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(cb);
        if (store is null) return false;
        var get = store.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .First(m => m.Name == "Get" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == key.GetType());
        return get.Invoke(store, new[] { key }) is Delegate d && d.GetInvocationList().Count(h => h.Method.DeclaringType == typeof(ScrollBubbling)) == 1;
    }

    [Fact]
    public void Every_policy_editor_dropdown_is_guarded_by_the_time_it_can_open()
    {
        UiThread.Run(() =>
        {
            ScrollBubbling.RegisterDropDownScrollGuard();
            var g = Gui.Get();
            g.Apps.Load();
            UiThread.PumpUntil(() => !g.Apps.IsLoading && g.Apps.Rows.Cast<object>().Any(), TimeSpan.FromSeconds(20));
            g.Apps.SelectedRow = g.Apps.Rows.Cast<AppRow>().First(r => r.Entry is not null);
            var editor = g.Apps.Editor!;
            try
            {
                var errors = UiThread.Render(new AppsView { DataContext = g.Apps }, "dropdown-guard", width: 1440, height: 900, whileShown: v =>
                {
                    foreach (var exp in Descendants<Expander>(v)) exp.IsExpanded = true;
                    UiThread.Pump(TimeSpan.FromMilliseconds(300));
                    v.UpdateLayout();
                    var combos = Descendants<ComboBox>(v).ToList();
                    Assert.True(combos.Count >= 15, $"only {combos.Count} ComboBoxes in the editor");
                    // The visible ones were hooked when the view loaded.
                    Assert.All(combos.Where(c => c.IsVisible), c => Assert.True(Guarded(c), $"not guarded: {c.ToolTip}"));

                    // A hidden one (Late runs allowed for, the bundle template, a step's verb...) was not reached by Loaded.
                    var hidden = combos.Where(c => !c.IsVisible).ToList();
                    Assert.NotEmpty(hidden);
                    foreach (var cb in hidden)
                    {
                        // The press that opens it hooks it first; a second press does not hook it twice.
                        cb.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseDownEvent });
                        cb.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseDownEvent });
                        Assert.True(Guarded(cb), $"not guarded after a press: {cb.ToolTip}");
                    }

                    // Keyboard focus (Tab, then Alt+Down) hooks one just the same.
                    var fresh = new ComboBox();
                    Assert.False(Guarded(fresh));
                    fresh.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount, null, fresh) { RoutedEvent = UIElement.PreviewGotKeyboardFocusEvent });
                    Assert.True(Guarded(fresh));
                });
                Assert.Empty(UiThread.PathErrors(errors));
            }
            finally { editor.IsDirty = false; g.Apps.SelectedRow = null; }
        });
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
}
