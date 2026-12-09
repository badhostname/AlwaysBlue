// AlwaysBlue: the Catalog section's code-behind - the open-in-browser of the Link column and the details' links.
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using AlwaysBlue.Services;
using AlwaysBlue.ViewModels;

namespace AlwaysBlue.Views;

public partial class CatalogView : UserControl
{
    public CatalogView()
    {
        InitializeComponent();
    }

    /// <summary>Enter on a row: the main action (Add to Apps…, or Open in Apps when a policy already uses it).</summary>
    private void List_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter || DataContext is not CatalogViewModel vm || vm.SelectedEntry is null) return;
        if (vm.EnableSelectedCommand.CanExecute(null)) vm.EnableSelectedCommand.Execute(null);
        e.Handled = true;
    }

    /// <summary>The footer's segmented selector: list, cards or tiles.</summary>
    private void ViewMode_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is CatalogViewModel vm && sender is FrameworkElement { Tag: string tag }
            && Enum.TryParse<CatalogViewMode>(tag, out var mode))
            vm.ViewMode = mode;
    }

    /// <summary>The Link column and the details' links (the URL in Tag, else the text): http(s) only, in the default browser.</summary>
    private void Link_Click(object sender, RoutedEventArgs e)
    {
        var url = sender is Button b ? b.Tag as string ?? b.Content as string : null;
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            AppLogger.Warn($"Catalog: not opening a non-web link: {url}");
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Catalog: could not open {uri.AbsoluteUri} - {ex.Message}");
        }
    }
}
