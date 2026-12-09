// AlwaysBlue: a button whose ContextMenu opens under it on a click: More menus and the ▾ half of a split
// button (Run now, Run scheduled apps now). Set helpers:MenuButton.OpensMenu="True" and give the button a
// ContextMenu; the menu takes the button's DataContext, so its items bind as the button does.
using System.Windows;
using System.Windows.Controls.Primitives;

namespace AlwaysBlue.Helpers;

public static class MenuButton
{
    public static readonly DependencyProperty OpensMenuProperty = DependencyProperty.RegisterAttached(
        "OpensMenu", typeof(bool), typeof(MenuButton), new PropertyMetadata(false, OnOpensMenuChanged));

    public static bool GetOpensMenu(DependencyObject d) => (bool)d.GetValue(OpensMenuProperty);
    public static void SetOpensMenu(DependencyObject d, bool value) => d.SetValue(OpensMenuProperty, value);

    private static void OnOpensMenuChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ButtonBase button) return;
        button.Click -= OnClick;
        if (e.NewValue is true) button.Click += OnClick;
    }

    private static void OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is ButtonBase button) Open(button);
    }

    /// <summary>Opens the button's menu under it. False when it has none.</summary>
    public static bool Open(ButtonBase button)
    {
        if (button.ContextMenu is not { } menu) return false;
        menu.DataContext = button.DataContext;
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
        return true;
    }
}
