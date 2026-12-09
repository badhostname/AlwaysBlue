using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AlwaysBlue.Catalog;
using AlwaysBlue.Models;
using AlwaysBlue.Services;
using AlwaysBlue.State;
using AlwaysBlue.ViewModels;
using AlwaysBlue.Views;
using Xunit;
using Xunit.Abstractions;

namespace AlwaysBlue.GUI.Tests;

/// <summary>Phase 5 in the GUI: Chocolatey and Microsoft Store as sources in the editor, the Apps filter and the notification switches.</summary>
public class SourceViewTests
{
    private readonly ITestOutputHelper _out;
    public SourceViewTests(ITestOutputHelper output) => _out = output;

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var d in Descendants<T>(child)) yield return d;
        }
    }

    private static T ById<T>(DependencyObject root, string id) where T : DependencyObject
        => Descendants<T>(root).Single(x => System.Windows.Automation.AutomationProperties.GetAutomationId(x) == id);

    [Fact]
    public void A_Store_policy_has_no_bundle_card_and_every_source_is_offered()
    {
        UiThread.Run(() =>
        {
            var g = Gui.Get();
            g.Apps.Load();
            UiThread.PumpUntil(() => !g.Apps.IsLoading && g.Apps.Rows.Cast<object>().Any(), TimeSpan.FromSeconds(20));
            var real = g.Apps.Rows.Cast<AppRow>().First(r => r.Entry is not null);
            // In memory only: no policy file is written.
            var entry = real.Entry!.Clone();
            entry.Source.Provider = ProviderKind.Store;
            entry.Source.App = "9WZDNCRFJ3PZ";
            entry.Packaging.Enabled = false;
            var row = new AppRow { Name = real.Name, Path = real.Path, Entry = entry, Issues = real.Issues, State = new AppState { Name = real.Name } };
            var editor = new PolicyEditorViewModel(row, g.Core, g.Apps);
            Assert.False(editor.IsPackagedSource);
            Assert.Equal("Product ID", editor.AppIdLabel);
            Assert.Contains(PolicyEditorViewModel.ProviderChoices, c => Equals(c.Value, ProviderKind.Store) && c.Label == "Microsoft Store");
            Assert.Contains(PolicyEditorViewModel.ProviderChoices, c => Equals(c.Value, ProviderKind.Chocolatey) && c.Label == "Chocolatey");
            g.Apps.SelectedRow = real;
            g.Apps.Editor = editor;
            var errors = UiThread.Render(new AppsView { DataContext = g.Apps }, "apps-store", height: 1400,
                whileShown: v =>
                {
                    Assert.Equal(Visibility.Visible, ById<Border>(v, "PolicyStoreNote").Visibility);
                    Assert.Equal(Visibility.Collapsed, ById<Expander>(v, "PolicyBundleCard").Visibility);
                    var cards = ById<ScrollViewer>(v, "PolicyCards");
                    var note = ById<Border>(v, "PolicyStoreNote");
                    var y = note.TransformToAncestor(cards).Transform(new Point(0, 0)).Y + cards.VerticalOffset;
                    cards.ScrollToVerticalOffset(Math.Max(0, y - 200));
                });
            foreach (var e in errors) _out.WriteLine(e);
            Assert.Empty(UiThread.PathErrors(errors));

            // Back to a source that downloads: the card returns.
            editor.Provider = ProviderKind.Chocolatey;
            Assert.True(editor.IsPackagedSource);
            Assert.Equal("Package ID", editor.AppIdLabel);
            editor.IsDirty = false;
            g.Apps.SelectedRow = null;

            // The Source column names every kind, so a condition (or the search) can pick Store apps out.
            Assert.Equal("Microsoft Store", AppsFilter.AppsColumns.Single(c => c.Key == "source").Cell(row));

            var settings = new SettingsViewModel(new AppSettings(), g.Core.Config);
            settings.Toasts.Store = false;
            Assert.True(ToastPrefs.IsMuted(ProviderKind.Store));
            settings.Toasts.Store = true;
            settings.Toasts.Chocolatey = false;
            Assert.True(ToastPrefs.IsMuted(ProviderKind.Chocolatey));
            settings.Toasts.Chocolatey = true;
        });
    }
}
