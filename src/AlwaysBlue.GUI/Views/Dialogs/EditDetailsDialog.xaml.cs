using System.Windows;
using System.Windows.Controls;
using AlwaysBlue.ViewModels;

namespace AlwaysBlue.Views.Dialogs;

public partial class EditDetailsDialog : UserControl
{
    public EditDetailsDialog() => InitializeComponent();

    private EditDetailsViewModel? Vm => DataContext as EditDetailsViewModel;

    // A click on an icon list hit takes it (the list is a picker, not a selection to keep).
    private void Hits_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox list && list.SelectedItem is IconListHit hit)
        {
            Vm?.UseListHitCommand.Execute(hit);
            list.SelectedItem = null;
        }
    }

    private void Dialog_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Dialog_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files) Vm?.UseFile(files[0]);
        e.Handled = true;
    }
}
