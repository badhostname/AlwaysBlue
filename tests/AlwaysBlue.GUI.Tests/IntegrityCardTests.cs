// The Version and integrity card: the installer version switch and the policy's own checks, one row each.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AlwaysBlue.Catalog;
using AlwaysBlue.State;
using AlwaysBlue.ViewModels;
using AlwaysBlue.Views;
using Xunit;

namespace AlwaysBlue.GUI.Tests;

public class IntegrityCardTests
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
    public void The_checks_list_and_its_fields_render_and_round_trip()
    {
        UiThread.Run(() =>
        {
            var g = Gui.Get();
            // Its own rows, so the test does not depend on another having loaded them.
            if (!g.Apps.Rows.Cast<AppRow>().Any(r => r.Entry is not null)) g.Apps.Load();
            UiThread.PumpUntil(() => !g.Apps.IsLoading && g.Apps.Rows.Cast<AppRow>().Any(r => r.Entry is not null), TimeSpan.FromSeconds(20));
            var real = g.Apps.Rows.Cast<AppRow>().First(r => r.Entry is not null);
            var entry = real.Entry!.Clone();
            entry.Integrity.InstallerVersion = InstallerVersionPolicy.Ignore;
            entry.Integrity.Checks.Add(new IntegrityCheck { Do = IntegrityCheckAction.TextVersion, Archive = "*.zip", In = "VERSION.file", Pattern = @"(\d+(\.\d+){3})", OnMismatch = MismatchAction.Adopt, Comment = "the real version" });
            var row = new AppRow { Name = real.Name, Path = real.Path, Entry = entry, Issues = real.Issues, State = new AppState { Name = real.Name } };
            var editor = new PolicyEditorViewModel(row, g.Core, g.Apps);
            Assert.False(editor.IsDirty);
            Assert.Equal(InstallerVersionPolicy.Ignore, editor.InstallerVersion);
            var check = Assert.Single(editor.Checks);
            Assert.Contains("VERSION.file in *.zip", check.Summary);
            Assert.Contains("version of record", check.Summary);
            editor.SelectedCheck = check;

            // Adding and editing a check marks the policy dirty, and the file gets what the rows say.
            editor.AddCheckCommand.Execute(null);
            Assert.True(editor.IsDirty);
            editor.SelectedCheck!.Do = IntegrityCheckAction.Script;
            editor.SelectedCheck.Inline = "@{ Version = '1.0' }";
            var built = editor.BuildEntry(new List<string>());
            Assert.Equal(2, built.Integrity.Checks.Count);
            Assert.Equal(IntegrityCheckAction.Script, built.Integrity.Checks[1].Do);
            Assert.Null(built.Integrity.Checks[1].In);
            Assert.Equal(InstallerVersionPolicy.Ignore, built.Integrity.InstallerVersion);
            // The row's X removes that row; the first check stays.
            editor.RemoveCheckCommand.Execute(editor.Checks[1]);
            Assert.Single(editor.Checks);
            Assert.Same(editor.Checks[0], editor.SelectedCheck);

            g.Apps.SelectedRow = real;
            g.Apps.Editor = editor;
            try
            {
                var errors = UiThread.Render(new AppsView { DataContext = g.Apps }, "apps-integrity-checks", height: 1500,
                    whileShown: v =>
                    {
                        var card = ById<Expander>(v, "PolicyIntegrityCard");
                        card.IsExpanded = true;
                        UiThread.Pump(TimeSpan.FromMilliseconds(200));
                        v.UpdateLayout();
                        Assert.Equal("Ignore the installer's version", ById<ComboBox>(v, "PolicyInstallerVersion").Text);
                        // One row per check, the filter rows' shape: the verb, what a mismatch means, the fields, and an X.
                        var list = ById<ItemsControl>(v, "PolicyChecks");
                        Assert.Single(list.Items);
                        Assert.Equal("Version in a text file", ById<ComboBox>(v, "PolicyCheckVerb").Text);
                        Assert.True(ById<Button>(v, "PolicyCheckRemove").IsVisible);
                        Assert.True(ById<Button>(v, "PolicyCheckAdd").IsVisible);
                        var cards = ById<ScrollViewer>(v, "PolicyCards");
                        var y = list.TransformToAncestor(cards).Transform(new Point(0, 0)).Y + cards.VerticalOffset;
                        cards.ScrollToVerticalOffset(Math.Max(0, y - 260));
                    });
                Assert.Empty(UiThread.PathErrors(errors));
            }
            finally
            {
                editor.IsDirty = false;
                g.Apps.SelectedRow = null;
            }
        });
    }
}
