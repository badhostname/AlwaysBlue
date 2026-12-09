// Ported from Unwrapped: src/Unwrapped.GUI/Views/ExplorerView.xaml (the filter strip) - keep near-verbatim; port fixes by diff.
// AlwaysBlue: the strip as a UserControl; Edit and Clear come in as commands.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AlwaysBlue.Views;

public partial class ColumnFilterStrip : UserControl
{
    public static readonly DependencyProperty EditCommandProperty =
        DependencyProperty.Register(nameof(EditCommand), typeof(ICommand), typeof(ColumnFilterStrip));

    public static readonly DependencyProperty ClearCommandProperty =
        DependencyProperty.Register(nameof(ClearCommand), typeof(ICommand), typeof(ColumnFilterStrip));

    public ICommand? EditCommand
    {
        get => (ICommand?)GetValue(EditCommandProperty);
        set => SetValue(EditCommandProperty, value);
    }

    public ICommand? ClearCommand
    {
        get => (ICommand?)GetValue(ClearCommandProperty);
        set => SetValue(ClearCommandProperty, value);
    }

    public ColumnFilterStrip() => InitializeComponent();
}
