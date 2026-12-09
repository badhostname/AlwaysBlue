// Ported from Wrapp: src/Wrapp.GUI/Views/MainWindow.xaml.cs (the account popup alignment) - keep near-verbatim; port fixes by diff.
// AlwaysBlue: the account button and its flyout are their own control (see AccountPanel.xaml).
using System.Windows;
using System.Windows.Controls;

namespace AlwaysBlue.Views;

public partial class AccountPanel : UserControl
{
    public AccountPanel()
    {
        InitializeComponent();

        // Right-align the account popup with the sign-in button
        AccountPopup.Opened += (_, _) =>
        {
            if (AccountPopup.Child is FrameworkElement child)
            {
                child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                AccountPopup.HorizontalOffset = AccountButton.ActualWidth - child.DesiredSize.Width;
            }
        };
    }
}
