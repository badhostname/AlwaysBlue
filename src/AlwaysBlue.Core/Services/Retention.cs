// AlwaysBlue.Core: what the work folders keep. Runs after a run, never
// during one. Per app it keeps the current version plus the newest
// Retention.KeepVersions of downloads, bundles and packages; quarantined
// downloads go after Retention.QuarantineDays, log files and run records
// after Logging.RetentionDays. Nothing here can fail a run: every removal
// is its own try, and a failure is a note in the report.
using AlwaysBlue.Config;
using AlwaysBlue.Logging;
using AlwaysBlue.State;

namespace AlwaysBlue.Services;

public sealed class RetentionReport
{
    public int VersionsRemoved { get; set; }
    public int QuarantineRemoved { get; set; }
    public int LogsRemoved { get; set; }
    public int RunsRemoved { get; set; }
    public int StagingRemoved { get; set; }
    public long BytesFreed { get; set; }
    public List<string> Notes { get; } = new();

    public bool DidAnything => VersionsRemoved + QuarantineRemoved + LogsRemoved + RunsRemoved + StagingRemoved > 0;

    public override string ToString()
        => $"{VersionsRemoved} old version folder(s), {QuarantineRemoved} quarantined, {StagingRemoved} staging, {LogsRemoved} log file(s), {RunsRemoved} run record(s) removed; {BytesFreed / 1_048_576.0:F1} MB freed";
}

public static class Retention
{
    /// <summary>Applies the retention rules under the data root. Safe to call after every run.</summary>
    public static RetentionReport Apply(AlwaysBlueConfig cfg, IStateStore store, IAbLog log, DateTimeOffset? now = null)
    {
        var report = new RetentionReport();
        var at = now ?? DateTimeOffset.UtcNow;
        var p = cfg.Paths;
        var keep = Math.Max(1, cfg.Retention.KeepVersions);

        var states = new Dictionary<string, AppState>(StringComparer.OrdinalIgnoreCase);
        try { foreach (var s in store.ListApps()) states[s.Name] = s; }
        catch (Exception ex) { report.Notes.Add($"could not list app state: {ex.Message}"); }

        foreach (var kind in new[] { "Downloads", "Bundles" })
            TrimVersionFolders(Path.Combine(p.WorkPath, kind), kind, keep, states, store, report);
        TrimPackages(Path.Combine(p.WorkPath, "Output"), keep, states, store, report);
        RemoveOlderThan(Path.Combine(p.WorkPath, "Staging"), TimeSpan.FromDays(1), at, report, n => report.StagingRemoved += n, directories: true);
        RemoveOlderThan(store.QuarantinePath, TimeSpan.FromDays(Math.Max(1, cfg.Retention.QuarantineDays)), at, report, n => report.QuarantineRemoved += n, directories: true);

        var logDays = TimeSpan.FromDays(Math.Max(1, cfg.Logging.RetentionDays));
        // Logs\AlwaysBlue.log is the live file; Logs\<RunId>\ folders and loose files age out.
        RemoveOlderThan(p.LogsPath, logDays, at, report, n => report.LogsRemoved += n, directories: false, keepName: "AlwaysBlue.log");
        RemoveOlderThan(p.LogsPath, logDays, at, report, n => report.LogsRemoved += n, directories: true);
        RemoveOlderThan(Path.Combine(store.Root, "runs"), logDays, at, report, n => report.RunsRemoved += n, directories: false);

        if (report.DidAnything) log.Info($"Retention: {report}", "Retention");
        foreach (var n in report.Notes) log.Warn($"Retention: {n}", "Retention");
        return report;
    }

    /// <summary>
    /// The version folders to keep for one app: the current version, every version with an unfinished
    /// stage this run may still need, then the newest by discovery time until KeepVersions is reached.
    /// Folders the state does not know (hand-made, or an older naming) are ordered by write time.
    /// </summary>
    internal static HashSet<string> FoldersToKeep(IEnumerable<string> folderNames, AppState? state, int keep)
    {
        var names = folderNames.ToList();
        var keepSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (state is null) { foreach (var n in names.Take(keep)) keepSet.Add(n); return keepSet; }

        string? FolderOf(VersionState v) => names.FirstOrDefault(n =>
            string.Equals(n, v.Version, StringComparison.OrdinalIgnoreCase)
            || string.Equals(n, AlwaysBlue.Pipeline.PrepareStage.WrappVersion(v.DotVersion ?? v.Version), StringComparison.OrdinalIgnoreCase)
            || string.Equals(n, AlwaysBlue.Pipeline.AcquireStage.SafeSegment(v.Version), StringComparison.OrdinalIgnoreCase));

        var known = state.Versions.Values.Select(v => (Folder: FolderOf(v), Version: v)).Where(x => x.Folder is not null).ToList();
        if (state.CurrentVersion is not null)
            foreach (var x in known.Where(x => string.Equals(x.Version.Version, state.CurrentVersion, StringComparison.OrdinalIgnoreCase)))
                keepSet.Add(x.Folder!);
        foreach (var x in known.Where(x => x.Version.Stages.Values.Any(s => s.Status == StageStatus.Pending || s.Status == StageStatus.Failed)))
            keepSet.Add(x.Folder!);
        foreach (var x in known.OrderByDescending(x => x.Version.DiscoveredUtc))
        {
            if (keepSet.Count >= keep) break;
            keepSet.Add(x.Folder!);
        }
        // Unknown folders are already ordered newest first by the caller.
        foreach (var n in names.Where(n => known.All(k => !string.Equals(k.Folder, n, StringComparison.OrdinalIgnoreCase))))
        {
            if (keepSet.Count >= keep) break;
            keepSet.Add(n);
        }
        return keepSet;
    }

    private static void TrimVersionFolders(string root, string kind, int keep, Dictionary<string, AppState> states, IStateStore store, RetentionReport report)
    {
        if (!Directory.Exists(root)) return;
        foreach (var appDir in Directory.EnumerateDirectories(root))
        {
            var app = Path.GetFileName(appDir);
            states.TryGetValue(app, out var state);
            var folders = new DirectoryInfo(appDir).EnumerateDirectories().OrderByDescending(d => d.LastWriteTimeUtc).ToList();
            if (folders.Count <= keep && state is null) continue;
            var keepSet = FoldersToKeep(folders.Select(f => f.Name), state, keep);
            var changed = false;
            foreach (var f in folders.Where(f => !keepSet.Contains(f.Name)))
            {
                if (!TryRemove(f.FullName, report)) continue;
                report.VersionsRemoved++;
                if (state is null) continue;
                // The state stays honest: a removed path is no longer offered to resume or "files".
                foreach (var v in state.Versions.Values)
                {
                    if (kind == "Downloads" && v.DownloadPath is not null && v.DownloadPath.StartsWith(f.FullName, StringComparison.OrdinalIgnoreCase)) { v.DownloadPath = null; changed = true; }
                    if (kind == "Bundles" && v.BundlePath is not null && string.Equals(Path.GetFullPath(v.BundlePath).TrimEnd('\\'), f.FullName, StringComparison.OrdinalIgnoreCase)) { v.BundlePath = null; changed = true; }
                }
            }
            if (changed) { try { store.SaveApp(state!); } catch (Exception ex) { report.Notes.Add($"{app}: state not saved: {ex.Message}"); } }
        }
    }

    private static void TrimPackages(string root, int keep, Dictionary<string, AppState> states, IStateStore store, RetentionReport report)
    {
        if (!Directory.Exists(root)) return;
        foreach (var appDir in Directory.EnumerateDirectories(root))
        {
            var app = Path.GetFileName(appDir);
            states.TryGetValue(app, out var state);
            var files = new DirectoryInfo(appDir).EnumerateFiles("*.intunewin").OrderByDescending(f => f.LastWriteTimeUtc).ToList();
            var current = state?.CurrentVersion is null ? null
                : state.Versions.TryGetValue(state.CurrentVersion, out var cv) ? cv.IntunewinPath : null;
            var kept = 0;
            var changed = false;
            foreach (var f in files)
            {
                var isCurrent = current is not null && string.Equals(Path.GetFullPath(current), f.FullName, StringComparison.OrdinalIgnoreCase);
                if (isCurrent || kept < keep) { kept++; continue; }
                if (!TryRemove(f.FullName, report)) continue;
                report.VersionsRemoved++;
                if (state is not null)
                    foreach (var v in state.Versions.Values.Where(v => v.IntunewinPath is not null && string.Equals(Path.GetFullPath(v.IntunewinPath), f.FullName, StringComparison.OrdinalIgnoreCase)))
                    { v.IntunewinPath = null; changed = true; }
            }
            // Saved, as the download and bundle trims do: otherwise the state kept pointing at the removed package.
            if (changed) { try { store.SaveApp(state!); } catch (Exception ex) { report.Notes.Add($"{app}: state not saved: {ex.Message}"); } }
        }
    }

    private static void RemoveOlderThan(string root, TimeSpan age, DateTimeOffset now, RetentionReport report, Action<int> count, bool directories, string? keepName = null)
    {
        if (!Directory.Exists(root)) return;
        var cutoff = now - age;
        var items = directories
            ? new DirectoryInfo(root).EnumerateDirectories().Cast<FileSystemInfo>()
            : new DirectoryInfo(root).EnumerateFiles().Cast<FileSystemInfo>();
        var removed = 0;
        foreach (var item in items.ToList())
        {
            if (keepName is not null && string.Equals(item.Name, keepName, StringComparison.OrdinalIgnoreCase)) continue;
            if (item.LastWriteTimeUtc >= cutoff.UtcDateTime) continue;
            if (TryRemove(item.FullName, report)) removed++;
        }
        count(removed);
    }

    private static bool TryRemove(string path, RetentionReport report)
    {
        try
        {
            if (Directory.Exists(path))
            {
                var size = new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
                Directory.Delete(path, recursive: true);
                report.BytesFreed += size;
            }
            else if (File.Exists(path))
            {
                var size = new FileInfo(path).Length;
                File.Delete(path);
                report.BytesFreed += size;
            }
            return true;
        }
        catch (Exception ex)
        {
            report.Notes.Add($"could not remove {path}: {ex.Message}");
            return false;
        }
    }
}
