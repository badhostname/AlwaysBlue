// AlwaysBlue: typing in a list goes to its search box. Set
// helpers:TypeToSearch.Target="CatalogSearch" (the search box's AutomationId) on a
// DataGrid or ListBox: a printable character typed while the list has focus
// moves the focus to the box (found in the same view) and adds the character,
// so a technician can just start typing a name. Space, Enter and shortcuts keep
// their list meaning. An id rather than an element: the box usually sits in a
// ViewHeader, whose name scope ElementName cannot reach.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AlwaysBlue.Helpers;

public static class TypeToSearch
{
    public static readonly DependencyProperty TargetProperty = DependencyProperty.RegisterAttached(
        "Target", typeof(string), typeof(TypeToSearch), new PropertyMetadata(null, OnTargetChanged));

    public static string? GetTarget(DependencyObject d) => (string?)d.GetValue(TargetProperty);
    public static void SetTarget(DependencyObject d, string? value) => d.SetValue(TargetProperty, value);

    private static void OnTargetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement list) return;
        list.PreviewTextInput -= OnTextInput;
        if (e.NewValue is string { Length: > 0 }) list.PreviewTextInput += OnTextInput;
    }

    /// <summary>The TextBox with this AutomationId in the view (the outermost UserControl) that holds the list.</summary>
    public static TextBox? FindBox(DependencyObject list, string id)
    {
        DependencyObject? view = null;
        for (var d = list; d is not null; d = System.Windows.Media.VisualTreeHelper.GetParent(d))
            if (d is UserControl) view = d;
        return view is null ? null : Find(view);

        TextBox? Find(DependencyObject root)
        {
            for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (child is TextBox t && System.Windows.Automation.AutomationProperties.GetAutomationId(t) == id) return t;
                if (Find(child) is { } found) return found;
            }
            return null;
        }
    }

    /// <summary>Whether this typed text belongs in the search box: a letter, digit or punctuation, no control keys.</summary>
    public static bool IsSearchText(string text, ModifierKeys modifiers)
    {
        if (string.IsNullOrEmpty(text) || (modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0) return false;
        foreach (var c in text)
            if (char.IsControl(c) || char.IsWhiteSpace(c)) return false;
        return true;
    }

    private static void OnTextInput(object sender, TextCompositionEventArgs e)
    {
        if (sender is not DependencyObject d || GetTarget(d) is not { } id || FindBox(d, id) is not { } box) return;
        // A cell or a box inside the list (an edit field) keeps its own typing.
        if (e.OriginalSource is TextBox) return;
        if (!IsSearchText(e.Text, Keyboard.Modifiers)) return;
        box.Focus();
        box.Text += e.Text;
        box.CaretIndex = box.Text.Length;
        e.Handled = true;
    }
}
