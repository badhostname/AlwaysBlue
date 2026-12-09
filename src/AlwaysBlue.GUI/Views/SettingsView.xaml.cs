// Ported from Unwrapped: src/Unwrapped.GUI/Views/SettingsView.xaml.cs - keep near-verbatim; port fixes by diff.
// AlwaysBlue: a second constructor takes the view model, so the GUI tests can render the page without the app's service graph;
// the Updates card checks the release feed once, the first time it shows.
using System.Windows;
using System.Windows.Controls;

namespace AlwaysBlue.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
        // Resolved lazily so view construction stays decoupled from startup order.
        : this(App.GetService<ViewModels.SettingsViewModel>())
    {
    }

    public SettingsView(ViewModels.SettingsViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    private void Updates_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && DataContext is ViewModels.SettingsViewModel vm) vm.Updates.CheckOnce();
    }
}
