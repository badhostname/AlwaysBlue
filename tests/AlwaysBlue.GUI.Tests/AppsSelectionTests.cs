// The Apps table's multi-selection: the bar above the table with Run selected, shown for two rows or more.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AlwaysBlue.ViewModels;
using AlwaysBlue.Views;
using Xunit;

namespace AlwaysBlue.GUI.Tests;

public class AppsSelectionTests
{
    private static T ById<T>(DependencyObject root, string id) where T : DependencyObject
        => Descendants<T>(root).Single(x => System.Windows.Automation.AutomationProperties.GetAutomationId(x) == id);

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var d in Descendants<T>(child)) yield return d;
        }
    }

    [Fact]
    public void Selecting_several_rows_shows_the_bar_with_Run_selected_and_the_table_keeps_the_view_model_in_step()
    {
        UiThread.Run(() =>
        {
            var g = Gui.Get();
            g.Apps.Load();
            UiThread.PumpUntil(() => !g.Apps.IsLoading && g.Apps.Rows.Cast<object>().Count() >= 2, TimeSpan.FromSeconds(20));
            var rows = g.Apps.Rows.Cast<AppRow>().Where(r => r.Entry is not null).Take(2).ToList();
            Assert.Equal(2, rows.Count);
            g.Apps.SelectedRow = rows[0];
            DataGrid? grid = null;
            Border? bar = null;
            try
            {
                // The picture shows the bar: the second row joins inside, the selection is cleared after.
                var errors = UiThread.Render(new AppsView { DataContext = g.Apps }, "apps-run-selected", width: 1440,
                    whileShown: v =>
                    {
                        grid = ById<DataGrid>(v, "AppsGrid");
                        Assert.Equal(DataGridSelectionMode.Extended, grid.SelectionMode);
                        bar = ById<Border>(v, "AppsSelectionBar");
                        Assert.Equal(Visibility.Collapsed, bar.Visibility);

                        // A second row joins the selection (as Ctrl+click does): the table tells the view model, the bar shows.
                        grid.SelectedItems.Add(rows[1]);
                        v.UpdateLayout();
                        Assert.Equal(2, g.Apps.SelectedRows.Count);
                        Assert.True(g.Apps.HasMultiSelection);
                        Assert.Equal("2 apps selected", g.Apps.SelectionText);
                        Assert.Equal(Visibility.Visible, bar.Visibility);
                        Assert.True(ById<Button>(v, "AppsRunSelected").IsEnabled);
                        // The editor stays on the first row.
                        Assert.Equal(rows[0].Name, g.Apps.Editor?.Name);
                    });
                Assert.Empty(UiThread.PathErrors(errors));

                g.Apps.ClearSelectionCommand.Execute(null);
                Assert.Empty(grid!.SelectedItems);
                Assert.Empty(g.Apps.SelectedRows);
                Assert.Equal(Visibility.Collapsed, bar!.Visibility);
            }
            finally { g.Apps.SelectedRow = null; }
        });
    }
}
