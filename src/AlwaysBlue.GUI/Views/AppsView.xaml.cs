using System.Windows;
using System.Windows.Controls;

namespace AlwaysBlue.Views;

public partial class AppsView : UserControl
{
    public AppsView()
    {
        InitializeComponent();
    }

    /// <summary>The table's whole selection (one row or many) goes to the view model: SelectedItems has no binding.</summary>
    private void AppsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is DataGrid grid && DataContext is ViewModels.AppsViewModel vm)
            vm.SetSelectedRows(grid.SelectedItems.OfType<ViewModels.AppRow>());
    }
}
