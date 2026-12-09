// AlwaysBlue.Core: forgetting what AlwaysBlue remembers about an app or one of its versions: the state entry and,
// unless asked to keep them, the download, the bundle and the package on disk. The catalog policy and the
// quarantine stay. The CLI's `forget` and the GUI's "Forget version" / "Forget this app" call it.
// Only files under AlwaysBlue's own work folder (Paths.WorkPath) are ever deleted: a bundle written to a
// technician's share (Packaging.BundleRoot) or any other path the state names is left in place and reported.
using AlwaysBlue.Config;
using AlwaysBlue.Logging;
using AlwaysBlue.Pipeline;
using AlwaysBlue.State;

namespace AlwaysBlue.Services;

/// <summary>What a forget did: the versions dropped from the state, the paths removed, what was left alone and why.</summary>
public sealed class ForgetReport
{
    public List<string> VersionsForgotten { get; } = new();
    public List<string> PathsRemoved { get; } = new();

    /// <summary>Files and folders the state named outside AlwaysBlue's work folder (a bundle on a share): never deleted.</summary>
    public List<string> PathsKept { get; } = new();

    public List<string> Notes { get; } = new();
    public bool StateFileRemoved { get; set; }
    public bool DidAnything => VersionsForgotten.Count > 0 || PathsRemoved.Count > 0 || StateFileRemoved;

    /// <summary>The kept paths in plain words, or null when none.</summary>
    public string? KeptText => PathsKept.Count == 0 ? null : "Left in place (outside AlwaysBlue's work folder): " + string.Join(", ", PathsKept);

    public override string ToString()
    {
        var parts = new List<string>();
        if (VersionsForgotten.Count > 0) parts.Add($"{VersionsForgotten.Count} version{(VersionsForgotten.Count == 1 ? "" : "s")} forgotten ({string.Join(", ", VersionsForgotten)})");
        if (StateFileRemoved) parts.Add("state file removed");
        if (PathsRemoved.Count > 0) parts.Add($"{PathsRemoved.Count} file{(PathsRemoved.Count == 1 ? "" : "s")} or folder{(PathsRemoved.Count == 1 ? "" : "s")} removed");
        if (PathsKept.Count > 0) parts.Add($"{PathsKept.Count} left in place outside the work folder");
        return parts.Count == 0 ? "nothing to forget" : string.Join(", ", parts);
    }
}

public static class StateCleanup
{
    /// <summary>
    /// Forgets one version: its state entry and (unless <paramref name="keepFiles"/>) its download folder, bundle
    /// and package when they are under the work folder (anything outside it stays: <see cref="ForgetReport.PathsKept"/>). A version published to Intune is refused unless <paramref name="force"/>: forgetting it would lose
    /// the app ids `undo-publish` needs. When it was the current version, the newest remaining verified version
    /// becomes current (or none).
    /// </summary>
    public static ForgetReport ForgetVersion(AlwaysBlueConfig cfg, IStateStore store, string app, string version, bool keepFiles, bool force, IAbLog log)
    {
        var report = new ForgetReport();
        var before = store.GetApp(app);
        if (!before.Versions.TryGetValue(version, out var vs))
        {
            report.Notes.Add($"{app}: no version '{version}' in the state{(before.Versions.Count == 0 ? "" : $"; known: {string.Join(", ", before.Versions.Keys)}")}");
            return report;
        }
        if (vs.PublishIds.Count > 0 && !force)
        {
            report.Notes.Add($"{app} {version} is published to Intune ({string.Join(", ", vs.PublishIds.Keys)}): run undo-publish first, or forget it with --force and keep the ids in mind");
            return report;
        }
        store.UpdateApp(app, s =>
        {
            if (!s.Versions.Remove(version)) return s;
            report.VersionsForgotten.Add(version);
            if (string.Equals(s.CurrentVersion, version, StringComparison.OrdinalIgnoreCase))
                s.CurrentVersion = s.Versions.Values.Where(v => v.StageDone(StageNames.Acquire)).OrderByDescending(v => v.DiscoveredUtc).FirstOrDefault()?.Version;
            if (string.Equals(s.LastSeenVersion, version, StringComparison.OrdinalIgnoreCase)) s.LastSeenVersion = s.CurrentVersion;
            return s;
        });
        if (!keepFiles) RemoveVersionFiles(cfg, app, vs, report);
        log.Info($"{app} {version}: forgotten ({report})", "Forget");
        if (report.KeptText is { } kept) log.Info($"{app} {version}: {kept}", "Forget");
        return report;
    }

    /// <summary>
    /// Forgets everything about an app: its state file and (unless <paramref name="keepFiles"/>) its Work folders and
    /// whatever else its versions name under the work folder. The catalog policy stays; paths outside the work folder
    /// stay too (<see cref="ForgetReport.PathsKept"/>).
    /// </summary>
    public static ForgetReport ForgetApp(AlwaysBlueConfig cfg, IStateStore store, string app, bool keepFiles, bool force, IAbLog log)
    {
        var report = new ForgetReport();
        var state = store.GetApp(app);
        var published = state.Versions.Values.Where(v => v.PublishIds.Count > 0).Select(v => v.Version).ToList();
        if (published.Count > 0 && !force)
        {
            report.Notes.Add($"{app}: {string.Join(", ", published)} {(published.Count == 1 ? "is" : "are")} published to Intune: run undo-publish first, or forget with --force and keep the ids in mind");
            return report;
        }
        report.VersionsForgotten.AddRange(state.Versions.Keys);
        report.StateFileRemoved = store.DeleteApp(app);
        if (!keepFiles)
        {
            foreach (var kind in new[] { "Downloads", "Bundles", "Staging", "Output" })
                RemoveOwned(cfg, Path.Combine(cfg.Paths.WorkPath, kind, app), report);
            // A version's files elsewhere under the work folder go too; a bundle on a share stays and is reported.
            foreach (var v in state.Versions.Values)
                RemoveVersionFiles(cfg, app, v, report);
        }
        log.Info($"{app}: forgotten ({report})", "Forget");
        if (report.KeptText is { } kept) log.Info($"{app}: {kept}", "Forget");
        return report;
    }

    private static void RemoveVersionFiles(AlwaysBlueConfig cfg, string app, VersionState vs, ForgetReport report)
    {
        var downloadDir = vs.DownloadPath is not null ? Path.GetDirectoryName(vs.DownloadPath) : Path.Combine(cfg.Paths.WorkPath, "Downloads", app, AcquireStage.SafeSegment(vs.Version));
        if (downloadDir is not null) RemoveOwned(cfg, downloadDir, report);
        if (vs.BundlePath is not null) RemoveOwned(cfg, vs.BundlePath, report);
        if (vs.IntunewinPath is not null) RemoveOwned(cfg, vs.IntunewinPath, report);
    }

    /// <summary>
    /// True when <paramref name="path"/> lies inside <paramref name="root"/> (not the root itself): full paths, any
    /// case, whole folder names only (C:\Data\Work2 is not inside C:\Data\Work). A path that cannot be read is not.
    /// </summary>
    public static bool IsInside(string path, string root)
    {
        string full, top;
        try
        {
            full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            top = Path.GetFullPath(root);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            return false;
        }
        if (!Path.EndsInDirectorySeparator(top)) top += Path.DirectorySeparatorChar;
        return full.Length > top.Length && full.StartsWith(top, StringComparison.OrdinalIgnoreCase);
    }

    // Deletes a path under the work folder; anything outside it is left in place and listed in the report.
    private static void RemoveOwned(AlwaysBlueConfig cfg, string path, ForgetReport report)
    {
        if (IsInside(path, cfg.Paths.WorkPath)) { TryRemove(path, report); return; }
        if ((Directory.Exists(path) || File.Exists(path)) && !report.PathsKept.Contains(path, StringComparer.OrdinalIgnoreCase))
            report.PathsKept.Add(path);
    }

    private static void TryRemove(string path, ForgetReport report)
    {
        try
        {
            if (Directory.Exists(path)) { Directory.Delete(path, recursive: true); report.PathsRemoved.Add(path); }
            else if (File.Exists(path)) { File.Delete(path); report.PathsRemoved.Add(path); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            report.Notes.Add($"{path}: not removed ({ex.Message})");
        }
    }
}
