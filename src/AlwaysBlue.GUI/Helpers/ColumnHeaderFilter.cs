// AlwaysBlue: right-click a column header to filter on that column. Set
// helpers:ColumnHeaderFilter.Command="{Binding FilterByColumnCommand}" on a DataGrid and
// helpers:ColumnHeaderFilter.Key="source" on each column that maps to a filterable column
// (ListFilters.cs). The menu offers "Filter by <Header>…" (the command runs with the key),
// "Filter by column…" (no key) and, while conditions are in force, "Clear column filters".
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace AlwaysBlue.Helpers;

public static class ColumnHeaderFilter
{
    public static readonly DependencyProperty CommandProperty = DependencyProperty.RegisterAttached(
        "Command", typeof(ICommand), typeof(ColumnHeaderFilter), new PropertyMetadata(null, OnCommandChanged));

    public static ICommand? GetCommand(DependencyObject d) => (ICommand?)d.GetValue(CommandProperty);
    public static void SetCommand(DependencyObject d, ICommand? value) => d.SetValue(CommandProperty, value);

    /// <summary>Clear column filters, offered while <see cref="IsActiveProperty"/> is true.</summary>
    public static readonly DependencyProperty ClearCommandProperty = DependencyProperty.RegisterAttached(
        "ClearCommand", typeof(ICommand), typeof(ColumnHeaderFilter), new PropertyMetadata(null));

    public static ICommand? GetClearCommand(DependencyObject d) => (ICommand?)d.GetValue(ClearCommandProperty);
    public static void SetClearCommand(DependencyObject d, ICommand? value) => d.SetValue(ClearCommandProperty, value);

    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.RegisterAttached(
        "IsActive", typeof(bool), typeof(ColumnHeaderFilter), new PropertyMetadata(false));

    public static bool GetIsActive(DependencyObject d) => (bool)d.GetValue(IsActiveProperty);
    public static void SetIsActive(DependencyObject d, bool value) => d.SetValue(IsActiveProperty, value);

    /// <summary>The filterable column a DataGrid column stands for (its key in ListFilters.cs).</summary>
    public static readonly DependencyProperty KeyProperty = DependencyProperty.RegisterAttached(
        "Key", typeof(string), typeof(ColumnHeaderFilter), new PropertyMetadata(null));

    public static string? GetKey(DependencyObject d) => (string?)d.GetValue(KeyProperty);
    public static void SetKey(DependencyObject d, string? value) => d.SetValue(KeyProperty, value);

    private static void OnCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid grid) return;
        grid.PreviewMouseRightButtonUp -= OnRightClick;
        if (e.NewValue is not null) grid.PreviewMouseRightButtonUp += OnRightClick;
    }

    private static void OnRightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGrid grid || HeaderUnder(e.OriginalSource as DependencyObject) is not { Column: { } column } header) return;
        var menu = MenuFor(grid, column);
        if (menu is null) return;
        menu.PlacementTarget = header;
        menu.IsOpen = true;
        e.Handled = true;
    }

    /// <summary>The menu a right-click on <paramref name="column"/>'s header opens (null when the grid has no filter command).</summary>
    public static ContextMenu? MenuFor(DataGrid grid, DataGridColumn column)
    {
        if (GetCommand(grid) is not { } command) return null;
        var menu = new ContextMenu();
        var key = GetKey(column);
        if (key is not null)
        {
            var header = column.Header as string ?? key;
            menu.Items.Add(new MenuItem { Header = $"Filter by {header}…", Command = command, CommandParameter = key });
        }
        menu.Items.Add(new MenuItem { Header = "Filter by column…", Command = command, CommandParameter = null });
        if (GetIsActive(grid) && GetClearCommand(grid) is { } clear)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = "Clear column filters", Command = clear });
        }
        return menu;
    }

    private static DataGridColumnHeader? HeaderUnder(DependencyObject? d)
    {
        for (; d is not null; d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is DataGridColumnHeader h) return h;
        return null;
    }
}
