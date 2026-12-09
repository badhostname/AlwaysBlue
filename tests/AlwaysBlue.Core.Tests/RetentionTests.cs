// Retention keeps the current version and the newest few, and removes the
// rest; nothing it does can fail a run.
using System.Text.Json;
using AlwaysBlue.Config;
using AlwaysBlue.Logging;
using AlwaysBlue.Services;
using AlwaysBlue.State;
using Xunit;

namespace AlwaysBlue.Tests;

public sealed class RetentionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ab-ret-" + Guid.NewGuid().ToString("N"));
    private readonly AlwaysBlueConfig _cfg;
    private readonly JsonStateStore _store;
    private static readonly IAbLog Log = new ConsoleLog(LogLevel.Warn);

    public RetentionTests()
    {
        Directory.CreateDirectory(_root);
        var cfgPath = Path.Combine(_root, "alwaysblue.json");
        File.WriteAllText(cfgPath, JsonSerializer.Serialize(new { Paths = new { DataRoot = _root, CatalogPath = Path.Combine(_root, "catalog"), EvergreenAppsPath = Path.Combine(_root, "evergreen") }, Retention = new { KeepVersions = 2, QuarantineDays = 30 }, Logging = new { RetentionDays = 7 } }));
        _cfg = AlwaysBlueConfig.Load(cfgPath);
        _store = new JsonStateStore(_cfg.Paths.StatePath);
    }

    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch (IOException) { } }

    private string Folder(string kind, string app, string version, DateTime written)
    {
        var dir = Path.Combine(_cfg.Paths.WorkPath, kind, app, version);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "file.bin"), new string('x', 100));
        Directory.SetLastWriteTimeUtc(dir, written);
        return dir;
    }

    [Fact]
    public void Keeps_the_current_version_and_the_newest_ones_and_updates_state()
    {
        var now = DateTime.UtcNow;
        var state = _store.GetApp("App");
        state.CurrentVersion = "3.0";
        foreach (var (v, age) in new[] { ("1.0", 40), ("2.0", 30), ("3.0", 20), ("4.0", 10), ("5.0", 1) })
        {
            var dir = Folder("Downloads", "App", v, now.AddDays(-age));
            var vs = state.GetOrAddVersion(v);
            vs.DiscoveredUtc = now.AddDays(-age);
            vs.DownloadPath = Path.Combine(dir, "file.bin");
        }
        _store.SaveApp(state);

        var report = Retention.Apply(_cfg, _store, Log, now);

        var left = Directory.GetDirectories(Path.Combine(_cfg.Paths.WorkPath, "Downloads", "App")).Select(Path.GetFileName).OrderBy(x => x).ToArray();
        // KeepVersions = 2: the current version (3.0) plus the newest (5.0). 4.0 is newer than 3.0 but the budget is used.
        Assert.Equal(new[] { "3.0", "5.0" }, left);
        Assert.Equal(3, report.VersionsRemoved);
        var saved = _store.GetApp("App");
        Assert.Null(saved.Versions["1.0"].DownloadPath);
        Assert.NotNull(saved.Versions["3.0"].DownloadPath);
        Assert.NotNull(saved.Versions["5.0"].DownloadPath);
    }

    [Fact]
    public void A_removed_package_is_forgotten_in_the_saved_state()
    {
        var now = DateTime.UtcNow;
        var output = Directory.CreateDirectory(Path.Combine(_cfg.Paths.WorkPath, "Output", "App")).FullName;
        var state = _store.GetApp("App");
        state.CurrentVersion = "3.0";
        foreach (var (v, age) in new[] { ("1.0", 30), ("2.0", 20), ("3.0", 10) })
        {
            var file = Path.Combine(output, $"App_{v}.intunewin");
            File.WriteAllText(file, "x");
            File.SetLastWriteTimeUtc(file, now.AddDays(-age));
            state.GetOrAddVersion(v).IntunewinPath = file;
        }
        _store.SaveApp(state);

        Retention.Apply(_cfg, _store, Log, now);

        // Read back from disk: the package trim used to clear the path in memory only.
        var saved = new JsonStateStore(_cfg.Paths.StatePath).GetApp("App");
        Assert.Null(saved.Versions["1.0"].IntunewinPath);
        Assert.NotNull(saved.Versions["2.0"].IntunewinPath);
        Assert.NotNull(saved.Versions["3.0"].IntunewinPath);
    }

    [Fact]
    public void A_version_with_a_failed_stage_is_kept_for_the_resume()
    {
        var now = DateTime.UtcNow;
        var state = _store.GetApp("App");
        state.CurrentVersion = "9.0";
        foreach (var (v, age) in new[] { ("7.0", 30), ("8.0", 20), ("9.0", 10) })
        {
            Folder("Bundles", "App", v.Replace('.', '_'), now.AddDays(-age));
            var vs = state.GetOrAddVersion(v);
            vs.DotVersion = v;
            vs.DiscoveredUtc = now.AddDays(-age);
        }
        state.Versions["7.0"].Stages["Package"] = new StageRecord { Status = StageStatus.Failed };
        _store.SaveApp(state);
        _cfg.Retention.KeepVersions = 1;

        Retention.Apply(_cfg, _store, Log, now);

        var left = Directory.GetDirectories(Path.Combine(_cfg.Paths.WorkPath, "Bundles", "App")).Select(Path.GetFileName).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { "7_0", "9_0" }, left);
    }

    [Fact]
    public void Quarantine_logs_and_runs_age_out_but_the_live_log_stays()
    {
        var now = DateTime.UtcNow;
        var oldQ = Path.Combine(_store.QuarantinePath, "App", "1.0"); Directory.CreateDirectory(oldQ); File.WriteAllText(Path.Combine(oldQ, "x.msi"), "x");
        Directory.SetLastWriteTimeUtc(Path.Combine(_store.QuarantinePath, "App"), now.AddDays(-40));
        var newQ = Path.Combine(_store.QuarantinePath, "Other"); Directory.CreateDirectory(newQ);
        Directory.CreateDirectory(_cfg.Paths.LogsPath);
        var oldLog = Path.Combine(_cfg.Paths.LogsPath, "run-old.log"); File.WriteAllText(oldLog, "x"); File.SetLastWriteTimeUtc(oldLog, now.AddDays(-10));
        var live = Path.Combine(_cfg.Paths.LogsPath, "AlwaysBlue.log"); File.WriteAllText(live, "x"); File.SetLastWriteTimeUtc(live, now.AddDays(-10));
        var runs = Path.Combine(_store.Root, "runs"); Directory.CreateDirectory(runs);
        var oldRun = Path.Combine(runs, "old.json"); File.WriteAllText(oldRun, "{}"); File.SetLastWriteTimeUtc(oldRun, now.AddDays(-10));

        var report = Retention.Apply(_cfg, _store, Log, now);

        Assert.False(Directory.Exists(Path.Combine(_store.QuarantinePath, "App")));
        Assert.True(Directory.Exists(newQ));
        Assert.False(File.Exists(oldLog));
        Assert.True(File.Exists(live));
        Assert.False(File.Exists(oldRun));
        Assert.Equal(1, report.QuarantineRemoved);
        Assert.Equal(1, report.LogsRemoved);
        Assert.Equal(1, report.RunsRemoved);
    }

    [Fact]
    public void Evergreen_sync_is_due_when_the_cache_is_empty_or_old()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.True(EvergreenSync.IsDue(_cfg, new EvergreenSyncRecord { LastSyncUtc = now }, now)); // no manifests at all
        var manifests = Path.Combine(_cfg.Paths.ResolvedEvergreenAppsPath, "Manifests");
        Directory.CreateDirectory(manifests);
        File.WriteAllText(Path.Combine(manifests, "App.json"), "{}");
        Assert.True(EvergreenSync.IsDue(_cfg, new EvergreenSyncRecord(), now));
        Assert.False(EvergreenSync.IsDue(_cfg, new EvergreenSyncRecord { LastSyncUtc = now.AddDays(-1) }, now));
        Assert.True(EvergreenSync.IsDue(_cfg, new EvergreenSyncRecord { LastSyncUtc = now.AddDays(-8) }, now));
    }
}
