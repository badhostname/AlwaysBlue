// Every section view and dialog, built with its real view model over the
// repository's catalog and the user's (read-only) state store, rendered
// off-screen to bin\...\renders\<name>.png. A test fails when the view
// throws while loading (a missing resource, a bad template) or raises a
// binding path error (a property the view model does not have).
using System.IO;
using System.Windows;
using AlwaysBlue.Catalog;
using AlwaysBlue.Models;
using AlwaysBlue.Services;
using AlwaysBlue.ViewModels;
using AlwaysBlue.Views;
using AlwaysBlue.Views.Dialogs;
using Xunit;
using Xunit.Abstractions;

namespace AlwaysBlue.GUI.Tests;

/// <summary>The app's service graph for the tests, built once on the UI thread.</summary>
internal static class Gui
{
    private static Services? _services;

    public sealed record Services(BackgroundJobTracker Jobs, CorePipelineService Core, CatalogSource Source,
        AppsViewModel Apps, BundlesViewModel Bundles, CatalogViewModel Catalog);

    /// <summary>Call on the UI thread.</summary>
    public static Services Get()
    {
        if (_services is not null) return _services;
        // The views' dividers read and write a layout file of their own, never the user's.
        AlwaysBlue.Helpers.PaneSplit.StorePath = Path.Combine(AppContext.BaseDirectory, "layout.test.json");
        if (File.Exists(AlwaysBlue.Helpers.PaneSplit.StorePath)) File.Delete(AlwaysBlue.Helpers.PaneSplit.StorePath);
        AlwaysBlue.Helpers.PaneSplit.Reset();
        // The same for the view preferences (view mode, order, filter conditions).
        ViewPrefs.StorePath = Path.Combine(AppContext.BaseDirectory, "viewprefs.test.json");
        if (File.Exists(ViewPrefs.StorePath)) File.Delete(ViewPrefs.StorePath);
        ViewPrefs.Reset();
        var jobs = new BackgroundJobTracker();
        var core = new CorePipelineService(jobs);
        var source = new CatalogSource();
        var apps = new AppsViewModel(core);
        var bundles = new BundlesViewModel(core);
        var catalog = new CatalogViewModel(source, jobs, core, apps);
        return _services = new Services(jobs, core, source, apps, bundles, catalog);
    }

    public static CandidateView Candidate(string version, string arch, string type, string channel, bool chosen = false) =>
        new(version, $"https://dl.example.com/app/{version}/app-{arch}.{type}", arch, type, channel, "en", "Windows", null,
            $"app-{arch}.{type}", null, DateTimeOffset.Parse("2026-10-14"),
            new Dictionary<string, string?> { ["Architecture"] = arch, ["Type"] = type, ["Channel"] = channel }, chosen);
}

public class ViewRenderTests
{
    private readonly ITestOutputHelper _out;
    public ViewRenderTests(ITestOutputHelper output) => _out = output;

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var d in Descendants<T>(child)) yield return d;
        }
    }

    private void AssertClean(string name, IReadOnlyList<string> errors)
    {
        foreach (var e in errors) _out.WriteLine(e);
        _out.WriteLine($"rendered {Path.Combine(UiThread.RenderDir, name + ".png")}");
        var paths = UiThread.PathErrors(errors);
        Assert.True(paths.Count == 0, $"{name}: binding path errors:\n" + string.Join("\n", paths));
    }

    [Fact]
    public void Catalog_renders_with_a_selected_manifest_and_policy_marks()
    {
        UiThread.Run(() =>
        {
            var g = Gui.Get();
            g.Catalog.Load();
            var view = new CatalogView { DataContext = g.Catalog };
            var errors = UiThread.Render(view, "catalog",
                until: () => !g.Catalog.IsLoading && g.Catalog.Snapshot.Count > 0 && g.Catalog.Snapshot.Any(e => e.InCatalog),
                timeout: TimeSpan.FromSeconds(30),
                whileShown: _ =>
                {
                    g.Catalog.SelectedEntry = g.Catalog.Snapshot.First(e => e.InCatalog);
                    Assert.Equal("Open in Apps", g.Catalog.EnableButtonText);
                });
            AssertClean("catalog", errors);
        });
    }

    [Fact]
    public void Catalog_divider_restores_its_share_and_both_panes_keep_their_minimums()
    {
        UiThread.Run(() =>
        {
            var g = Gui.Get();
            g.Catalog.Load();
            var store = AlwaysBlue.Helpers.PaneSplit.StorePath;
            try
            {
                // No share saved: half and half, and at 1440px the list's columns fit without a sideways scrollbar.
                if (File.Exists(store)) File.Delete(store);
                AlwaysBlue.Helpers.PaneSplit.Reset();
                AssertClean("catalog-default-split", UiThread.Render(new CatalogView { DataContext = g.Catalog }, "catalog-default-split",
                    until: () => !g.Catalog.IsLoading && g.Catalog.Snapshot.Count > 0, timeout: TimeSpan.FromSeconds(30),
                    whileShown: v =>
                    {
                        var split = SplitGrid(v);
                        Assert.InRange(split.ColumnDefinitions[0].ActualWidth - split.ColumnDefinitions[2].ActualWidth, -1, 1);
                        var bar = Descendants<System.Windows.Controls.Primitives.ScrollBar>(Descendants<System.Windows.Controls.DataGrid>(v).Single())
                            .Single(b => b.Name == "PART_HorizontalScrollBar");
                        Assert.Equal(Visibility.Collapsed, bar.Visibility);
                    }));

                // A share left by an earlier session: the preview takes 60% of the room.
                File.WriteAllText(store, "{ \"Catalog\": 0.6 }");
                AlwaysBlue.Helpers.PaneSplit.Reset();
                AssertClean("catalog-wide-preview", UiThread.Render(new CatalogView { DataContext = g.Catalog }, "catalog-wide-preview",
                    until: () => !g.Catalog.IsLoading && g.Catalog.Snapshot.Count > 0, timeout: TimeSpan.FromSeconds(30),
                    whileShown: v =>
                    {
                        g.Catalog.SelectedEntry = g.Catalog.Snapshot.First();
                        UiThread.Pump(TimeSpan.FromMilliseconds(100));
                        v.UpdateLayout();
                        var split = SplitGrid(v);
                        var share = split.ColumnDefinitions[2].ActualWidth / (split.ColumnDefinitions[0].ActualWidth + split.ColumnDefinitions[2].ActualWidth);
                        Assert.InRange(share, 0.58, 0.62);
                        // The list is narrower than its columns' minimums, so it scrolls sideways.
                        var listScroll = Descendants<System.Windows.Controls.ScrollViewer>(Descendants<System.Windows.Controls.DataGrid>(v).Single()).First();
                        var grid = Descendants<System.Windows.Controls.DataGrid>(v).Single();
                        _out.WriteLine($"list scroll: extent {listScroll.ExtentWidth:0} viewport {listScroll.ViewportWidth:0}; columns "
                            + string.Join(", ", grid.Columns.Select(c => $"{c.Header}={c.ActualWidth:0}")));
                        Assert.True(listScroll.ScrollableWidth > 0, "the catalog's columns should scroll sideways when the list is narrow");
                    }));

                // The narrowest content area: neither pane goes under its minimum and nothing is cut off.
                File.WriteAllText(store, "{ \"Catalog\": 0.9 }");
                AlwaysBlue.Helpers.PaneSplit.Reset();
                AssertClean("catalog-min-width", UiThread.Render(new CatalogView { DataContext = g.Catalog }, "catalog-min-width", width: 1012,
                    whileShown: v =>
                    {
                        var split = SplitGrid(v);
                        Assert.True(split.ColumnDefinitions[0].ActualWidth >= 359.5, $"the list is {split.ColumnDefinitions[0].ActualWidth:0}px");
                        Assert.True(split.ColumnDefinitions[2].ActualWidth >= 359.5, $"the preview is {split.ColumnDefinitions[2].ActualWidth:0}px");
                        var right = split.TransformToAncestor(v).Transform(new Point(split.ColumnDefinitions.Sum(c => c.ActualWidth), 0)).X;
                        Assert.True(right <= v.ActualWidth + 0.5, $"the preview ends at {right:0} of {v.ActualWidth:0}");
                        // Long JSON lines scroll sideways inside the preview rather than wrapping or being cut.
                        var json = Descendants<System.Windows.Controls.TextBox>(v).Single(t => System.Windows.Automation.AutomationProperties.GetAutomationId(t) == "CatalogJson");
                        var jsonScroll = Descendants<System.Windows.Controls.ScrollViewer>(json).First();
                        _out.WriteLine($"json scroll: extent {jsonScroll.ExtentWidth:0} viewport {jsonScroll.ViewportWidth:0} bar {jsonScroll.ComputedHorizontalScrollBarVisibility}");
                        Assert.True(jsonScroll.ScrollableWidth > 0 && jsonScroll.ComputedHorizontalScrollBarVisibility == Visibility.Visible,
                            "the manifest's long lines should scroll sideways");
                    }));
            }
            finally
            {
                File.Delete(store);
                AlwaysBlue.Helpers.PaneSplit.Reset();
            }
        });
    }

    private static System.Windows.Controls.Grid SplitGrid(DependencyObject view) =>
        Descendants<System.Windows.Controls.GridSplitter>(view).Single().Parent as System.Windows.Controls.Grid
        ?? throw new InvalidOperationException("the divider is not in a Grid");

    [Fact]
    public void Apps_renders_the_list_and_the_policy_editor()
    {
        UiThread.Run(() =>
        {
            var g = Gui.Get();
            g.Apps.Load();
            UiThread.PumpUntil(() => !g.Apps.IsLoading && g.Apps.Rows.Cast<object>().Any(), TimeSpan.FromSeconds(20));
            var rows = g.Apps.Rows.Cast<AppRow>().ToList();
            Assert.NotEmpty(rows);

            // The richest policy on disk: one with Prepare steps when there is one.
            var row = rows.FirstOrDefault(r => r.Entry?.Packaging.Prepare.Steps.Count > 0) ?? rows.First(r => r.Entry is not null);
            g.Apps.SelectedRow = row;
            Assert.NotNull(g.Apps.Editor);
            var editor = g.Apps.Editor!;
            if (editor.Steps.Count > 0) editor.SelectedStep = editor.Steps[0];

            // Notify on is one checkbox per app event, in the pipeline's order; RunSummary is global and not offered.
            Assert.Equal(AlwaysBlue.Pipeline.NotifyEvents.AppEvents, editor.NotifyEvents.Select(n => n.Name).ToArray());
            Assert.All(editor.NotifyEvents, n => Assert.False(string.IsNullOrWhiteSpace(n.Help), $"{n.Name} has no help"));

            var view = new AppsView { DataContext = g.Apps };
            var errors = UiThread.Render(view, "apps", height: 1100);
            AssertClean("apps", errors);
            Assert.False(editor.IsDirty, "Opening a policy must not mark it dirty.");

            // The narrowest the content area gets (window minimum 1180 less the 168px rail), every card open:
            // the list and the editor share the width, and the editor is not cut off at the right edge.
            AssertClean("apps-min-width", UiThread.Render(new AppsView { DataContext = g.Apps }, "apps-min-width", width: 1012, height: 2600,
                whileShown: v =>
                {
                    foreach (var e in Descendants<System.Windows.Controls.Expander>(v)) e.IsExpanded = true;
                    UiThread.Pump(TimeSpan.FromMilliseconds(200));
                    v.UpdateLayout();
                    var split = Descendants<System.Windows.Controls.Grid>(v).First(x => x.ColumnDefinitions.Count == 3 && x.ColumnDefinitions[2].MinWidth >= 500);
                    var editorWidth = split.ColumnDefinitions[2].ActualWidth;
                    var right = split.TransformToAncestor(v).Transform(new Point(split.ColumnDefinitions.Sum(c => c.ActualWidth), 0)).X;
                    Assert.True(editorWidth >= 500 && right <= v.ActualWidth + 0.5, $"the editor is {editorWidth:0}px wide and ends at {right:0} of {v.ActualWidth:0}");
                    // The list is narrower than its columns' minimums here, so it scrolls sideways.
                    var list = Descendants<System.Windows.Controls.DataGrid>(v).Single();
                    var listScroll = Descendants<System.Windows.Controls.ScrollViewer>(list).First();
                    Assert.True(listScroll.ScrollableWidth > 0, $"the list's columns should scroll sideways at {list.ActualWidth:0}px");
                    // The cards fill the editor and do not need sideways scrolling at its minimum.
                    var cards = Descendants<System.Windows.Controls.ScrollViewer>(v).Single(s => System.Windows.Automation.AutomationProperties.GetAutomationId(s) == "PolicyCards");
                    Assert.True(cards.ScrollableWidth < 1, $"the editor's cards are wider than the editor ({cards.ExtentWidth:0} > {cards.ViewportWidth:0})");
                    // The render shows the last cards (publishing, and the "not available yet" ones).
                    foreach (var sv in Descendants<System.Windows.Controls.ScrollViewer>(v).Where(s => s.ScrollableHeight > 0 && s.Content is System.Windows.Controls.StackPanel))
                        sv.ScrollToEnd();
                }));
            Assert.False(editor.IsDirty, "Showing every card must not mark the policy dirty.");
        });
    }

    [Fact]
    public void Apps_editor_shows_a_published_version_and_its_evaluation()
    {
        UiThread.Run(() =>
        {
            var g = Gui.Get();
            g.Apps.Load();
            UiThread.PumpUntil(() => !g.Apps.IsLoading && g.Apps.Rows.Cast<object>().Any(), TimeSpan.FromSeconds(20));
            var real = g.Apps.Rows.Cast<AppRow>().First(r => r.Entry is not null);

            // A version as a run leaves it after Publish and a technician's evaluate: in memory only, the user's state store is never written.
            var state = new AlwaysBlue.State.AppState { Name = real.Name, AlwaysBlueId = real.Entry!.AlwaysBlueId, CurrentVersion = "141.0.7390.66", LastCheckUtc = DateTimeOffset.UtcNow };
            var vs = state.GetOrAddVersion("141.0.7390.66");
            vs.DownloadPath = @"C:\data\Work\Downloads\x\141.0.7390.66\setup.msi"; vs.IntunewinPath = @"C:\data\Work\Packages\x\setup.intunewin";
            vs.PublishIds["Intune:11111111-2222-3333-4444-555555555555:Google Chrome (x64)"] = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
            vs.Published["Intune:11111111-2222-3333-4444-555555555555:Google Chrome (x64)"] = new AlwaysBlue.State.PublishedAppRecord
            {
                TenantId = "11111111-2222-3333-4444-555555555555", AppId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", AppName = "Google Chrome (x64)",
                DisplayName = "Google Chrome Enterprise (x64)", Version = "141.0.7390.66", ContentVersion = "1", AssignmentIds = { "a1" }, ReadBackUtc = DateTimeOffset.UtcNow,
            };
            vs.PublishIds["Intune:99999999-2222-3333-4444-555555555555:Google Chrome (x64)"] = "ffffffff-bbbb-cccc-dddd-eeeeeeeeeeee";
            vs.EvaluationStatus = AlwaysBlue.State.EvaluationStatus.InProgress;
            vs.AssignedTo.Add("tech@contoso.com"); vs.AssignedAt = DateTimeOffset.UtcNow.AddDays(-2);
            vs.EvaluationNotes = "2026-10-24 09:12 tech@contoso.com: installed on the pilot ring";
            var row = new AppRow { Name = real.Name, Path = real.Path, Entry = real.Entry, Issues = real.Issues, State = state };

            g.Apps.SelectedRow = real;
            var editor = new PolicyEditorViewModel(row, g.Core, g.Apps);
            g.Apps.Editor = editor;
            Assert.True(editor.CanEvaluate);
            Assert.StartsWith("In progress since", editor.EvaluationStatusText);
            Assert.Equal("tech@contoso.com", editor.AssigneesText);
            Assert.Equal(2, editor.PublishedApps.Count);
            Assert.Equal("Google Chrome Enterprise (x64)", editor.PublishedApps[0].Name);
            Assert.Equal(AlwaysBlue.Pipeline.NotifyModel.AdminCenterAppUrl + "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", editor.PublishedApps[0].Url);
            Assert.Equal("not read back yet", editor.PublishedApps[1].Detail);

            AssertClean("apps-published", UiThread.Render(new AppsView { DataContext = g.Apps }, "apps-published", height: 1100));
            Assert.False(editor.IsDirty, "The Published card is read-only and must not mark the policy dirty.");

            // The checkboxes write Notify.On back in the file's own order; a new event goes at the end, an unticked one drops out.
            var before = row.Entry!.Notify.On.ToList();
            var reminder = editor.NotifyEvents.First(n => n.Name == AlwaysBlue.Pipeline.NotifyEvents.EvaluationReminder);
            reminder.IsOn = true;
            Assert.True(editor.IsDirty, "Ticking an event is an edit.");
            var built = editor.BuildEntry(new List<string>());
            Assert.Equal(before.Where(e => !e.Equals(reminder.Name, StringComparison.OrdinalIgnoreCase)).Append(reminder.Name), built.Notify.On);
            reminder.IsOn = false;
            Assert.DoesNotContain(reminder.Name, editor.BuildEntry(new List<string>()).Notify.On, StringComparer.OrdinalIgnoreCase);

            // Leave the shared Apps view model clean for the next test (a dirty editor would ask before the selection changes).
            editor.IsDirty = false;
            g.Apps.SelectedRow = null;
        });
    }

    [Fact]
    public void Evaluation_dialog_renders_and_resolves_me()
    {
        UiThread.Run(() =>
        {
            var vm = new EvaluationViewModel("GoogleChrome", "141.0.7390.66", null, Array.Empty<string>(), null);
            Assert.Equal(AlwaysBlue.State.EvaluationStatus.Pending, vm.Status);
            Assert.False(vm.HasNotesSoFar);
            vm.AssignToMeCommand.Execute(null);
            vm.AssignToText += Environment.NewLine + "Tech@Contoso.com";
            Assert.Null(vm.Validate());
            Assert.Equal(new[] { "me@contoso.com", "Tech@Contoso.com" }, vm.Assignees("me@contoso.com"));
            vm.AssignToText += Environment.NewLine + "bob";
            Assert.NotNull(vm.Validate());
            Assert.Null(vm.Notes);
            vm.NotesText = "  looks fine  ";
            Assert.Equal("looks fine", vm.Notes);
            var errors = UiThread.Render(new EvaluationDialog { DataContext = vm }, "dialog-evaluation", width: 640, height: 600);
            AssertClean("dialog-evaluation", errors);
        });
    }

    [Fact]
    public void Apps_editor_round_trips_a_policy_unchanged()
    {
        UiThread.Run(() =>
        {
            var g = Gui.Get();
            g.Apps.Load();
            UiThread.PumpUntil(() => !g.Apps.IsLoading && g.Apps.Rows.Cast<object>().Any(), TimeSpan.FromSeconds(20));
            foreach (var row in g.Apps.Rows.Cast<AppRow>().Where(r => r.Entry is not null))
            {
                var editor = new PolicyEditorViewModel(row, g.Core, g.Apps);
                var problems = new List<string>();
                var built = editor.BuildEntry(problems);
                Assert.True(problems.Count == 0, $"{row.Name}: " + string.Join("; ", problems));
                var before = System.Text.Json.JsonSerializer.Serialize(row.Entry, CatalogStore.JsonOptions);
                var after = System.Text.Json.JsonSerializer.Serialize(built, CatalogStore.JsonOptions);
                Assert.True(before == after, $"{row.Name}: the editor changed the policy without an edit.\nbefore: {before}\nafter:  {after}");
            }
        });
    }

    [Fact]
    public void Apps_editor_names_the_field_for_a_winget_policy_and_keeps_its_source()
    {
        UiThread.Run(() =>
        {
            var g = Gui.Get();
            g.Apps.Load();
            UiThread.PumpUntil(() => !g.Apps.IsLoading && g.Apps.Rows.Cast<object>().Any(), TimeSpan.FromSeconds(20));
            var real = g.Apps.Rows.Cast<AppRow>().First(r => r.Entry is not null);
            // In memory only: the policy file is never written.
            var entry = real.Entry!.Clone();
            entry.Source.Provider = ProviderKind.WinGet;
            entry.Source.App = "7zip.7zip";
            var row = new AppRow { Name = real.Name, Path = real.Path, Entry = entry, Issues = real.Issues, State = real.State };

            var editor = new PolicyEditorViewModel(row, g.Core, g.Apps);
            Assert.Equal("Package ID", editor.AppIdLabel);
            Assert.False(editor.ShowAllowFragile, "winget packages are never fragile");
            Assert.Contains(PolicyEditorViewModel.ProviderChoices, c => Equals(c.Value, ProviderKind.WinGet) && c.Label == "winget");
            g.Apps.SelectedRow = real;
            g.Apps.Editor = editor;
            AssertClean("apps-winget", UiThread.Render(new AppsView { DataContext = g.Apps }, "apps-winget", height: 1100));

            var built = editor.BuildEntry(new List<string>());
            Assert.Equal(ProviderKind.WinGet, built.Source.Provider);
            Assert.Equal("7zip.7zip", built.Source.App);

            editor.Provider = ProviderKind.AlwaysBlue;
            Assert.Equal("App ID", editor.AppIdLabel);
            Assert.True(editor.ShowAllowFragile);

            editor.IsDirty = false;
            g.Apps.SelectedRow = null;
        });
    }

    [Fact]
    public void Bundles_renders_empty_and_with_an_inspected_template()
    {
        UiThread.Run(() =>
        {
            var g = Gui.Get();
            g.Bundles.RefreshKnown();
            var view = new BundlesView { DataContext = g.Bundles };
            AssertClean("bundles-empty", UiThread.Render(view, "bundles-empty"));

            var template = Environment.ExpandEnvironmentVariables(@"%LOCALAPPDATA%\AlwaysBlue\data\Templates\GoogleChrome");
            if (!File.Exists(Path.Combine(template, "Script", "Config.json")))
            {
                _out.WriteLine($"No template at {template}; the inspected render is skipped.");
                return;
            }

            // Inspect and preview run through the PowerShell modules (the runspace pool opens on first use).
            var errors = UiThread.Render(new BundlesView { DataContext = g.Bundles }, "bundles-inspected", height: 1100,
                whileShown: _ =>
                {
                    g.Bundles.Open(template);
                    Assert.True(UiThread.PumpUntil(() => !g.Bundles.IsBusy && (g.Bundles.HasInspection || g.Bundles.Error is not null), TimeSpan.FromSeconds(120)),
                        "Inspect did not finish");
                    Assert.True(g.Bundles.Error is null, g.Bundles.Error);
                    g.Bundles.PreviewVersion = "157.0.8103.6";
                    g.Bundles.PreviewFillCommand.Execute(null);
                    Assert.True(UiThread.PumpUntil(() => !g.Bundles.IsBusy && (g.Bundles.HasPreview || g.Bundles.Error is not null), TimeSpan.FromSeconds(60)),
                        "Preview did not finish");
                    Assert.True(g.Bundles.Error is null, g.Bundles.Error);
                });
            AssertClean("bundles-inspected", errors);
            _out.WriteLine(g.Bundles.PreviewSummary);
        });
    }

    [Fact]
    public void Enable_dialog_renders_with_candidates()
    {
        UiThread.Run(() =>
        {
            var g = Gui.Get();
            var manifest = new ManifestEntry("Google Chrome", "GoogleChrome", CatalogSource.EvergreenSource, "https://chromeenterprise.google/",
                false, true, @"C:\fake\GoogleChrome.json", "{}");
            var vm = new EnableAppViewModel(g.Core, manifest, new[] { "GoogleChrome" });
            foreach (var c in new[]
                     {
                         Gui.Candidate("141.0.7390.66", "x64", "msi", "Stable", chosen: true), Gui.Candidate("141.0.7390.66", "x86", "msi", "Stable"),
                         Gui.Candidate("140.0.7339.214", "x64", "msi", "Extended"), Gui.Candidate("142.0.7444.3", "x64", "msi", "Beta"),
                     })
                vm.Candidates.Add(new CandidateRow(c) { IsChosen = c.IsChosen });
            vm.Error = vm.Validate();
            var errors = UiThread.Render(new EnableAppDialog { DataContext = vm }, "dialog-enable", width: 820, height: 760);
            AssertClean("dialog-enable", errors);
        });
    }

    [Fact]
    public void New_app_function_dialog_renders()
    {
        UiThread.Run(() =>
        {
            var g = Gui.Get();
            var vm = new NewAppFunctionViewModel(g.Core) { IsLoading = false };
            vm.Patterns.Add(new AppPattern("GitHubRelease", "The latest release of a GitHub repository.", new[] { "Repository" },
                "owner/repo, e.g. PowerShell/PowerShell", null, @"\.msi$|\.exe$", @"(\d+(\.\d+){1,3})", "New-AlwaysBlueApp -Name PowerShell -Pattern GitHubRelease -Repository PowerShell/PowerShell"));
            vm.Patterns.Add(new AppPattern("WebPageLink", "A download link on a vendor's page.", new[] { "Uri" }, null, "The page with the link", null, null, null));
            vm.SelectedPattern = vm.Patterns[0];
            var errors = UiThread.Render(new NewAppFunctionDialog { DataContext = vm }, "dialog-newapp", width: 720, height: 760);
            AssertClean("dialog-newapp", errors);
        });
    }

    [Fact]
    public void Versions_dialog_renders_and_marks_the_filter()
    {
        UiThread.Run(() =>
        {
            var preview = new DiscoveryPreview(new[]
            {
                Gui.Candidate("141.0.7390.66", "x64", "msi", "Stable"), Gui.Candidate("141.0.7390.66", "x86", "msi", "Stable"),
                Gui.Candidate("140.0.7339.214", "x64", "msi", "Extended"),
            }, "3 candidates", false, "141.0.7390.66", "NewVersion", "141.0.7390.66 is newer than 140.0.7339.214");
            var vm = new VersionsViewModel(preview, new Dictionary<string, string?> { ["Architecture"] = "x64", ["Channel"] = "Stable" }, "140.0.7339.214");
            Assert.Single(vm.Candidates, c => c.IsMatch);
            var errors = UiThread.Render(new VersionsDialog { DataContext = vm }, "dialog-versions", width: 820, height: 600);
            AssertClean("dialog-versions", errors);
        });
    }

    [Fact]
    public void Splash_shows_the_logo_and_the_logo_asset_is_transparent()
    {
        UiThread.Run(() =>
        {
            // The logo the splash, title bar, Home and About use: 512 px, transparent background (the master's black is cut away).
            var logo = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/AlwaysBlue;component/Assets/alwaysblue.png", UriKind.Absolute));
            Assert.Equal(512, logo.PixelWidth);
            var corner = new byte[4];
            new System.Windows.Media.Imaging.FormatConvertedBitmap(logo, System.Windows.Media.PixelFormats.Bgra32, null, 0)
                .CopyPixels(new System.Windows.Int32Rect(0, 0, 1, 1), corner, 4, 0);
            Assert.Equal(0, corner[3]);

            // The splash window is never shown: its content is rendered off-screen like any view.
            var splash = new SplashWindow();
            var content = (FrameworkElement)splash.Content;
            splash.Content = null;
            content.DataContext = splash.Vm;
            splash.Vm.StatusText = "Loading the catalog…";
            AssertClean("splash", UiThread.Render(content, "splash", 420, 346));
            splash.Close();
        });
    }

    [Fact]
    public void Other_sections_still_render()
    {
        UiThread.Run(() =>
        {
            var g = Gui.Get();
            var home = new HomeViewModel(g.Catalog, g.Core);
            AssertClean("home", UiThread.Render(new HomeView { DataContext = home }, "home", until: () => home.AwaitingCount != "—"));
            // The Awaiting evaluation list with rows in it (the user's history may have none): the item template's bindings are checked too.
            home.Awaiting.Add(new AwaitingRow("GoogleChrome", "141.0.7390.66", "In progress", "tech@contoso.com", "since Oct 20"));
            Assert.True(home.HasAwaiting);
            AssertClean("home-awaiting", UiThread.Render(new HomeView { DataContext = home }, "home-awaiting"));
            AssertClean("runs", UiThread.Render(new RunsView { DataContext = new RunsViewModel(g.Jobs, g.Core) }, "runs"));
            // Settings shows the pipeline configuration read-only; nothing here is saved by the render.
            var settings = new SettingsViewModel(new AppSettings(), g.Core.Config);
            Assert.Equal(g.Core.Config.Paths.ResolvedDataRoot, settings.DataRootText);
            AssertClean("settings", UiThread.Render(new SettingsView(settings), "settings"));
        });
    }

    [Fact]
    public void Every_dropdown_shows_words_and_keeps_the_stored_value()
    {
        // The schedule box shows "Every 6 hours" for PT6H, any other duration in words, and reads words or ISO back.
        Assert.Equal("Every 6 hours", Choices.EveryToLabel("PT6H"));
        Assert.Equal("PT6H", Choices.EveryFromLabel("Every 6 hours"));
        Assert.Equal("PT2H", Choices.EveryFromLabel("PT2H"));
        Assert.Equal("PT2H", Choices.EveryFromLabel("every 2 hours"));
        Assert.Equal("P3D", Choices.EveryFromLabel("3 days"));
        Assert.Equal("Every 2 hours", Choices.EveryToLabel("PT2H"));
        Assert.Equal("soon", Choices.EveryFromLabel("soon"));   // not a duration: kept, and validation says so
        // Every enum value an app policy can hold has a label, so no dropdown ever shows blank.
        foreach (var (choices, type) in new (Choice[], Type)[]
                 {
                     (Choices.Provider, typeof(ProviderKind)), (Choices.Scheme, typeof(VersionScheme)), (Choices.VersionPolicy, typeof(VersionPolicy)),
                     (Choices.Sha256, typeof(Sha256Policy)), (Choices.Authenticode, typeof(AuthenticodePolicy)), (Choices.PackagingSource, typeof(PackagingSource)),
                     (Choices.UpgradeFrom, typeof(UpgradeFrom)), (Choices.Detection, typeof(DetectionMode)), (Choices.IntuneMode, typeof(IntunePublishMode)),
                     (Choices.Verb, typeof(PrepareAction)), (Choices.EvaluationStatus, typeof(AlwaysBlue.State.EvaluationStatus)),
                 })
            foreach (var value in Enum.GetValues(type))
                Assert.True(choices.Any(c => c.Value.Equals(value)), $"{type.Name}.{value} has no label");
        // Every built-in template Core knows has a label, so the dropdown never shows blank for a valid policy.
        foreach (var template in CatalogStore.BuiltInTemplates)
            Assert.True(Choices.BuiltInTemplate.Any(c => (string)c.Value == template), $"built-in template {template} has no label");
    }

    [Fact]
    public void Harness_never_runs_the_app_startup()
    {
        // No splash, no main window, no error dialog: only the off-screen render windows, and those close.
        UiThread.Run(() =>
        {
            UiThread.Pump(TimeSpan.FromMilliseconds(200));
            var open = Application.Current.Windows.Cast<Window>().Select(w => w.GetType().Name).ToList();
            Assert.True(open.Count == 0, "Windows open outside a render: " + string.Join(", ", open));
        });
    }
}
