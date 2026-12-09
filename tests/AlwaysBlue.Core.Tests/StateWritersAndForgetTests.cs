// The state store under more than one writer, and forgetting what it holds.
using System.Text.Json;
using AlwaysBlue.Catalog;
using AlwaysBlue.Config;
using AlwaysBlue.Logging;
using AlwaysBlue.Pipeline;
using AlwaysBlue.Services;
using AlwaysBlue.State;
using Xunit;

namespace AlwaysBlue.Tests;

public sealed class StateWritersAndForgetTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ab-state-" + Guid.NewGuid().ToString("N"));
    private readonly AlwaysBlueConfig _cfg;
    private readonly JsonStateStore _store;
    private readonly MemoryLog _log = new();

    public StateWritersAndForgetTests()
    {
        Directory.CreateDirectory(_root);
        var cfgPath = Path.Combine(_root, "alwaysblue.json");
        File.WriteAllText(cfgPath, JsonSerializer.Serialize(new { Paths = new { DataRoot = _root, CatalogPath = Path.Combine(_root, "catalog") } }));
        _cfg = AlwaysBlueConfig.Load(cfgPath);
        _store = new JsonStateStore(_cfg.Paths.StatePath);
    }

    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch (IOException) { } }

    [Fact]
    public void UpdateApp_from_many_writers_loses_nothing()
    {
        // Two stores (as two processes) each count 50 times: every count lands.
        var other = new JsonStateStore(_cfg.Paths.StatePath);
        Parallel.For(0, 100, i => (i % 2 == 0 ? _store : other).UpdateApp("App", s => { s.ConsecutiveFailures++; return s; }));
        Assert.Equal(100, _store.GetApp("App").ConsecutiveFailures);
    }

    [Fact]
    public void A_runs_save_keeps_the_evaluation_a_technician_wrote_meanwhile()
    {
        // The run loaded the app at its start...
        var run = _store.GetApp("App");
        run.GetOrAddVersion("1.0");
        _store.SaveApp(run);
        // ...the technician evaluated 1.0 while it ran...
        _store.UpdateApp("App", s => { s.Versions["1.0"].EvaluationStatus = EvaluationStatus.Approved; s.Versions["1.0"].AssignedTo.Add("tech@contoso.com"); return s; });
        // ...and the run saves what it learned.
        run.CurrentVersion = "1.0";
        run.Versions["1.0"].Sha256 = "abc";
        _store.UpdateApp("App", disk => StateMerge.RunOverTechnician(run, disk));

        var saved = _store.GetApp("App");
        Assert.Equal("1.0", saved.CurrentVersion);
        Assert.Equal("abc", saved.Versions["1.0"].Sha256);
        Assert.Equal(EvaluationStatus.Approved, saved.Versions["1.0"].EvaluationStatus);
        Assert.Equal("tech@contoso.com", Assert.Single(saved.Versions["1.0"].AssignedTo));
    }

    [Fact]
    public void Forgetting_a_version_drops_its_state_and_files_and_moves_current_back()
    {
        var work = _cfg.Paths.WorkPath;
        string Download(string v) { var d = Directory.CreateDirectory(Path.Combine(work, "Downloads", "App", v)).FullName; var f = Path.Combine(d, "setup.msi"); File.WriteAllText(f, v); return f; }
        string Bundle(string v) { var d = Directory.CreateDirectory(Path.Combine(work, "Bundles", "App", v.Replace('.', '_'), "Script")).Parent!.FullName; File.WriteAllText(Path.Combine(d, "Script", "Config.json"), "{}"); return d; }
        var s = _store.GetApp("App");
        foreach (var (v, age) in new[] { ("1.0", 20), ("2.0", 10) })
        {
            var vs = s.GetOrAddVersion(v);
            vs.DiscoveredUtc = DateTimeOffset.UtcNow.AddDays(-age);
            vs.DownloadPath = Download(v);
            vs.BundlePath = Bundle(v);
            vs.Stages[StageNames.Acquire] = new StageRecord { Status = StageStatus.Succeeded };
        }
        s.CurrentVersion = "2.0";
        s.LastSeenVersion = "2.0";
        _store.SaveApp(s);

        var report = StateCleanup.ForgetVersion(_cfg, _store, "App", "2.0", keepFiles: false, force: false, _log);
        Assert.Equal("2.0", Assert.Single(report.VersionsForgotten));
        Assert.False(Directory.Exists(Path.Combine(work, "Downloads", "App", "2.0")));
        Assert.False(Directory.Exists(Path.Combine(work, "Bundles", "App", "2_0")));
        Assert.True(File.Exists(Path.Combine(work, "Downloads", "App", "1.0", "setup.msi")));
        var after = _store.GetApp("App");
        Assert.Equal("1.0", after.CurrentVersion);
        Assert.Equal("1.0", after.LastSeenVersion);
        Assert.False(after.Versions.ContainsKey("2.0"));

        // An unknown version is a note, not an error; --keep-files leaves the folder.
        Assert.Contains("no version '9.9'", Assert.Single(StateCleanup.ForgetVersion(_cfg, _store, "App", "9.9", false, false, _log).Notes));
        StateCleanup.ForgetVersion(_cfg, _store, "App", "1.0", keepFiles: true, force: false, _log);
        Assert.True(File.Exists(Path.Combine(work, "Downloads", "App", "1.0", "setup.msi")));
        Assert.Null(_store.GetApp("App").CurrentVersion);
    }

    [Fact]
    public void A_published_version_is_refused_without_force_and_the_whole_app_goes_with_it()
    {
        var s = _store.GetApp("App");
        var vs = s.GetOrAddVersion("1.0");
        vs.PublishIds["Intune:t1:App"] = "app-id";
        _store.SaveApp(s);
        Directory.CreateDirectory(Path.Combine(_cfg.Paths.WorkPath, "Output", "App"));

        var refused = StateCleanup.ForgetVersion(_cfg, _store, "App", "1.0", false, false, _log);
        Assert.False(refused.DidAnything);
        Assert.Contains("undo-publish", Assert.Single(refused.Notes));
        Assert.Contains("undo-publish", Assert.Single(StateCleanup.ForgetApp(_cfg, _store, "App", false, false, _log).Notes));
        Assert.True(_store.GetApp("App").Versions.ContainsKey("1.0"));

        var forced = StateCleanup.ForgetApp(_cfg, _store, "App", keepFiles: false, force: true, _log);
        Assert.True(forced.StateFileRemoved);
        Assert.False(Directory.Exists(Path.Combine(_cfg.Paths.WorkPath, "Output", "App")));
        Assert.Empty(_store.GetApp("App").Versions);
        Assert.False(_store.DeleteApp("App"));
    }

    [Fact]
    public void Forgetting_a_version_never_deletes_outside_the_work_folder()
    {
        var work = _cfg.Paths.WorkPath;
        var download = Path.Combine(Directory.CreateDirectory(Path.Combine(work, "Downloads", "App", "2.0")).FullName, "setup.msi");
        File.WriteAllText(download, "x");
        // A bundle on a technician's share (Packaging.BundleRoot), and a package in a look-alike folder next to Work.
        var share = Directory.CreateDirectory(Path.Combine(_root, "Share", "Bundles", "App", "2_0")).FullName;
        File.WriteAllText(Path.Combine(share, "Config.json"), "{}");
        var lookAlike = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, "Work2", "Output")).FullName, "App.intunewin");
        File.WriteAllText(lookAlike, "x");
        var s = _store.GetApp("App");
        var vs = s.GetOrAddVersion("2.0");
        vs.DownloadPath = download;
        vs.BundlePath = share;
        vs.IntunewinPath = lookAlike;
        _store.SaveApp(s);

        var report = StateCleanup.ForgetVersion(_cfg, _store, "App", "2.0", keepFiles: false, force: false, _log);
        Assert.Equal("2.0", Assert.Single(report.VersionsForgotten));
        Assert.False(File.Exists(download));
        Assert.True(Directory.Exists(share));
        Assert.True(File.Exists(lookAlike));
        Assert.Equal(new[] { share, lookAlike }, report.PathsKept);
        Assert.DoesNotContain(share, report.PathsRemoved);
        Assert.Equal($"Left in place (outside AlwaysBlue's work folder): {share}, {lookAlike}", report.KeptText);
        Assert.Contains("2 left in place outside the work folder", report.ToString());
    }

    [Fact]
    public void Forgetting_an_app_keeps_a_bundle_on_a_share_and_removes_its_files_under_Work()
    {
        var work = _cfg.Paths.WorkPath;
        var share = Directory.CreateDirectory(Path.Combine(_root, "Share", "App", "1_0")).FullName;
        File.WriteAllText(Path.Combine(share, "Config.json"), "{}");
        var odd = Directory.CreateDirectory(Path.Combine(work, "Custom", "App", "1_1")).FullName;
        Directory.CreateDirectory(Path.Combine(work, "Bundles", "App", "1_0"));
        var s = _store.GetApp("App");
        s.GetOrAddVersion("1.0").BundlePath = share;
        s.GetOrAddVersion("1.1").BundlePath = odd.ToUpperInvariant();   // any case: still under Work
        _store.SaveApp(s);

        var report = StateCleanup.ForgetApp(_cfg, _store, "App", keepFiles: false, force: false, _log);
        Assert.True(report.StateFileRemoved);
        Assert.True(Directory.Exists(share));
        Assert.Equal(share, Assert.Single(report.PathsKept));
        Assert.False(Directory.Exists(odd));
        Assert.False(Directory.Exists(Path.Combine(work, "Bundles", "App")));
        Assert.Contains(_log.Entries, l => l.Message.Contains("Left in place (outside AlwaysBlue's work folder): " + share));
    }

    [Fact]
    public void Inside_the_work_folder_means_a_whole_folder_name_in_any_case()
    {
        var work = Path.Combine(_root, "Work");
        Assert.True(StateCleanup.IsInside(Path.Combine(work, "Bundles", "App"), work));
        Assert.True(StateCleanup.IsInside(Path.Combine(work, "Bundles").ToUpperInvariant(), work + Path.DirectorySeparatorChar));
        Assert.True(StateCleanup.IsInside(Path.Combine(work, "Bundles").Replace('\\', '/'), work));
        Assert.False(StateCleanup.IsInside(work, work));                               // the folder itself
        Assert.False(StateCleanup.IsInside(work + Path.DirectorySeparatorChar, work));
        Assert.False(StateCleanup.IsInside(Path.Combine(_root, "Work2", "Bundles"), work)); // no prefix tricks
        Assert.False(StateCleanup.IsInside(Path.Combine(work, "..", "Share", "App"), work));
        Assert.False(StateCleanup.IsInside(@"\\server\share\Bundles\App", work));
        Assert.False(StateCleanup.IsInside("", work));
    }

    [Fact]
    public void The_history_clears_whole_or_per_app()
    {
        var history = new HistoryStore(_cfg.Paths.StatePath);
        history.Append(new HistoryEntry { App = "A", Outcome = AppOutcome.Succeeded, Sha256 = "abc", Size = 10 });
        history.Append(new HistoryEntry { App = "B", Outcome = AppOutcome.Failed });
        history.Append(new HistoryEntry { App = "a", Outcome = AppOutcome.Stopped });
        Assert.Equal(2, history.Clear("A"));
        var left = Assert.Single(history.Read());
        Assert.Equal("B", left.App);
        Assert.Equal(1, history.Clear());
        Assert.Empty(history.Read());
        Assert.Equal(0, history.Clear());
    }
}
