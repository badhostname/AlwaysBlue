// AlwaysBlue.Core: Acquire stage adapter: the source's save command (Save-AlwaysBlueApp for every source: it
// reuses a file whose hash is the published one, downloads to a .part file and moves it into place, and reports
// "Downloading x: a of b MB (n%)"), then Test-AlwaysBlueDownload.
using System.Management.Automation;
using System.Security.Cryptography;
using System.Text.Json;
using AlwaysBlue.Catalog;
using AlwaysBlue.PowerShell;
using AlwaysBlue.Scheduling;
using AlwaysBlue.Sources;
using AlwaysBlue.State;

namespace AlwaysBlue.Pipeline;

public sealed class AcquireStage : IStage
{
    private readonly RunspaceHost _host;
    private readonly IStateStore _store;
    public string Name => StageNames.Acquire;

    public AcquireStage(RunspaceHost host, IStateStore store)
    {
        _host = host;
        _store = store;
    }

    public async Task<StageOutcome> ExecuteAsync(AppRunContext ctx, IProgress<StageEvent> progress, CancellationToken ct)
    {
        var e = ctx.Entry;
        var c = ctx.Candidate ?? throw new InvalidOperationException("Acquire needs a candidate from Discover");
        var vs = ctx.VersionState!;
        // Paused means "watch only": the new version is recorded, nothing is downloaded until the app is resumed.
        if (e.Schedule.Paused && !ctx.Options.Force)
            return StageOutcome.Skip($"App is paused: {c.Version} found, not downloaded") with { StopsPipeline = true };
        // A Store app has no installer to fetch: Intune installs it from the Store (Publish adds it).
        if (!SourceKinds.Downloads(e.Source.Provider))
            return StageOutcome.Skip($"{SourceKinds.For(e.Source.Provider).DisplayName} app: Intune installs it from the Store, nothing to download");
        // A download's speed is dropped when no new line arrives for 2 seconds (a stalled download), as UniGetUI does.
        using var staleRate = new StaleRateTimer(RateExpiresAfter, s => progress.Report(new StageEvent(e.Name, Name, StageKind.Progress, s)));
        IProgress<string> status = new Progress<string>(s =>
        {
            staleRate.Seen(s);
            progress.Report(new StageEvent(e.Name, Name, StageKind.Progress, s));
            if (DownloadPercent(s) is { } percent) ctx.Job.SetProgress(percent);
        });
        var targetDir = Path.Combine(ctx.DownloadsPath, SafeSegment(c.Version));
        var quarantineDir = Path.Combine(_store.QuarantinePath, e.Name, SafeSegment(c.Version));

        // The file on disk and the state store are checked against each other first: a file that went missing or
        // changed is fetched again against the recorded hash; a state that was lost is rebuilt from the record
        // beside the file. A file verified in an earlier run is kept; --force re-verifies it, never re-fetches it.
        var check = await DownloadChecker.CheckAsync(vs, Path.Combine(targetDir, c.EffectiveFilename), quarantineDir,
            allDone: !ctx.Options.Force && vs.StageDone(Name), ctx.Log, e.Name, ct).ConfigureAwait(false);
        if (check.Note is not null) ctx.Job.SetStatus(check.Note);
        var recordArgs = RecordArguments(ctx, c, vs);
        if (check.How == "Reused")
        {
            ctx.Artifact = new DownloadArtifact { Path = check.Existing!, Sha256 = vs.Sha256!, Size = new FileInfo(check.Existing!).Length, Signer = vs.Signer, SignerThumbprint = vs.SignerThumbprint, ProductCode = vs.ProductCode };
            ctx.State.CurrentVersion = c.Version;
            // The record beside the file is the file's own description: written when an older run left none.
            if (!File.Exists(DownloadRecord.PathFor(check.Existing!)))
            {
                var w = await _host.InvokeAsync("param($Args) $ErrorActionPreference = 'Stop'; Write-AlwaysBlueDownloadRecord @Args",
                    new Dictionary<string, object?> { ["Args"] = WithProof(recordArgs, vs.Sha256!, ctx.Artifact.Size, vs.Signer, vs.SignerThumbprint, vs.ProductCode) }, null, ct).ConfigureAwait(false);
                if (w.HadErrors) ctx.Log.Warn($"{e.Name}: download record not written: {w.ErrorText}", Name);
            }
            return StageOutcome.Skip($"Already acquired and verified: {check.Existing}");
        }
        if (check.FileKept) ctx.Log.Info($"{e.Name}: proving the download on disk again, {check.Existing}", Name);
        else if (FreeSpaceShortfall(targetDir, c.Size ?? 0, ctx.Config.Retention.MinFreeSpaceGB) is { } shortfall)
            throw new AlwaysBlueException(ErrorClass.Transient, ErrorCodes.TransientDiskSpace,
                $"Not enough free space on {Path.GetPathRoot(targetDir)} for {c.EffectiveFilename}: {shortfall:N0} bytes short of the {ctx.Config.Retention.MinFreeSpaceGB} GB Retention.MinFreeSpaceGB keeps free; free some space (or lower Retention.KeepVersions) and the next check downloads it");

        var save = SourceKinds.For(e.Source.Provider).SaveCommand;
        var i = e.Integrity;
        var script = $@"
param($Uri, $Version, $Filename, $Sha256, $Path, $Existing, $ExpectedSize, $Sha256Policy, $KnownSha256, $RecordedSha256, $Authenticode, $SignerSubjects, $SignerThumbprints, $Scan, $Quarantine, $RecordArgs, $InstallerVersion, $ChecksJson, $CatalogDir, $StagingPath, $DotVersion, $Scheme, $Pattern, $Policy, $Max, $Ignore, $Current)
$ErrorActionPreference = 'Stop'
$file = $Existing
if (-not $file) {{
    $o = [PSCustomObject]@{{ Version = $Version; URI = $Uri }}
    if ($Filename) {{ $o | Add-Member -MemberType NoteProperty -Name Filename -Value $Filename }}
    # No Sha256 on the object: Save-AlwaysBlueApp would delete a mismatch. Test-AlwaysBlueDownload checks it and quarantines.
    $sp = @{{ CustomPath = $Path; Force = $true }}
    if ($Sha256) {{ $sp['SkipIfSha256'] = $Sha256 }} elseif ($RecordedSha256) {{ $sp['SkipIfSha256'] = $RecordedSha256 }}
    $saved = $o | {save} @sp
    if ($null -eq $saved) {{ throw '[AB1001] Download returned nothing' }}
    $file = ($saved | Select-Object -First 1).FullName
}}
$p = @{{ Path = $file; Sha256Policy = $Sha256Policy; Authenticode = $Authenticode; QuarantinePath = $Quarantine; ExpectedVersion = $Version; InstallerVersion = $InstallerVersion }}
if ($Sha256) {{ $p['ExpectedSha256'] = $Sha256 }}
if ($ExpectedSize -gt 0) {{ $p['ExpectedSize'] = [long]$ExpectedSize }}
if ($KnownSha256) {{ $p['KnownSha256'] = $KnownSha256 }}
if ($RecordedSha256) {{ $p['RecordedSha256'] = $RecordedSha256 }}
if ($SignerSubjects) {{ $p['SignerSubjects'] = $SignerSubjects }}
if ($SignerThumbprints) {{ $p['SignerThumbprints'] = $SignerThumbprints }}
if ($Scan) {{ $p['ScanWithDefender'] = $true }}
$t = Test-AlwaysBlueDownload @p
# The policy's own checks (Integrity.Checks): a version inside the download, an inner file's hash or signature, a script.
$adopted = $null; $verdict = $null; $reason = $null; $dot = $null
if ($ChecksJson) {{
    $checks = @(ConvertFrom-Json -InputObject $ChecksJson)
    $cx = @{{ Name = $RecordArgs['App']; Source = $RecordArgs['Source']; CatalogDir = $CatalogDir; Sha256 = $t.Sha256; Size = $t.Size; Signer = $t.Signer; ProductCode = $t.ProductCode; ProductVersion = $t.ProductVersion; InstallerVersion = $t.InstallerVersion }}
    $kp = @{{ Path = $t.Path; Checks = $checks; Version = $Version; Scheme = $Scheme; StagingPath = $StagingPath; QuarantinePath = $Quarantine; Context = $cx }}
    if ($DotVersion) {{ $kp['DotVersion'] = $DotVersion }}
    if ($Pattern) {{ $kp['Pattern'] = $Pattern }}
    $k = Test-AlwaysBlueDownloadCheck @kp
    if ($k.AdoptedVersion) {{
        # The version inside is the version of record: is it new, the current one again, or older?
        $adopted = $k.AdoptedVersion
        $pp = @{{ Candidate = $adopted; Scheme = $Scheme; Policy = $Policy }}
        if ($Current) {{ $pp['Current'] = $Current }}
        if ($Pattern) {{ $pp['Pattern'] = $Pattern }}
        if ($Max) {{ $pp['Max'] = $Max }}
        if ($Ignore) {{ $pp['Ignore'] = $Ignore }}
        $pol = Test-AlwaysBlueVersionPolicy @pp
        $verdict = $pol.Verdict; $reason = $pol.Reason; $dot = $pol.CandidateDotVersion
        if ($verdict -eq 'Take') {{
            # The download moves to the folder named after the real version; the feed's name goes.
            $newDir = Join-Path -Path (Split-Path -Path $Path -Parent) -ChildPath ($adopted -replace '[\\/:*?""<>|]', '_')
            if (Test-Path -LiteralPath $newDir) {{ Remove-Item -LiteralPath $newDir -Recurse -Force }}
            Move-Item -LiteralPath $Path -Destination $newDir -Force
            $t.Path = Join-Path -Path $newDir -ChildPath ([System.IO.Path]::GetFileName($t.Path))
            $RecordArgs['SourceVersion'] = $Version
            $RecordArgs['Version'] = $adopted
            if ($dot) {{ $RecordArgs['DotVersion'] = $dot }}
        }}
    }}
}}
# The record beside the file: what it is and how it was proven, so the folder describes itself without the state store.
$r = @{{ Path = $t.Path; Sha256 = $t.Sha256; Size = [long]$t.Size }}
if ($t.Signer) {{ $r['Signer'] = $t.Signer }}
if ($t.SignerThumbprint) {{ $r['SignerThumbprint'] = $t.SignerThumbprint }}
if ($t.ProductCode) {{ $r['ProductCode'] = $t.ProductCode }}
foreach ($k2 in $RecordArgs.Keys) {{ $r[$k2] = $RecordArgs[$k2] }}
$null = Write-AlwaysBlueDownloadRecord @r
$t | Add-Member -MemberType NoteProperty -Name AdoptedVersion -Value $adopted -Force
$t | Add-Member -MemberType NoteProperty -Name AdoptVerdict -Value $verdict -Force
$t | Add-Member -MemberType NoteProperty -Name AdoptReason -Value $reason -Force
$t | Add-Member -MemberType NoteProperty -Name AdoptDotVersion -Value $dot -Force
$t
";
        var parameters = new Dictionary<string, object?>
        {
            ["Uri"] = c.Uri,
            ["Version"] = c.Version,
            ["Filename"] = c.Filename,
            ["Sha256"] = c.Sha256,
            ["Path"] = targetDir,
            ["Existing"] = check.Existing,
            ["ExpectedSize"] = c.Size ?? 0,
            ["Sha256Policy"] = i.Sha256.ToString(),
            ["InstallerVersion"] = i.InstallerVersion.ToString(),
            ["KnownSha256"] = i.KnownSha256,
            ["RecordedSha256"] = check.RecordedSha256,
            ["RecordArgs"] = recordArgs,
            ["Authenticode"] = i.Authenticode.ToString(),
            ["SignerSubjects"] = i.SignerSubjects.Count > 0 ? i.SignerSubjects.ToArray() : null,
            ["SignerThumbprints"] = i.SignerThumbprints.Count > 0 ? i.SignerThumbprints.ToArray() : null,
            ["Scan"] = i.ScanWithDefender,
            ["Quarantine"] = quarantineDir,
            ["ChecksJson"] = i.Checks.Count > 0 ? PsErrors.Json(i.Checks) : null,
            ["CatalogDir"] = ctx.Config.Paths.ResolvedCatalogPath,
            ["StagingPath"] = ctx.StagingPath,
            ["DotVersion"] = vs.DotVersion,
            ["Scheme"] = e.Version.Scheme.ToString(),
            ["Pattern"] = e.Version.Pattern,
            ["Policy"] = e.Version.Policy.ToString(),
            ["Max"] = e.Version.Max,
            ["Ignore"] = e.Version.Ignore.Concat(ctx.SkippedVersions).ToArray() is { Length: > 0 } ignore ? ignore : null,
            ["Current"] = ctx.State.CurrentVersion,
        };
        Directory.CreateDirectory(targetDir);
        status.Report(check.FileKept ? $"Verifying {c.EffectiveFilename}" : $"Downloading {c.EffectiveFilename}");
        var r = await _host.InvokeAsync(script, parameters, status, ct).ConfigureAwait(false);
        foreach (var w in r.Warnings) ctx.Log.Warn($"{e.Name}: {w}", Name);
        if (r.HadErrors)
        {
            var ex = PsErrors.ToException(r, ErrorCodes.TransientHttp, $"Download of {c.Uri}");
            if (ex.Class == ErrorClass.Integrity)
            {
                ctx.Log.Error($"{e.Name} {c.Version}: {ex.Message}", Name);
                vs.Stages[Name] = new StageRecord { Status = StageStatus.Failed, CompletedUtc = DateTimeOffset.UtcNow, ErrorCode = ex.Code, Error = ex.Message };
            }
            throw ex;
        }
        var o = r.Output.LastOrDefault(x => x.Str("Status") is not null)
                ?? throw new AlwaysBlueException(ErrorClass.Transient, ErrorCodes.TransientHttp, "Test-AlwaysBlueDownload returned no result");
        var path = o.Str("Path") ?? throw new AlwaysBlueException(ErrorClass.Transient, ErrorCodes.TransientHttp, "No file path in the download result");

        // A check read the real version inside the download (OnMismatch Adopt): it is the version of record from here on.
        var adopted = o.Str("AdoptedVersion");
        if (adopted is not null && !string.Equals(adopted, c.Version, StringComparison.OrdinalIgnoreCase))
        {
            var verdict = o.Str("AdoptVerdict") ?? "Take";
            var reason = o.Str("AdoptReason") ?? "";
            var feed = c.Version;
            if (verdict != "Take")
            {
                // The download is the current version again (or older): the feed's name is remembered on the version it stands
                // for, so the next check says "Same" without downloading, and this copy goes.
                ctx.State.Versions.Remove(feed);
                if (verdict == "Same" && ctx.State.CurrentVersion is { } current && ctx.State.Versions.TryGetValue(current, out var cur)) cur.SourceVersion = feed;
                try { if (Directory.Exists(targetDir)) Directory.Delete(targetDir, recursive: true); } catch (IOException) { }
                var line = verdict == "Same"
                    ? $"Already at {adopted}: the source's '{feed}' is {adopted} inside"
                    : $"{reason}. The source's '{feed}' is {adopted} inside; nothing taken.";
                ctx.Log.Info($"{e.Name}: {line}", Name);
                return StageOutcome.Skip(line) with { StopsPipeline = true, IsDowngrade = verdict == "Downgrade" };
            }
            ctx.Log.Info($"{e.Name}: the source's '{feed}' is version {adopted} inside; {adopted} is the version of record", Name);
            ctx.State.Versions.Remove(feed);
            var moved = ctx.State.GetOrAddVersion(adopted);
            moved.DiscoveredUtc = vs.DiscoveredUtc;
            moved.Uri = vs.Uri;
            moved.Filename = vs.Filename;
            moved.SourceVersion = feed;
            moved.DotVersion = o.Str("AdoptDotVersion") ?? adopted;
            foreach (var (k, v) in vs.Stages) moved.Stages[k] = v;
            vs = moved;
            ctx.VersionState = moved;
            ctx.Candidate = c = new VersionCandidate
            {
                Version = adopted, SourceVersion = feed, Uri = c.Uri, Filename = c.Filename, Sha256 = c.Sha256, Size = c.Size, Architecture = c.Architecture,
                Channel = c.Channel, Type = c.Type, Language = c.Language, Platform = c.Platform, Release = c.Release, Date = c.Date, Scope = c.Scope,
                InstallerType = c.InstallerType, Publisher = c.Publisher, ManifestUrl = c.ManifestUrl, Provider = c.Provider, DiscoveredAt = c.DiscoveredAt, Raw = c.Raw,
            };
            ctx.State.LastSeenVersion = adopted;
            ctx.Job.SetDetail("Version inside", adopted);
        }

        var artifact = new DownloadArtifact
        {
            Path = path,
            Sha256 = o.Str("Sha256") ?? await Sha256Async(path, ct).ConfigureAwait(false),
            Size = o.Long("Size") ?? new FileInfo(path).Length,
            SignatureStatus = o.Str("SignatureStatus"),
            Signer = o.Str("Signer"),
            SignerThumbprint = o.Str("SignerThumbprint"),
            ProductCode = o.Str("ProductCode"),
            ProductVersion = o.Str("ProductVersion"),
        };
        vs.DownloadPath = artifact.Path;
        vs.Sha256 = artifact.Sha256;
        vs.Size = artifact.Size;
        vs.Signer = artifact.Signer;
        vs.SignerThumbprint = artifact.SignerThumbprint;
        vs.ProductCode = artifact.ProductCode;
        vs.AddVerification(new VerificationRecord { Utc = DateTimeOffset.UtcNow, Sha256 = artifact.Sha256, Size = artifact.Size, Signer = artifact.Signer, RunId = ctx.Options.RunId, How = check.How });
        vs.Stages[Name] = new StageRecord { Status = StageStatus.Succeeded, CompletedUtc = DateTimeOffset.UtcNow, Detail = artifact.Path };
        ctx.Artifact = artifact;
        ctx.State.CurrentVersion = c.Version;
        ctx.Job.SetDetail("Download", artifact.Path);
        ctx.Job.SetDetail("Sha256", artifact.Sha256);
        if (artifact.Signer is not null) ctx.Job.SetDetail("Signer", artifact.Signer);
        return StageOutcome.Ok($"{Path.GetFileName(artifact.Path)} verified ({artifact.Size:N0} bytes)");
    }

    /// <summary>
    /// How many bytes the download would take the drive below the floor (Retention.MinFreeSpaceGB plus the file's own
    /// size), or null when there is room, the floor is 0, or the drive cannot be asked (a share).
    /// </summary>
    internal static long? FreeSpaceShortfall(string targetDir, long downloadSize, int minFreeGb)
    {
        if (minFreeGb <= 0) return null;
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(targetDir));
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return null;
            var free = new DriveInfo(root).AvailableFreeSpace;
            var need = (long)minFreeGb * 1024 * 1024 * 1024 + Math.Max(0, downloadSize);
            return free < need ? need - free : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// <summary>The identity part of the record beside a download (Write-AlwaysBlueDownloadRecord's parameters); the proof is added once the file is tested.</summary>
    private static Dictionary<string, object?> RecordArguments(AppRunContext ctx, VersionCandidate c, VersionState vs)
    {
        var e = ctx.Entry;
        var args = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["App"] = e.Name, ["Version"] = c.Version, ["Source"] = e.Source.Provider.ToString(), ["SourceApp"] = e.Source.App, ["Uri"] = c.Uri, ["RunId"] = ctx.Options.RunId,
        };
        if (e.AlwaysBlueId != Guid.Empty) args["AlwaysBlueId"] = e.AlwaysBlueId.ToString();
        if (vs.DotVersion is { Length: > 0 }) args["DotVersion"] = vs.DotVersion;
        return args;
    }

    private static Dictionary<string, object?> WithProof(Dictionary<string, object?> identity, string sha256, long size, string? signer, string? thumbprint, string? productCode)
    {
        var args = new Dictionary<string, object?>(identity, StringComparer.OrdinalIgnoreCase) { ["Sha256"] = sha256, ["Size"] = size };
        if (signer is { Length: > 0 }) args["Signer"] = signer;
        if (thumbprint is { Length: > 0 }) args["SignerThumbprint"] = thumbprint;
        if (productCode is { Length: > 0 }) args["ProductCode"] = productCode;
        return args;
    }

    private static readonly System.Text.RegularExpressions.Regex PercentRx = new(@"\((\d{1,3})%\)\s*$", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>The percentage at the end of a download's progress line ("... (35%)"), or null.</summary>
    public static int? DownloadPercent(string? line)
        => line is not null && PercentRx.Match(line) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var p) ? Math.Clamp(p, 0, 100) : null;

    /// <summary>How long a download's speed stays shown without a new progress line.</summary>
    internal static readonly TimeSpan RateExpiresAfter = TimeSpan.FromSeconds(2);

    // ", 3.1 MB/s, about 3s left" in "Downloading x.msi: 4.2 of 12.0 MB, 3.1 MB/s, about 3s left (35%)".
    private static readonly System.Text.RegularExpressions.Regex RateRx = new(@", [0-9.]+ [KM]B/s(, about [^,()]+ left)?(?= \(\d{1,3}%\)\s*$|\s*$)", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>A download's progress line without its speed and time left; the line itself when it has none.</summary>
    public static string WithoutRate(string line) => RateRx.Replace(line, "", 1);

    /// <summary>
    /// UniGetUI's stale speed: a progress line with a speed arms a one-shot timer; if no newer line arrives before
    /// it fires, the line is reported again without the speed, so a stalled download does not keep showing one.
    /// The timer is armed only while a speed is shown. Nothing is reported once it is disposed (the stage ended).
    /// </summary>
    internal sealed class StaleRateTimer : IDisposable
    {
        private readonly TimeSpan _after;
        private readonly Action<string> _report;
        private readonly Timer _timer;
        private readonly object _gate = new();
        private string? _pending;
        private bool _disposed;

        public StaleRateTimer(TimeSpan after, Action<string> report)
        {
            _after = after;
            _report = report;
            _timer = new Timer(_ => Expire(), null, Timeout.Infinite, Timeout.Infinite);
        }

        public void Seen(string line)
        {
            lock (_gate)
            {
                if (_disposed) return;
                var bare = WithoutRate(line);
                _pending = bare == line ? null : bare;
                _timer.Change(_pending is null ? Timeout.InfiniteTimeSpan : _after, Timeout.InfiniteTimeSpan);
            }
        }

        // Reported under the lock, so a line that has expired never lands after the stage has ended.
        private void Expire()
        {
            lock (_gate)
            {
                if (_disposed || _pending is null) return;
                var line = _pending;
                _pending = null;
                _report(line);
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _disposed = true;
                _pending = null;
            }
            _timer.Dispose();
        }
    }

    internal static Task<string> Sha256Async(string path, CancellationToken ct) => DownloadChecker.Sha256Async(path, ct);

    internal static string SafeSegment(string s)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(s.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
    }
}

