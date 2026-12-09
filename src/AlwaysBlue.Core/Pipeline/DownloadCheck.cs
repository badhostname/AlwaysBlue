// AlwaysBlue.Core: before Acquire fetches anything, the download on disk and the state store are checked against
// each other, and whichever side survived repairs the other. The record beside the file
// (<installer>.alwaysblue.json, Write-AlwaysBlueDownloadRecord) is what makes the file side self-describing.
using System.Security.Cryptography;
using System.Text.Json;
using AlwaysBlue.Logging;
using AlwaysBlue.State;

namespace AlwaysBlue.Pipeline;

/// <summary>The record beside a download, as C# reads it to decide (technicians read it with Read-AlwaysBlueDownloadRecord).</summary>
public sealed class DownloadRecord
{
    public string? App { get; set; }
    public string? AlwaysBlueId { get; set; }
    public string? Version { get; set; }
    public string? DotVersion { get; set; }
    public string? SourceVersion { get; set; }
    public string? Source { get; set; }
    public string? SourceApp { get; set; }
    public string? Uri { get; set; }
    public string? Filename { get; set; }
    public string? Sha256 { get; set; }
    public long? Size { get; set; }
    public string? Signer { get; set; }
    public string? SignerThumbprint { get; set; }
    public string? ProductCode { get; set; }
    public DateTimeOffset? VerifiedUtc { get; set; }
    public string? RunId { get; set; }
    public string? Host { get; set; }

    public static string PathFor(string installer) => installer + ".alwaysblue.json";

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    /// <summary>The record beside <paramref name="installer"/>, or null when there is none or it does not parse.</summary>
    public static DownloadRecord? Read(string installer)
    {
        var path = PathFor(installer);
        if (!File.Exists(path)) return null;
        try
        {
            var r = JsonSerializer.Deserialize<DownloadRecord>(File.ReadAllText(path), Json);
            return string.IsNullOrWhiteSpace(r?.Sha256) ? null : r;
        }
        catch (JsonException) { return null; }
    }
}

/// <summary>What Acquire found on disk, and what it must do about it.</summary>
/// <param name="Existing">The file to prove without fetching, or null to fetch.</param>
/// <param name="RecordedSha256">The hash the version had when first proven; the file fetched or kept must match it.</param>
/// <param name="How">Downloaded, Reverified, Reused, Repaired or Rebuilt (VerificationRecord.How).</param>
/// <param name="Note">What was wrong, for the log, or null.</param>
/// <param name="Record">The record the state was rebuilt from (How = Rebuilt), else null.</param>
public sealed record DownloadCheck(string? Existing, string? RecordedSha256, string How, string? Note, DownloadRecord? Record)
{
    public bool FileKept => Existing is not null;
}

public static class DownloadChecker
{
    /// <summary>
    /// Compares the file on disk (the state's path, else the expected one) with the version state:
    /// <list type="bullet">
    /// <item>file and state agree: keep the file (Reused, or Reverified when a stage still wants it proven);</item>
    /// <item>state has a hash, file differs: the file is quarantined and fetched again against the recorded hash (Repaired);</item>
    /// <item>state has a hash, file gone: fetched again against the recorded hash (Repaired);</item>
    /// <item>state has no hash, the record beside the file matches it: the state is rebuilt from the record (Rebuilt);</item>
    /// <item>otherwise a plain download (Downloaded).</item>
    /// </list>
    /// </summary>
    public static async Task<DownloadCheck> CheckAsync(VersionState vs, string expectedPath, string quarantineDir, bool allDone, IAbLog log, string app, CancellationToken ct)
    {
        var file = vs.DownloadPath is not null && File.Exists(vs.DownloadPath) ? vs.DownloadPath
                 : File.Exists(expectedPath) ? expectedPath : null;
        var recorded = string.IsNullOrWhiteSpace(vs.Sha256) ? null : vs.Sha256.Trim().ToLowerInvariant();

        if (file is null)
        {
            // Nothing was ever acquired (no download path recorded): a first download, even when the state already
            // holds the feed's hash (Discover copies it). "Verified download is gone" is for a file a run proved.
            if (recorded is null || vs.DownloadPath is null) return new DownloadCheck(null, null, "Downloaded", null, null);
            var note = $"{app} {vs.Version}: the verified download is gone ({vs.DownloadPath ?? expectedPath}); fetching it again, it must match the recorded hash";
            log.Warn(note, StageNames.Acquire);
            return new DownloadCheck(null, recorded, "Repaired", note, null);
        }

        var hash = await Sha256Async(file, ct).ConfigureAwait(false);
        if (recorded is not null)
        {
            if (string.Equals(hash, recorded, StringComparison.OrdinalIgnoreCase))
                return new DownloadCheck(file, recorded, allDone ? "Reused" : "Reverified", null, null);
            var moved = Quarantine(file, quarantineDir);
            var note = $"{app} {vs.Version}: {Path.GetFileName(file)} no longer matches the hash recorded when it was verified ({hash} now, {recorded} recorded); moved to {moved} and fetching it again";
            log.Warn(note, StageNames.Acquire);
            return new DownloadCheck(null, recorded, "Repaired", note, null);
        }

        var record = DownloadRecord.Read(file);
        if (record is not null && string.Equals(record.Sha256!.Trim(), hash, StringComparison.OrdinalIgnoreCase))
        {
            var note = $"{app} {vs.Version}: the state had no record of this download; rebuilt from the record beside {Path.GetFileName(file)} (verified {record.VerifiedUtc:yyyy-MM-dd HH:mm} UTC on {record.Host})";
            log.Info(note, StageNames.Acquire);
            Rebuild(vs, record);
            return new DownloadCheck(file, hash, "Rebuilt", note, record);
        }
        if (record is not null)
        {
            var note = $"{app} {vs.Version}: the record beside {Path.GetFileName(file)} does not match the file; fetching it again";
            log.Warn(note, StageNames.Acquire);
            return new DownloadCheck(null, null, "Downloaded", note, null);
        }
        return new DownloadCheck(null, null, "Downloaded", null, null);
    }

    /// <summary>The state fields the record carries (the proof itself comes from Test-AlwaysBlueDownload afterwards).</summary>
    internal static void Rebuild(VersionState vs, DownloadRecord record)
    {
        vs.Sha256 = record.Sha256!.Trim().ToLowerInvariant();
        vs.Size ??= record.Size;
        vs.Signer ??= record.Signer;
        vs.SignerThumbprint ??= record.SignerThumbprint;
        vs.ProductCode ??= record.ProductCode;
        vs.DotVersion ??= record.DotVersion;
        vs.SourceVersion ??= record.SourceVersion;
        vs.Uri ??= record.Uri;
        vs.Filename ??= record.Filename;
        if (record.VerifiedUtc is { } verified && verified < vs.DiscoveredUtc) vs.DiscoveredUtc = verified;
    }

    /// <summary>Moves a file that no longer matches its record into the quarantine folder (its record goes with it). Returns the new path.</summary>
    internal static string Quarantine(string file, string quarantineDir)
    {
        Directory.CreateDirectory(quarantineDir);
        var dest = Path.Combine(quarantineDir, Path.GetFileName(file));
        File.Move(file, dest, overwrite: true);
        var record = DownloadRecord.PathFor(file);
        if (File.Exists(record)) File.Move(record, DownloadRecord.PathFor(dest), overwrite: true);
        return dest;
    }

    internal static async Task<string> Sha256Async(string path, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
        return Convert.ToHexString(await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false)).ToLowerInvariant();
    }
}
