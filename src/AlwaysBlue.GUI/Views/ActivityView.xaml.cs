using System.Windows;
using System.Windows.Controls;
using AlwaysBlue.ViewModels;

namespace AlwaysBlue.Views;

public partial class ActivityView : UserControl
{
    public ActivityView()
    {
        InitializeComponent();
        // Shown again after a while away: read the state again (another host or the service may have run meanwhile).
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true && DataContext is ActivityViewModel vm) vm.Refresh();
        };
    }
}
