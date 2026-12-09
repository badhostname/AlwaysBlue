using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AlwaysBlue.Metadata;
using AlwaysBlue.Services;
using AlwaysBlue.ViewModels;
using AlwaysBlue.Views;
using AlwaysBlue.Views.Dialogs;
using Microsoft.Data.Sqlite;
using Xunit;
using Xunit.Abstractions;

namespace AlwaysBlue.GUI.Tests;

/// <summary>
/// The Catalog's icons, details and winget rows, from local files only: a small winget index, an icon list pointing at
/// PNGs drawn here, and a stand-in for the winget manifest reader. Nothing is downloaded and the user's data folder,
/// catalog and crosswalk are never written.
/// </summary>
public sealed class MetadataViewTests : IDisposable
{
    private readonly ITestOutputHelper _out;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ab-gui-meta-" + Guid.NewGuid().ToString("N"));

    public MetadataViewTests(ITestOutputHelper output) => _out = output;

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private void AssertClean(string name, IReadOnlyList<string> errors)
    {
        foreach (var e in errors) _out.WriteLine(e);
        _out.WriteLine($"rendered {Path.Combine(UiThread.RenderDir, name + ".png")}");
        var paths = UiThread.PathErrors(errors);
        Assert.True(paths.Count == 0, $"{name}: binding path errors:\n" + string.Join("\n", paths));
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var d in Descendants<T>(child)) yield return d;
        }
    }

    /// <summary>A rounded square in one colour, as a PNG file (an app icon stand-in).</summary>
    private string Icon(string name, Color color, int size = 256)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            dc.DrawRoundedRectangle(new SolidColorBrush(color), null, new Rect(0, 0, size, size), size / 5.0, size / 5.0);
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, "src")).FullName, name + ".png");
        using var file = File.Create(path);
        encoder.Save(file);
        return path;
    }

    private string IndexMsix()
    {
        var src = Directory.CreateDirectory(Path.Combine(_root, "src")).FullName;
        var db = Path.Combine(src, "index.db");
        using (var c = new SqliteConnection($"Data Source={db};Pooling=False"))
        {
            c.Open();
            void Exec(string sql)
            {
                using var cmd = c.CreateCommand();
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }
            Exec("CREATE TABLE metadata(name TEXT PRIMARY KEY NOT NULL, value TEXT NOT NULL)");
            Exec("CREATE TABLE packages(rowid INTEGER PRIMARY KEY, id TEXT NOT NULL, name TEXT NOT NULL, moniker TEXT, latest_version TEXT NOT NULL, arp_min_version TEXT, arp_max_version TEXT, hash BLOB)");
            Exec("CREATE TABLE tags2(rowid INTEGER PRIMARY KEY, tag TEXT NOT NULL)");
            Exec("CREATE TABLE tags2_map(tag INT64 NOT NULL, package INT64 NOT NULL, PRIMARY KEY(tag, package))");
            Exec("CREATE TABLE norm_names2(norm_name TEXT NOT NULL, package INT64 NOT NULL, PRIMARY KEY(norm_name, package))");
            Exec("CREATE TABLE norm_publishers2(norm_publisher TEXT NOT NULL, package INT64 NOT NULL, PRIMARY KEY(norm_publisher, package))");
            Exec("INSERT INTO metadata VALUES('majorVersion', '2'), ('lastwritetime', '1793128799')");
            Exec("""
                INSERT INTO packages(rowid, id, name, moniker, latest_version) VALUES
                (1, 'Google.Chrome', 'Google Chrome', 'chrome', '156.0.8078.48'),
                (2, 'Google.Chrome.Beta', 'Google Chrome Beta', NULL, '157.0.8103.15'),
                (3, '7zip.7zip', '7-Zip', '7zip', '26.05'),
                (4, 'Notepad++.Notepad++', 'Notepad++', 'notepad++', '8.9.8.1'),
                (5, 'Contoso.ChromeHelper', 'Contoso Chrome Helper', NULL, '1.0')
                """);
            Exec("INSERT INTO norm_names2 VALUES('googlechrome', 1), ('googlechromebeta', 2), ('7zip', 3), ('notepad++', 4)");
            Exec("INSERT INTO norm_publishers2 VALUES('google', 1), ('google', 2), ('igorpavlov', 3), ('donho', 4)");
        }
        var msix = Path.Combine(src, "source2.msix");
        using (var zip = ZipFile.Open(msix, ZipArchiveMode.Create)) zip.CreateEntryFromFile(db, "Public/index.db");
        return msix;
    }

    private CatalogMetadata Metadata(Task? gate = null)
    {
        var chrome = Icon("chrome", Color.FromRgb(0x1A, 0x73, 0xE8));
        var zip = Icon("7zip", Color.FromRgb(0x2E, 0x7D, 0x32), 48);
        var db = Path.Combine(_root, "src", "icons.json");
        File.WriteAllText(db, $$"""
            { "icons_and_screenshots": {
                "chrome": { "icon": "{{new Uri(chrome).AbsoluteUri}}" },
                "7zip": { "icon": "{{new Uri(zip).AbsoluteUri}}" } } }
            """);
        var cfg = new AlwaysBlue.Config.MetadataConfig { WinGetIndexUrl = new Uri(IndexMsix()).AbsoluteUri, IconDatabaseUrl = new Uri(db).AbsoluteUri };
        var service = new MetadataService(cfg, Path.Combine(_root, "meta"), Path.Combine(_root, "media"),
            Directory.CreateDirectory(Path.Combine(_root, "catalog")).FullName, MetadataHttp.Create(),
            async (id, version, ct) =>
            {
                if (gate is not null) await gate.ConfigureAwait(false);
                return id switch
                {
                    "Google.Chrome" => new WinGetPackageInfo(id, version, "Google Chrome", "Google LLC",
                        "Chrome is the official web browser from Google, built to be fast, secure, and customizable.",
                        "https://www.google.com/chrome/", "Freeware", "https://www.google.com/chrome/terms/", null, null, null,
                        "https://github.com/microsoft/winget-pkgs/tree/master/manifests/g/Google/Chrome/156.0.8078.48"),
                    "7zip.7zip" => new WinGetPackageInfo(id, version, "7-Zip", "Igor Pavlov",
                        "Free and open-source file archiver with a high compression ratio.", "https://www.7-zip.org/", "LGPL-2.1-or-later",
                        null, "https://www.7-zip.org/history.txt", null, null, null),
                    _ => null,
                };
            },
            downsize: CatalogMetadata.Downsize);
        return new CatalogMetadata(service);
    }

    [Fact]
    public void Catalog_shows_icons_winget_rows_and_the_details_of_an_Evergreen_app_and_records_the_match()
    {
        UiThread.Run(() =>
        {
            var g = Gui.Get();
            var metadata = Metadata();
            g.Core.Metadata = metadata;
            try
            {
                var vm = new CatalogViewModel(g.Source, g.Jobs, g.Core, g.Apps);
                vm.Load();
                Assert.True(UiThread.PumpUntil(() => !vm.IsLoading && vm.Snapshot.Any(e => e.IsWinGet), TimeSpan.FromSeconds(30)), "the catalog did not load");

                // Under All the winget packages list too, and the header and the source bar count each source.
                Assert.Equal(CatalogScope.All, vm.Filter.Scope);
                Assert.Equal(5, vm.Rows.Cast<ManifestEntry>().Count(e => e.IsWinGet));
                Assert.Contains(", 5 winget", vm.CountText);
                Assert.Equal(5, vm.ScopeOptions.Single(o => o.Value == CatalogScope.WinGet).Count);
                Assert.Equal(vm.Snapshot.Count, vm.ScopeOptions.Single(o => o.Value == CatalogScope.All).Count);
                vm.SearchText = "chrome";
                var rows = vm.Rows.Cast<ManifestEntry>().ToList();
                Assert.Contains(rows, e => e.IsWinGet && e.Application == "Google.Chrome");
                Assert.Equal(rows.Count(e => e.IsWinGet), vm.Counts.WinGet);
                Assert.Equal(rows.Count, vm.Counts.All);
                var evergreen = rows.FirstOrDefault(e => e.Source == CatalogSource.EvergreenSource && e.Application == "GoogleChrome");
                Assert.NotNull(evergreen);

                // The Evergreen app: suggested winget package, its description and an icon from the icon list.
                vm.SelectedEntry = evergreen;
                var ready = UiThread.PumpUntil(() => vm.Details is { Metadata.Description: not null } && !vm.IsLoadingDetails, TimeSpan.FromSeconds(30));
                Assert.True(ready, $"details: {(vm.Details is null ? "none" : $"{vm.Details.Match.State} {vm.Details.Match.WinGetId} '{vm.Details.Description}' icon {vm.Details.HasIcon} ({vm.Details.Metadata.IconUrl}) error {vm.Details.Error}")}; "
                    + $"loading {vm.IsLoadingDetails}; error {vm.DetailsError}; icons {metadata.Service.Icons.LastError}; index {metadata.Service.Index.LastError}; db {metadata.Service.IconDb.LastError}");
                var iconPath = metadata.Service.Icons.FilePath("Evergreen", "GoogleChrome");
                _out.WriteLine($"details icon {vm.Details!.HasIcon} url {vm.Details.Metadata.IconUrl} origin {vm.Details.IconOrigin}; file {File.Exists(iconPath)}; icons error {metadata.Service.Icons.LastError}; image {(File.Exists(iconPath) ? CatalogMetadata.LoadImage(iconPath, 40)?.ToString() ?? "null" : "-")}");
                AssertClean("catalog-details", UiThread.Render(new CatalogView { DataContext = vm }, "catalog-details",
                    // The text shows first; the icon follows it.
                    until: () => vm.Details is { Metadata.Description: not null, HasIcon: true } && !vm.IsLoadingDetails && evergreen!.Visual?.HasIcon == true,
                    timeout: TimeSpan.FromSeconds(30),
                    whileShown: v =>
                    {
                        Assert.Equal(CrosswalkState.Suggested, vm.Details!.Match.State);
                        Assert.Equal("Google.Chrome", vm.Details.Match.WinGetId);
                        Assert.True(vm.Details.HasIcon);
                        Assert.Equal("Google LLC", vm.Details.Publisher);
                        Assert.Equal("156.0.8078.48", vm.Details.LatestVersion);
                        Assert.False(vm.IsManifestExpanded);
                        var confirm = Descendants<Button>(v).Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "CatalogConfirmWinGet");
                        Assert.Equal(Visibility.Visible, confirm.Visibility);
                        // Rows on screen have their icons; the cached icon is at most 192 px.
                        var cached = metadata.Service.Icons.FilePath("Evergreen", "GoogleChrome");
                        var frame = BitmapDecoder.Create(new Uri(cached), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
                        Assert.True(frame.PixelWidth <= CatalogMetadata.MaxIconPixels, $"the cached icon is {frame.PixelWidth}px");
                    }));

                // Confirm: written to the (temporary) catalog folder's _crosswalk.json, and shown as confirmed.
                vm.ConfirmWinGetCommand.Execute(null);
                Assert.True(UiThread.PumpUntil(() => vm.Details?.Match.State == CrosswalkState.Confirmed && !vm.IsLoadingDetails, TimeSpan.FromSeconds(20)));
                Assert.Equal("Google.Chrome", metadata.Service.Crosswalk.Read()["Evergreen/GoogleChrome"].WinGet);
                Assert.StartsWith(Path.Combine(_root, "catalog"), metadata.Service.Crosswalk.Path);
                AssertClean("catalog-details-confirmed", UiThread.Render(new CatalogView { DataContext = vm }, "catalog-details-confirmed",
                    whileShown: v =>
                    {
                        var forget = Descendants<Button>(v).Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "CatalogForgetWinGet");
                        Assert.Equal(Visibility.Visible, forget.Visibility);
                    }));

                // A winget row: no crosswalk card, no manifest card, the latest version and the manifests link.
                vm.SelectedEntry = rows.First(e => e.IsWinGet && e.Application == "Google.Chrome");
                AssertClean("catalog-details-winget", UiThread.Render(new CatalogView { DataContext = vm }, "catalog-details-winget",
                    until: () => vm.Details is { IsWinGet: true } && !vm.IsLoadingDetails, timeout: TimeSpan.FromSeconds(20),
                    whileShown: v =>
                    {
                        Assert.Equal("Package ID", vm.SelectedEntry!.IdLabel);
                        var card = Descendants<Border>(v).Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "CatalogWinGetMatch");
                        Assert.Equal(Visibility.Collapsed, card.Visibility);
                        var manifest = Descendants<Expander>(v).Single(x => System.Windows.Automation.AutomationProperties.GetAutomationId(x) == "CatalogManifest");
                        Assert.Equal(Visibility.Collapsed, manifest.Visibility);
                    }));

                // Choose…: the picker starts with the suggestions and searches the whole list.
                var index = metadata.Service.Index.Current!;
                var picker = new WinGetPickerViewModel(index, "Google Chrome", index.Search("chrome", 3), "Google.Chrome");
                Assert.Equal("Google.Chrome", picker.Selected!.Id);
                picker.Query = "7-zip";
                Assert.Equal("7zip.7zip", picker.Results.Single().Id);
                picker.Query = "";
                AssertClean("dialog-winget-picker", UiThread.Render(new WinGetPickerDialog { DataContext = picker }, "dialog-winget-picker", width: 720, height: 520));
            }
            finally
            {
                g.Core.Metadata = null;
            }
        });
    }

    /// <summary>
    /// A core of its own over a scratch alwaysblue.json, catalog and data folder: the Apps list then holds the
    /// policies this test writes, whatever the technician's own catalog holds (they may delete 7zip any day).
    /// </summary>
    private CorePipelineService ScratchCore(params (string Name, string Provider, string App, string DisplayName)[] policies)
    {
        var catalog = Directory.CreateDirectory(Path.Combine(_root, "scratch-catalog")).FullName;
        var template = File.ReadAllText(Path.Combine(RepoRoot(), "modules", "AlwaysBlue.Pipeline", "Templates", "CatalogEntry.json"));
        foreach (var (name, provider, app, display) in policies)
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(template)!.AsObject();
            node["Name"] = name;
            node["DisplayName"] = display;
            node["AlwaysBlueId"] = Guid.NewGuid().ToString();
            node["Source"]!["Provider"] = provider;
            node["Source"]!["App"] = app;
            File.WriteAllText(Path.Combine(catalog, name + ".json"), node.ToJsonString());
        }
        var config = Path.Combine(_root, "alwaysblue.json");
        File.WriteAllText(config, System.Text.Json.JsonSerializer.Serialize(new
        {
            Paths = new { CatalogPath = catalog, DataRoot = Path.Combine(_root, "scratch-data") },
        }));
        var before = Environment.GetEnvironmentVariable("ALWAYSBLUE_CONFIG");
        Environment.SetEnvironmentVariable("ALWAYSBLUE_CONFIG", config);
        try { return new CorePipelineService(new BackgroundJobTracker()); }
        finally { Environment.SetEnvironmentVariable("ALWAYSBLUE_CONFIG", before); }
    }

    private static string RepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "AlwaysBlue.slnx"))) return d.FullName;
        throw new DirectoryNotFoundException("the repository root (AlwaysBlue.slnx) was not found above the test folder");
    }

    [Fact]
    public void Apps_rows_and_the_editor_show_the_icon_and_description_of_each_app()
    {
        UiThread.Run(() =>
        {
            using var core = ScratchCore(("7zip", "Evergreen", "7zip", "7-Zip"));
            var apps = new AppsViewModel(core);
            var metadata = Metadata();
            core.Metadata = metadata;
            try
            {
                // The index first, so 7zip is matched to its winget package.
                Assert.NotNull(metadata.EnsureIndexAsync().GetAwaiter().GetResult());
                apps.Load();
                Assert.True(UiThread.PumpUntil(() => !apps.IsLoading && apps.Rows.Cast<AppRow>().Any(r => r.Visual is not null), TimeSpan.FromSeconds(20)));
                var row = apps.Rows.Cast<AppRow>().FirstOrDefault(r => r.Entry?.Source.App == "7zip");
                Assert.NotNull(row);
                apps.SelectedRow = row;
                AssertClean("apps-icons", UiThread.Render(new AppsView { DataContext = apps }, "apps-icons",
                    until: () => row!.Visual is { HasIcon: true, HasDescription: true }, timeout: TimeSpan.FromSeconds(30),
                    whileShown: v =>
                    {
                        var description = Descendants<TextBlock>(v).Single(t => System.Windows.Automation.AutomationProperties.GetAutomationId(t) == "PolicyDescription");
                        Assert.Equal(Visibility.Visible, description.Visibility);
                        Assert.StartsWith("Free and open-source file archiver", description.Text);
                    }));
            }
            finally
            {
                core.Metadata = null;
                if (apps.Editor is { } editor) editor.IsDirty = false;
                apps.SelectedRow = null;
            }
        });
    }
    [Fact]
    public void Details_set_by_hand_show_in_the_catalog_with_the_icon_copied_under_the_catalog_folder()
    {
        UiThread.Run(() =>
        {
            var g = Gui.Get();
            var metadata = Metadata();
            g.Core.Metadata = metadata;
            try
            {
                var vm = new CatalogViewModel(g.Source, g.Jobs, g.Core, g.Apps);
                vm.Load();
                Assert.True(UiThread.PumpUntil(() => !vm.IsLoading && vm.Snapshot.Any(e => e.IsWinGet), TimeSpan.FromSeconds(30)), "the catalog did not load");
                vm.SearchText = "chrome";
                var evergreen = vm.Rows.Cast<ManifestEntry>().First(e => e.Source == CatalogSource.EvergreenSource && e.Application == "GoogleChrome");
                vm.SelectedEntry = evergreen;
                Assert.True(UiThread.PumpUntil(() => vm.Details is { Metadata.Description: not null } && !vm.IsLoadingDetails, TimeSpan.FromSeconds(30)));
                Assert.Equal("Google LLC", vm.Details!.Publisher);
                Assert.False(vm.Details.HasChosen);

                // The form, filled as a technician would: a publisher, a description and a 1024 px picture to import.
                var app = evergreen.AsCatalogApp();
                var edit = new EditDetailsViewModel(app, evergreen.Name, vm.Details.Metadata, metadata.ChosenDetails(app), metadata, vm.Details.Icon);
                Assert.StartsWith("Now: Google LLC", edit.PublisherPlaceholder);
                edit.Publisher = "Alphabet";
                edit.Description = "Set here.";
                edit.UseFile(Icon("big", Color.FromRgb(0xC0, 0x39, 0x2B), 1024));
                Assert.Equal(IconChoice.File, edit.IconChoice);
                Assert.True(edit.HasIconPreview);
                Assert.True(edit.Save(), edit.Error);

                // Written beside the policies; the picture is a PNG of at most 512 px under _media.
                var store = metadata.Service.Details;
                Assert.StartsWith(Path.Combine(_root, "catalog"), store.Path);
                var saved = store.Get("Evergreen", "GoogleChrome");
                Assert.Equal("Alphabet", saved.Publisher);
                Assert.Equal("_media/evergreen-googlechrome.png", saved.Icon);
                var media = store.IconFilePath(saved)!;
                Assert.True(File.Exists(media));
                var frame = BitmapDecoder.Create(new Uri(media), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
                Assert.Equal(CatalogMetadata.MaxMediaPixels, frame.PixelWidth);

                // The details pane shows them, with the pill, and the Edit details button is there.
                Assert.True(UiThread.PumpUntil(() => vm.Details is { HasChosen: true, Publisher: "Alphabet" } && !vm.IsLoadingDetails, TimeSpan.FromSeconds(20)),
                    $"details after save: {vm.Details?.Publisher} chosen {vm.Details?.HasChosen}");
                Assert.Equal("Set here.", vm.Details!.Description);
                Assert.Equal(new Uri(media).AbsoluteUri, vm.Details.Metadata.IconUrl);
                AssertClean("catalog-details-chosen", UiThread.Render(new CatalogView { DataContext = vm }, "catalog-details-chosen",
                    until: () => vm.Details is { HasIcon: true }, timeout: TimeSpan.FromSeconds(20),
                    whileShown: v =>
                    {
                        Assert.Contains(Descendants<Button>(v), b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "CatalogEditDetails");
                        var pill = Descendants<StatusBadge>(v).Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "CatalogChosenPill");
                        Assert.Equal(Visibility.Visible, pill.Visibility);
                        Assert.Equal("Publisher, description, icon set here", vm.Details!.ChosenText);
                    }));

                // Back to the default: the entry goes, winget's publisher returns.
                var reset = new EditDetailsViewModel(app, evergreen.Name, vm.Details.Metadata, metadata.ChosenDetails(app), metadata, vm.Details.Icon);
                Assert.Equal(IconChoice.File, reset.IconChoice);
                reset.Publisher = ""; reset.Description = "";
                reset.UseDefaultIconCommand.Execute(null);
                Assert.True(reset.Save(), reset.Error);
                Assert.Empty(store.Read());
                Assert.True(UiThread.PumpUntil(() => vm.Details is { HasChosen: false, Publisher: "Google LLC" } && !vm.IsLoadingDetails, TimeSpan.FromSeconds(20)));
            }
            finally
            {
                g.Core.Metadata = null;
            }
        });
    }

    [Fact]
    public void Catalog_filter_pane_cards_and_tiles_render_at_1440_and_1012_and_the_details_show_while_loading()
    {
        UiThread.Run(() =>
        {
            var g = Gui.Get();
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var metadata = Metadata(gate.Task);
            g.Core.Metadata = metadata;
            try
            {
                var vm = new CatalogViewModel(g.Source, g.Jobs, g.Core, g.Apps);
                vm.Load();
                Assert.True(UiThread.PumpUntil(() => !vm.IsLoading && vm.Snapshot.Any(e => e.IsWinGet), TimeSpan.FromSeconds(30)), "the catalog did not load");

                // A search and a condition, at the widest and the narrowest content width: no pane, the Filter
                // button counts the conditions and the strip shows them.
                vm.SearchText = "chrome";
                vm.Filter.ByColumn.Set(new[] { new ColumnCondition("source", "in", Values: new[] { "Evergreen", "winget" }) });
                foreach (var width in new[] { 1440.0, 1012.0 })
                {
                    var name = $"catalog-filters-{width:0}";
                    AssertClean(name, UiThread.Render(new CatalogView { DataContext = vm }, name, width: width,
                        whileShown: v =>
                        {
                            Assert.DoesNotContain(Descendants<Border>(v), b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "CatalogFilterPane");
                            var filter = Descendants<Button>(v).Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "CatalogFilter");
                            Assert.True(filter.IsVisible);
                            Assert.Contains(Descendants<InkCenteredText>(filter), t => t.Text == "1");
                            Assert.True(Descendants<Border>(v).Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "ColumnFilterStrip").IsVisible);
                        }));
                }
                vm.Filter.ByColumn.Clear();

                // The source bar narrows the rows; it is not a condition.
                vm.SearchText = "";
                vm.Filter.Scope = CatalogScope.WinGet;
                Assert.Equal(5, vm.Rows.Cast<ManifestEntry>().Count());
                Assert.False(vm.IsFiltered);
                Assert.StartsWith("5 of ", vm.CountText);
                vm.Filter.Scope = CatalogScope.All;
                vm.Filter.ByColumn.Set(new[] { new ColumnCondition("inApps", "exists") });
                Assert.All(vm.Rows.Cast<ManifestEntry>(), e => Assert.True(e.InCatalog));
                Assert.True(vm.IsFiltered);
                vm.Filter.ByColumn.Clear();

                // Cards and tiles, ordered by ID.
                vm.SearchText = "google";
                vm.OrderBy = CatalogOrder.Id;
                var ordered = vm.Rows.Cast<ManifestEntry>().Select(e => e.Application).ToList();
                Assert.Equal(ordered.OrderBy(a => a, StringComparer.OrdinalIgnoreCase), ordered);
                vm.SelectedEntry = vm.Rows.Cast<ManifestEntry>().First();
                foreach (var mode in new[] { CatalogViewMode.Cards, CatalogViewMode.Tiles })
                {
                    vm.ViewMode = mode;
                    var name = $"catalog-{mode.ToString().ToLowerInvariant()}";
                    AssertClean(name, UiThread.Render(new CatalogView { DataContext = vm }, name,
                        whileShown: v =>
                        {
                            var id = mode == CatalogViewMode.Cards ? "CatalogCards" : "CatalogTiles";
                            var list = Descendants<ListBox>(v).Single(l => System.Windows.Automation.AutomationProperties.GetAutomationId(l) == id);
                            Assert.Equal(Visibility.Visible, list.Visibility);
                            Assert.True(Descendants<ListBoxItem>(list).Any(), $"{mode} shows no items");
                            Assert.Equal(Visibility.Collapsed, Descendants<DataGrid>(v).Single().Visibility);
                            // The selection is drawn on the card, the same distance from each side of its slot.
                            var item = Descendants<ListBoxItem>(list).Single(i => i.IsSelected);
                            var face = Descendants<Border>(item).First();
                            Assert.Equal(System.Windows.Media.Brushes.Transparent.ToString(), (item.Background ?? System.Windows.Media.Brushes.Transparent).ToString());
                            var at = face.TransformToAncestor(item).Transform(new Point(0, 0));
                            var right = item.ActualWidth - at.X - face.ActualWidth;
                            var bottom = item.ActualHeight - at.Y - face.ActualHeight;
                            _out.WriteLine($"{mode}: slot {item.ActualWidth:0.#}x{item.ActualHeight:0.#}, card at {at.X:0.#},{at.Y:0.#} size {face.ActualWidth:0.#}x{face.ActualHeight:0.#}");
                            Assert.True(Math.Abs(at.X - right) < 1, $"{mode}: the card sits {at.X:0.#} px from the left and {right:0.#} px from the right");
                            Assert.True(Math.Abs(at.Y - bottom) < 1, $"{mode}: the card sits {at.Y:0.#} px from the top and {bottom:0.#} px from the bottom");
                        }));
                }
                Assert.Equal("Tiles", AlwaysBlue.Services.ViewPrefs.Get("Catalog.ViewMode"));
                vm.ViewMode = CatalogViewMode.List;
                vm.OrderBy = CatalogOrder.Name;

                // Details while the winget manifest is still being read, then after.
                vm.SearchText = "7-zip";
                var zip = vm.Rows.Cast<ManifestEntry>().First(e => e.Source == CatalogSource.EvergreenSource && e.Application == "7zip");
                vm.SelectedEntry = zip;
                AssertClean("catalog-details-loading", UiThread.Render(new CatalogView { DataContext = vm }, "catalog-details-loading",
                    whileShown: v =>
                    {
                        Assert.True(vm.IsLoadingDetails);
                        Assert.True(vm.ShowDetailsPlaceholder);
                        var placeholder = Descendants<StackPanel>(v).Single(p => System.Windows.Automation.AutomationProperties.GetAutomationId(p) == "CatalogDetailsPlaceholder");
                        Assert.Equal(Visibility.Visible, placeholder.Visibility);
                    }));
                gate.SetResult();
                AssertClean("catalog-details-loaded", UiThread.Render(new CatalogView { DataContext = vm }, "catalog-details-loaded",
                    until: () => vm.Details is { Metadata.Description: not null } && !vm.IsLoadingDetails, timeout: TimeSpan.FromSeconds(30),
                    whileShown: v =>
                    {
                        Assert.False(vm.ShowDetailsPlaceholder);
                        Assert.Equal("https://www.7-zip.org/history.txt", vm.Details!.ReleaseNotesUrl);
                    }));

                // A missing value says so instead of leaving a hole (Chrome's manifest has no release notes).
                vm.SearchText = "chrome";
                vm.SelectedEntry = vm.Rows.Cast<ManifestEntry>().First(e => e.Source == CatalogSource.EvergreenSource && e.Application == "GoogleChrome");
                AssertClean("catalog-details-not-available", UiThread.Render(new CatalogView { DataContext = vm }, "catalog-details-not-available",
                    until: () => vm.Details is { Metadata.Description: not null } && !vm.IsLoadingDetails, timeout: TimeSpan.FromSeconds(30),
                    whileShown: v =>
                    {
                        var rows = Descendants<Grid>(v).Single(gr => System.Windows.Automation.AutomationProperties.GetAutomationId(gr) == "CatalogDetailRows");
                        Assert.Contains(Descendants<TextBlock>(rows), tb => tb.Text == "Not available" && tb.IsVisible);
                    }));
            }
            finally
            {
                gate.TrySetResult();
                g.Core.Metadata = null;
            }
        });
    }

    [Fact]
    public void Apps_filter_button_and_the_main_action_render_at_1440_and_1012()
    {
        UiThread.Run(() =>
        {
            var g = Gui.Get();
            g.Apps.Load();
            Assert.True(UiThread.PumpUntil(() => !g.Apps.IsLoading && g.Apps.Rows.Cast<object>().Any(), TimeSpan.FromSeconds(20)));
            var row = g.Apps.Rows.Cast<AppRow>().First(r => r.Entry is not null);
            g.Apps.SelectedRow = row;
            try
            {
                foreach (var width in new[] { 1440.0, 1012.0 })
                {
                    var name = $"apps-filters-{width:0}";
                    AssertClean(name, UiThread.Render(new AppsView { DataContext = g.Apps }, name, width: width,
                        whileShown: v =>
                        {
                            Assert.DoesNotContain(Descendants<Border>(v), b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "AppsFilterPane");
                            Assert.True(Descendants<Button>(v).Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "AppsFilter").IsVisible);
                            // One accent action and the More menu instead of nine buttons.
                            var actions = Descendants<StackPanel>(v).Single(p => System.Windows.Automation.AutomationProperties.GetAutomationId(p) == "PolicyMainAction");
                            Assert.Equal(2, Descendants<Button>(actions).Count());
                            var more = Descendants<Button>(v).Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "PolicyMore");
                            // Evaluation, Inspect bundle, Open file, Edit details, Forget version, Forget app, Delete.
                            Assert.Equal(7, more.ContextMenu!.Items.OfType<MenuItem>().Count());
                            Assert.DoesNotContain(Descendants<Button>(v), b => b.Content is string s && s == "Inspect bundle");
                        }));
                }
                g.Apps.Filter.NeedsAttention();
                Assert.All(g.Apps.Rows.Cast<AppRow>(), r => Assert.Contains(r.Status, new[] { "Failed", "Degraded", "Invalid" }));
                Assert.True(g.Apps.IsFiltered);
            }
            finally
            {
                g.Apps.Filter.ByColumn.Clear();
                if (g.Apps.Editor is { } editor) editor.IsDirty = false;
                g.Apps.SelectedRow = null;
            }
        });
    }
}
