// AlwaysBlue.Core: keeps the Evergreen apps cache (Apps\ and Manifests\ at
// EVERGREEN_APPS_PATH) current with Evergreen's own Update-Evergreen, which
// downloads the latest release and verifies every file by SHA256. Runs when
// the last sync is older than Scheduling.ProviderSyncEvery, or when the cache
// is empty. A dev clone under <repo>\reference is never touched.
using System.Text.Json;
using AlwaysBlue.Config;
using AlwaysBlue.Logging;
using AlwaysBlue.PowerShell;
using AlwaysBlue.Scheduling;

namespace AlwaysBlue.Services;

public sealed class EvergreenSyncRecord
{
    public DateTimeOffset? LastSyncUtc { get; set; }
    public string? CacheVersion { get; set; }
    public string? LastError { get; set; }
}

public static class EvergreenSync
{
    public static string MarkerPath(AlwaysBlueConfig cfg) => Path.Combine(cfg.Paths.StatePath, "evergreen-sync.json");

    public static EvergreenSyncRecord Read(AlwaysBlueConfig cfg)
    {
        try
        {
            var path = MarkerPath(cfg);
            if (File.Exists(path)) return JsonSerializer.Deserialize<EvergreenSyncRecord>(File.ReadAllText(path)) ?? new EvergreenSyncRecord();
        }
        catch (Exception) { }
        return new EvergreenSyncRecord();
    }

    /// <summary>True when the cache is a git clone under the repository (development): Update-Evergreen would overwrite it.</summary>
    public static bool IsDevClone(AlwaysBlueConfig cfg)
        => cfg.Paths.RepoRoot is not null
           && cfg.Paths.ResolvedEvergreenAppsPath.StartsWith(Path.Combine(cfg.Paths.RepoRoot, "reference"), StringComparison.OrdinalIgnoreCase);

    public static bool IsDue(AlwaysBlueConfig cfg, EvergreenSyncRecord record, DateTimeOffset now)
    {
        var manifests = Path.Combine(cfg.Paths.ResolvedEvergreenAppsPath, "Manifests");
        if (!Directory.Exists(manifests) || !Directory.EnumerateFiles(manifests, "*.json").Any()) return true;
        if (record.LastSyncUtc is null) return true;
        var every = ScheduleEvaluator.TryDuration(cfg.Scheduling.ProviderSyncEvery, out var e) && e > TimeSpan.Zero ? e : TimeSpan.FromDays(7);
        return record.LastSyncUtc.Value + every <= now;
    }

    /// <summary>Syncs when due. Never throws: a failed sync is logged and recorded, and the run uses the cache it has.</summary>
    public static async Task<EvergreenSyncRecord> SyncIfDueAsync(AlwaysBlueConfig cfg, RunspaceHost host, IAbLog log, CancellationToken ct, bool force = false)
    {
        var record = Read(cfg);
        if (IsDevClone(cfg)) return record;   // the development clone is updated with git, not by Update-Evergreen
        if (!force && !IsDue(cfg, record, DateTimeOffset.UtcNow)) return record;

        log.Info($"Evergreen: updating the apps cache at {cfg.Paths.ResolvedEvergreenAppsPath} (last sync {record.LastSyncUtc?.ToString("u") ?? "never"})", "Evergreen");
        try
        {
            var r = await host.InvokeAsync(@"
$ErrorActionPreference = 'Stop'
Update-Evergreen | Out-Null
$v = Join-Path -Path (Get-EvergreenAppsPath) -ChildPath '.evergreen_version'
if (Test-Path -LiteralPath $v) { (Get-Content -LiteralPath $v -Raw).Trim() } else { '' }
", null, new Progress<string>(s => log.Info(s, "Evergreen")), ct).ConfigureAwait(false);
            if (r.HadErrors) throw new InvalidOperationException(r.ErrorText);
            record.CacheVersion = r.Output.LastOrDefault()?.BaseObject?.ToString();
            record.LastSyncUtc = DateTimeOffset.UtcNow;
            record.LastError = null;
            log.Info($"Evergreen: apps cache at release {record.CacheVersion ?? "(unknown)"}", "Evergreen");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            record.LastError = ex.Message;
            log.Warn($"Evergreen: cache update failed, the current cache stays in use: {ex.Message}", "Evergreen");
        }
        try
        {
            Directory.CreateDirectory(cfg.Paths.StatePath);
            State.AtomicFile.WriteAllText(MarkerPath(cfg), JsonSerializer.Serialize(record, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { log.Warn($"Evergreen: sync record not saved: {ex.Message}", "Evergreen"); }
        return record;
    }
}
