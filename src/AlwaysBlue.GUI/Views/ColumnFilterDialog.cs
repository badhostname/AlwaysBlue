// Ported from Unwrapped: src/Unwrapped.GUI/Views/ExplorerView.xaml.cs (FilterButton_Click, ShowValuePicker, ValuePick,
// FilterConditionRow) - keep near-verbatim; port fixes by diff.
// AlwaysBlue changes: a reusable class over any list (the Catalog and Apps) instead of the explorer's code-behind;
// operators show as words (FilterOps); a column can be passed to start a condition on it (a column header's
// "Filter by ..." menu), with "is one of" when the column holds few values; Build is separate from Show so the
// GUI tests render the dialog's content without showing a window; the value picker has Select all next to Clear,
// and its width is fixed from the longest value up front (the virtualised list only measures the rows on screen,
// so sizing to content made the popup widen as you scrolled).
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using AlwaysBlue.Services;
using AlwaysBlue.ViewModels;

namespace AlwaysBlue.Views;

public static class ColumnFilterDialog
{
    /// <summary>A column the dialog offers: its key and its header.</summary>
    public sealed record Column(string Key, string Header);

    /// <summary>The dialog's content and the way to read the conditions back from it.</summary>
    public sealed record Form(StackPanel Host, Func<List<ColumnCondition>> Read, int RowCount);

    /// <summary>Columns with few values start with "is one of" when picked from a header; more than this, with "contains".</summary>
    public const int PickerThreshold = 60;

    /// <summary>
    /// Shows the dialog over <paramref name="active"/> (or one empty row) and returns the conditions to apply, or
    /// null when cancelled. An empty list means "clear the filter".
    /// </summary>
    public static async Task<IReadOnlyList<ColumnCondition>?> ShowAsync(string title, IReadOnlyList<Column> columns,
        IReadOnlyList<ColumnCondition> active, Func<string, IReadOnlyList<ColumnValue>> distinct, string? startColumn = null)
    {
        if (columns.Count == 0) return null;
        var form = Build(columns, active, distinct, startColumn);
        var ok = await FluentDialog.ShowFormAsync(title, form.Host, "Apply", "Cancel", 860);
        return ok ? form.Read() : null;
    }

    /// <summary>The dialog's content: the condition rows (reopened on <paramref name="active"/>), Add condition, Clear all.</summary>
    public static Form Build(IReadOnlyList<Column> columns, IReadOnlyList<ColumnCondition> active,
        Func<string, IReadOnlyList<ColumnValue>> distinct, string? startColumn = null)
    {
        var rowsPanel = new StackPanel();
        var conditions = new List<ConditionRow>();
        var joinGroup = Guid.NewGuid().ToString("N");

        void Render()
        {
            rowsPanel.Children.Clear();
            for (var i = 0; i < conditions.Count; i++)
            {
                if (i > 0) rowsPanel.Children.Add(conditions[i].JoinPanel);
                rowsPanel.Children.Add(conditions[i].RowPanel);
            }
        }

        void AddRow(ColumnCondition? existing)
        {
            var prop = new ComboBox { ItemsSource = columns, DisplayMemberPath = nameof(Column.Header), MinWidth = 170, Margin = new Thickness(0, 0, 6, 0) };
            prop.SelectedItem = existing is null ? columns[0]
                : columns.FirstOrDefault(p => string.Equals(p.Key, existing.Column, StringComparison.Ordinal)) ?? columns[0];
            AutomationProperties_Set(prop, "FilterColumn");
            var op = new ComboBox { ItemsSource = FilterOps.All, DisplayMemberPath = "Label", SelectedValuePath = "Value", Margin = new Thickness(0, 0, 6, 0), MinWidth = 140 };
            op.SelectedValue = existing is not null && FilterOps.All.Any(o => o.Value == existing.Op) ? existing.Op : "contains";
            AutomationProperties_Set(op, "FilterOp");
            var value = new TextBox { MinWidth = 180, FontSize = 13, Text = existing?.Value ?? "", VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties_Set(value, "FilterValue");
            // "is one of" / "is none of" tick values from the column itself, so they get a picker where the other
            // ops get the value box; "has a value" / "is empty" take no value, so the box greys out.
            var picked = new List<string>(existing?.ValueList ?? Array.Empty<string>());
            var values = new Button
            {
                MinWidth = 180, Padding = new Thickness(8, 3, 8, 3),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                ToolTip = "Tick the values to match: the condition matches any of them",
            };
            AutomationProperties_Set(values, "FilterValues");
            void SyncPickerLabel() => values.Content = picked.Count switch
            {
                0 => "Select values…",
                1 => picked[0],
                _ => $"{picked.Count} values",
            };
            SyncPickerLabel();
            values.Click += (_, _) =>
            {
                if (prop.SelectedItem is Column c) ShowValuePicker(values, c, distinct(c.Key), picked, SyncPickerLabel);
            };

            void SyncInputs()
            {
                var current = op.SelectedValue as string ?? "contains";
                var multi = ColumnCondition.IsMultiValue(current);
                value.Visibility = multi ? Visibility.Collapsed : Visibility.Visible;
                value.IsEnabled = !ColumnCondition.IsUnary(current);
                values.Visibility = multi ? Visibility.Visible : Visibility.Collapsed;
            }
            op.SelectionChanged += (_, _) => SyncInputs();
            // A different column invalidates values ticked from the old one.
            prop.SelectionChanged += (_, _) =>
            {
                if (picked.Count == 0) return;
                picked.Clear();
                SyncPickerLabel();
            };
            SyncInputs();
            var remove = new Button
            {
                Content = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 10 },
                Padding = new Thickness(6, 3, 6, 3), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Remove this condition",
            };
            var rowPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 6),
                Children = { prop, op, value, values, remove },
            };
            // The and/or switch sits between the condition before and this one.
            var and = new RadioButton { Content = "and", GroupName = joinGroup + conditions.Count, IsChecked = !(existing?.IsOr ?? false), Padding = new Thickness(9, 1, 9, 1), FontSize = 11 };
            var or = new RadioButton { Content = "or", GroupName = joinGroup + conditions.Count, IsChecked = existing?.IsOr ?? false, Padding = new Thickness(9, 1, 9, 1), FontSize = 11, Margin = new Thickness(4, 0, 0, 0) };
            and.SetResourceReference(FrameworkElement.StyleProperty, typeof(ToggleButton));
            or.SetResourceReference(FrameworkElement.StyleProperty, typeof(ToggleButton));
            var joinPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(24, 0, 0, 6), Children = { and, or } };
            var row = new ConditionRow(rowPanel, joinPanel, prop, op, value, or, picked);
            remove.Click += (_, _) => { conditions.Remove(row); if (conditions.Count == 0) AddRow(null); Render(); };
            conditions.Add(row);
        }

        // Reopen on what is in force; a column picked from its header gets a new condition of its own.
        foreach (var f in active) AddRow(f);
        if (startColumn is not null && columns.Any(c => c.Key == startColumn))
        {
            var few = distinct(startColumn).Count is > 0 and <= PickerThreshold;
            AddRow(new ColumnCondition(startColumn, few ? "in" : "contains"));
        }
        if (conditions.Count == 0) AddRow(null);
        Render();

        var addButton = new Button { Content = "+ Add condition", Padding = new Thickness(10, 3, 10, 3), HorizontalAlignment = HorizontalAlignment.Left };
        addButton.Click += (_, _) => { AddRow(null); Render(); };
        var clearButton = new Button { Content = "Clear all", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(8, 0, 0, 0) };
        clearButton.Click += (_, _) => { conditions.Clear(); AddRow(null); Render(); };
        var host = new StackPanel();
        host.Children.Add(new TextBlock
        {
            Text = "Filter on any column. Conditions read top to bottom; \"and\" binds tighter than \"or\" (a and b or c = (a and b) or c). "
                 + "\"is one of\" ticks values from the column itself and matches any of them. \"matches\" takes a regular expression. "
                 + "Versions compare as versions (10.0 is greater than 9.9) and dates as dates. The search box then narrows what is left.",
            FontSize = 11.5,
            Margin = new Thickness(0, 0, 0, 10),
            TextWrapping = TextWrapping.Wrap,
        });
        host.Children.Add(rowsPanel);
        host.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { addButton, clearButton } });

        List<ColumnCondition> Read()
        {
            var filters = new List<ColumnCondition>();
            foreach (var c in conditions)
            {
                if (c.Prop.SelectedItem is not Column def) continue;
                var op = c.Op.SelectedValue as string ?? "contains";
                var join = filters.Count == 0 ? null : (c.Or.IsChecked == true ? "or" : "and");
                if (ColumnCondition.IsMultiValue(op))
                {
                    // Nothing ticked is not a condition: it would match every row or none.
                    if (c.Picked.Count == 0) continue;
                    filters.Add(new ColumnCondition(def.Key, op, null, join, c.Picked.ToList()));
                    continue;
                }
                var value = c.Value.Text is { Length: > 0 } v ? v : null;
                if (!ColumnCondition.IsUnary(op) && value is null) continue;
                filters.Add(new ColumnCondition(def.Key, op, ColumnCondition.IsUnary(op) ? null : value, join));
            }
            return filters;
        }

        return new Form(host, Read, conditions.Count);
    }

    private static void AutomationProperties_Set(DependencyObject element, string id) => System.Windows.Automation.AutomationProperties.SetAutomationId(element, id);

    /// <summary>One value in the picker. IsChecked notifies, so clearing the ticks in code shows on the boxes without rebuilding the list.</summary>
    public sealed class ValuePick : INotifyPropertyChanged
    {
        private bool _isChecked;

        public required string Value { get; init; }
        public required int Count { get; init; }
        public string Label => $"{Value}   ({Count})";

        public bool IsChecked
        {
            get => _isChecked;
            set
            {
                if (_isChecked == value) return;
                _isChecked = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    /// <summary>The picker's rows: every value the column holds, ticked when already picked.</summary>
    public static List<ValuePick> Picks(IReadOnlyList<ColumnValue> values, IReadOnlyCollection<string> picked)
        => values.Select(v => new ValuePick { Value = v.Value, Count = v.Count, IsChecked = picked.Contains(v.Value, StringComparer.OrdinalIgnoreCase) }).ToList();

    /// <summary>
    /// The value picker behind an "is one of" condition: the column's own values from every row the list holds,
    /// ticked from a searchable, virtualised list. A Popup holding a ListBox, not a ContextMenu: a menu neither scrolls
    /// with the wheel nor virtualises. Brushes are resolved here rather than left as DynamicResource, because a Popup's
    /// child sits outside the dialog's visual tree.
    /// </summary>
    private static void ShowValuePicker(Button anchor, Column def, IReadOnlyList<ColumnValue> values, List<string> picked, Action syncLabel)
    {
        var picker = BuildValuePicker(anchor, def, values, picked, syncLabel);
        var card = picker.Card;
        var search = picker.Search;
        var popup = new Popup
        {
            PlacementTarget = anchor,
            Placement = PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = true,
            Child = card,
        };
        // A Popup must join the tree, or its child never inherits the window's resources. It takes no layout space,
        // and it is removed again on close so reopening does not pile them up.
        var tree = anchor.Parent as Panel;
        tree?.Children.Add(popup);
        popup.Closed += (_, _) => tree?.Children.Remove(popup);
        popup.Opened += (_, _) => anchor.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input,
            new Action(() => { search.Focus(); Keyboard.Focus(search); search.SelectAll(); }));
        // Esc closes the picker without closing the dialog behind it.
        card.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            popup.IsOpen = false;
            e.Handled = true;
        };
        popup.IsOpen = true;
    }

    /// <summary>The picker's card, its list and its search box (the GUI tests render it without a popup).</summary>
    public sealed record Picker(Border Card, ListBox List, TextBox Search);

    /// <summary>The value text's size in the picker; the width is measured with it.</summary>
    public const double PickerFontSize = 13;

    /// <summary>Room around a value's text: the card's margin and border, the row's padding, the tick box, the scroll bar.</summary>
    public const double PickerChrome = 92;

    public const double PickerMinWidth = 260, PickerMaxWidth = 520;

    /// <summary>
    /// The picker's width, from the longest of ALL its values (not the rows on screen), so it never changes while
    /// scrolling or searching. Only the longest few by length are measured: thousands of IDs stay quick.
    /// </summary>
    public static double PickerWidth(IEnumerable<string> labels, Typeface typeface, double fontSize, double pixelsPerDip)
    {
        var widest = labels
            .OrderByDescending(l => l.Length)
            .Take(40)
            .Select(l => new FormattedText(l, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                typeface, fontSize, Brushes.Black, pixelsPerDip).WidthIncludingTrailingWhitespace)
            .DefaultIfEmpty(0)
            .Max();
        return Math.Clamp(Math.Ceiling(widest + PickerChrome), PickerMinWidth, PickerMaxWidth);
    }

    /// <summary>The picker without its popup: <paramref name="resources"/> lends the theme brushes and the font.</summary>
    public static Picker BuildValuePicker(FrameworkElement resources, Column def, IReadOnlyList<ColumnValue> values, List<string> picked, Action syncLabel)
    {
        var anchor = resources;
        var font = System.Windows.Documents.TextElement.GetFontFamily(resources);
        var all = Picks(values, picked);
        object Brush(string key, object fallback) => anchor.TryFindResource(key) ?? fallback;

        // A PLAIN TextBox, deliberately: the themed Wpf.Ui one renders as nothing in a popup (its template lives in a
        // dictionary the popup's child cannot reach).
        var search = new TextBox
        {
            FontSize = 13,
            Padding = new Thickness(6, 4, 6, 4),
            Background = (Brush)Brush("InputBgBrush", Brushes.White),
            Foreground = (Brush)Brush("TextPrimaryBrush", Brushes.Black),
            BorderBrush = (Brush)Brush("AppBorderBrush", Brushes.Gray),
            BorderThickness = new Thickness(1),
            CaretBrush = (Brush)Brush("TextPrimaryBrush", Brushes.Black),
            Margin = new Thickness(0, 0, 0, 6),
        };
        var searchLabel = new TextBlock
        {
            Text = $"Search {def.Header}",
            FontSize = 11,
            Margin = new Thickness(0, 0, 0, 3),
            Foreground = (Brush)Brush("TextMutedBrush", Brushes.Gray),
        };
        var list = new ListBox
        {
            MaxHeight = 320,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);

        // The value is a TextBlock with its own font, so the width measured below is the width drawn; one longer
        // than the widest card is cut with an ellipsis rather than widening it.
        var tick = new FrameworkElementFactory(typeof(CheckBox));
        tick.SetBinding(ToggleButton.IsCheckedProperty, new Binding(nameof(ValuePick.IsChecked)) { Mode = BindingMode.TwoWay });
        tick.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(nameof(ValuePick.Label)));
        text.SetValue(TextBlock.FontSizeProperty, PickerFontSize);
        text.SetValue(TextBlock.FontFamilyProperty, font);
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        tick.AppendChild(text);
        list.ItemTemplate = new DataTemplate(typeof(ValuePick)) { VisualTree = tick };

        var footer = new TextBlock { FontSize = 11, Margin = new Thickness(0, 6, 0, 0), Foreground = (Brush)Brush("TextMutedBrush", Brushes.Gray) };
        // The list is rebuilt ONLY when the search term changes: setting ItemsSource from inside a tick's event
        // handler regenerates the container whose CheckBox is still raising the event, and crashed the picker.
        var shown = all;

        void UpdateFooter()
        {
            var ticked = all.Count(v => v.IsChecked);
            footer.Text = shown.Count == all.Count ? $"{all.Count} values · {ticked} ticked" : $"{shown.Count} of {all.Count} values · {ticked} ticked";
        }

        void Rebuild(string? term)
        {
            shown = string.IsNullOrWhiteSpace(term) ? all : all.Where(v => v.Value.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
            list.ItemsSource = shown;
            UpdateFooter();
        }

        void Pick(ValuePick pick)
        {
            if (pick.IsChecked)
            {
                if (!picked.Contains(pick.Value, StringComparer.OrdinalIgnoreCase)) picked.Add(pick.Value);
            }
            else picked.RemoveAll(p => string.Equals(p, pick.Value, StringComparison.OrdinalIgnoreCase));
        }

        // One handler for the whole list: the tick event bubbles from the row. It never touches the list itself.
        void OnToggle(object _, RoutedEventArgs e)
        {
            if (e.OriginalSource is not CheckBox { DataContext: ValuePick pick }) return;
            Pick(pick);
            syncLabel();
            UpdateFooter();
        }
        list.AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler(OnToggle), true);
        list.AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler(OnToggle), true);

        search.TextChanged += (_, _) => Rebuild(search.Text);
        Rebuild(null);

        var selectShown = new Button { Content = "Select shown", Padding = new Thickness(8, 2, 8, 2), FontSize = 11, Margin = new Thickness(0, 6, 6, 0) };
        var clear = new Button { Content = "Clear ticks", Padding = new Thickness(8, 2, 8, 2), FontSize = 11, Margin = new Thickness(0, 6, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { selectShown, clear } };

        var body = new StackPanel { Margin = new Thickness(10) };
        if (all.Count == 0)
        {
            body.Children.Add(new TextBlock { Text = $"No values for {def.Header} in the list.", FontSize = 11.5, TextWrapping = TextWrapping.Wrap, MaxWidth = 260 });
        }
        else
        {
            body.Children.Add(searchLabel);
            body.Children.Add(search);
            body.Children.Add(list);
            body.Children.Add(footer);
            body.Children.Add(buttons);
        }

        var card = new Border
        {
            Background = (Brush)Brush("CardBgBrush", Brushes.White),
            BorderBrush = (Brush)Brush("AppBorderBrush", Brushes.Gray),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Width = PickerWidth(all.Select(v => v.Label),
                new Typeface(font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                PickerFontSize, VisualTreeHelper.GetDpi(anchor).PixelsPerDip),
            Margin = new Thickness(0, 2, 0, 0),
            Child = body,
        };

        selectShown.Click += (_, _) =>
        {
            foreach (var v in shown) { v.IsChecked = true; Pick(v); }
            syncLabel();
            UpdateFooter();
        };
        clear.Click += (_, _) =>
        {
            picked.Clear();
            foreach (var v in all) v.IsChecked = false;
            syncLabel();
            UpdateFooter();
        };
        return new Picker(card, list, search);
    }

    /// <summary>One condition row of the dialog and the and/or switch that precedes it.</summary>
    private sealed record ConditionRow(StackPanel RowPanel, StackPanel JoinPanel, ComboBox Prop, ComboBox Op, TextBox Value, RadioButton Or, List<string> Picked);
}
