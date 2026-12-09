// AlwaysBlue.Core: Discover stage adapter: the source's command (Get-EvergreenApp, Get-AlwaysBlueApp,
// Get-AlwaysBlueWinGetVersion; see SourceKinds), Select-AlwaysBlueCandidate, Test-AlwaysBlueVersionPolicy.
using System.Management.Automation;
using System.Security.Cryptography;
using System.Text.Json;
using AlwaysBlue.Catalog;
using AlwaysBlue.PowerShell;
using AlwaysBlue.Scheduling;
using AlwaysBlue.Sources;
using AlwaysBlue.State;

namespace AlwaysBlue.Pipeline;

public sealed class DiscoverStage : IStage
{
    private readonly RunspaceHost _host;
    public string Name => StageNames.Discover;

    public DiscoverStage(RunspaceHost host) => _host = host;

    public async Task<StageOutcome> ExecuteAsync(AppRunContext ctx, IProgress<StageEvent> progress, CancellationToken ct)
    {
        var e = ctx.Entry;
        var kind = SourceKinds.For(e.Source.Provider);
        var command = kind.DiscoverCommand;
        IProgress<string> status = new Progress<string>(s => progress.Report(new StageEvent(e.Name, Name, StageKind.Progress, s)));

        // A fragile app function (one that reads a web page, not an API) stays out of scheduled runs unless the
        // policy opts in; a run by name (Run now, --name) is a technician's choice and always goes ahead.
        var scheduled = ctx.Options.Names is not { Length: > 0 };
        var checkFragile = scheduled && !e.Source.AllowFragile && kind.Capabilities.CanBeFragile;

        var script = $@"
param($Name, $AppParams, $Select, $Where, $Scheme, $Pattern, $MinAge, $Current, $CurrentSource, $Policy, $Max, $Ignore, $CheckFragile, $AfterInline, $AfterFile, $CatalogDir, $Provider)
$ErrorActionPreference = 'Stop'
if ($CheckFragile) {{
    $manifest = @(Find-AlwaysBlueApp -Name $Name) | Select-Object -First 1
    if ($manifest -and $manifest.Fragile) {{ return [PSCustomObject]@{{ Fragile = $true }} }}
}}
$all = {kind.DiscoverExpression}
if ($AfterInline -or $AfterFile) {{ $all = @(Invoke-AlwaysBlueDiscoverScript -Candidates $all -Inline $AfterInline -File $AfterFile -CatalogDir $CatalogDir -Name $Name -Source $Provider -SourceApp $Name) }}
$sel = $all | Select-AlwaysBlueCandidate -Select $Select -Where $Where -Scheme $Scheme -Pattern $Pattern -MinReleaseAgeDays $MinAge -Ignore $Ignore
$pol = $null
$sourceVersion = $null
if ($sel.Candidate -and $CurrentSource -and $Current -and [System.String]::Equals([System.String]$sel.Candidate.Version, $CurrentSource, [System.StringComparison]::OrdinalIgnoreCase)) {{
    # The source still says what it said when the current version was read from inside its download: the same version.
    $sourceVersion = $CurrentSource
    $sel.Candidate.Version = $Current
}}
if ($sel.Candidate) {{
    $p = @{{ Candidate = $sel.Candidate.Version; Scheme = $Scheme; Policy = $Policy }}
    if ($Current) {{ $p['Current'] = $Current }}
    if ($Pattern) {{ $p['Pattern'] = $Pattern }}
    if ($Max) {{ $p['Max'] = $Max }}
    if ($Ignore) {{ $p['Ignore'] = $Ignore }}
    $pol = Test-AlwaysBlueVersionPolicy @p
}}
$newest = $sel.Matches | Sort-Object -Property Date -Descending | Select-Object -First 1
[PSCustomObject]@{{
    Count = $all.Count; Candidate = $sel.Candidate; Reason = $sel.Reason; Waiting = [bool]$sel.Waiting
    Verdict = $pol.Verdict; PolicyReason = $pol.Reason; DotVersion = $pol.CandidateDotVersion
    NewestVersion = $newest.Version; SourceVersion = $sourceVersion
}}";
        var parameters = new Dictionary<string, object?>
        {
            ["Name"] = e.Source.App,
            ["AppParams"] = e.Source.AppParams.Count > 0 ? e.Source.AppParams : null,
            ["Select"] = e.Source.Select,
            ["Where"] = SelectFilter.ToPowerShell(e.Source.Where),
            ["Scheme"] = e.Version.Scheme.ToString(),
            ["Pattern"] = e.Version.Pattern,
            ["MinAge"] = ctx.MinReleaseAgeDays,
            ["Current"] = ctx.State.CurrentVersion,
            ["CurrentSource"] = ctx.State.CurrentVersion is { } cv && ctx.State.Versions.TryGetValue(cv, out var cvs) ? cvs.SourceVersion : null,
            ["Policy"] = e.Version.Policy.ToString(),
            ["Max"] = e.Version.Max,
            ["Ignore"] = e.Version.Ignore.Concat(ctx.SkippedVersions).ToArray() is { Length: > 0 } ignore ? ignore : null,
            ["CheckFragile"] = checkFragile,
            ["AfterInline"] = e.Source.AfterDiscover?.Inline,
            ["AfterFile"] = e.Source.AfterDiscover?.File,
            ["CatalogDir"] = ctx.Config.Paths.ResolvedCatalogPath,
            ["Provider"] = e.Source.Provider.ToString(),
        };

        var r = await _host.InvokeAsync(script, parameters, status, ct).ConfigureAwait(false);
        foreach (var w in r.Warnings) ctx.Log.Warn($"{command} {e.Source.App}: {w}", Name);
        if (r.HadErrors) throw PsErrors.ToException(r, ErrorCodes.ProviderFailed, kind.Describe(e.Source.App));
        var o = r.Output.LastOrDefault() ?? throw new AlwaysBlueException(ErrorClass.Provider, ErrorCodes.ProviderEmpty, $"{kind.Describe(e.Source.App)} returned nothing");

        if (o.Bool("Fragile"))
            return StageOutcome.Skip($"'{e.Source.App}' is a fragile app function (it reads a web page); scheduled runs skip it until the policy allows it (Source.AllowFragile). Run now still checks it.") with { StopsPipeline = true };

        ctx.State.LastCheckUtc = DateTimeOffset.UtcNow;
        var candidateObj = o.Obj("Candidate");
        if (candidateObj is null)
        {
            if (o.Bool("Waiting"))
            {
                ctx.State.LastSeenVersion = o.Str("NewestVersion");
                ctx.Log.Info($"{e.Name}: {o.Str("Reason")}", Name);
                return StageOutcome.Skip(o.Str("Reason") ?? "waiting") with { StopsPipeline = true };
            }
            throw new AlwaysBlueException(ErrorClass.Provider, ErrorCodes.ProviderNoMatch, o.Str("Reason") ?? "no candidate");
        }

        var c = VersionCandidateMapper.FromPsObject(candidateObj, command);
        ctx.State.LastSeenVersion = c.Version;
        ctx.Job.SetDetail("Latest", c.Version);
        ctx.Log.Info($"{e.Name}: provider reports {c.Version} ({o.Str("Reason")}) {c.Uri}", Name);

        var verdict = o.Str("Verdict") ?? "Unparsable";
        var reason = o.Str("PolicyReason") ?? verdict;
        switch (verdict)
        {
            case "Take": break;
            case "Same" when ctx.Options.Force:
                ctx.Log.Info($"{e.Name}: already at {c.Version}; --force re-runs the pipeline for it", Name);
                break;
            case "Same":
                // Resume: the version was downloaded before, but a later stage failed, waited for the
                // maintenance window, or a manual run stopped early. Carry on; finished stages skip themselves.
                var unfinished = ctx.State.Versions.TryGetValue(c.Version, out var known) ? UnfinishedStage(e, known, ctx.Config) : null;
                if (unfinished is null)
                    return StageOutcome.Skip($"Already at {c.Version}") with { StopsPipeline = true };
                if (known is not null && DownloadGone(e, known))
                    ctx.Log.Warn($"{e.Name}: {c.Version} is the current version but its verified download is gone ({known.DownloadPath}); fetching it again", Name);
                else
                    ctx.Log.Info($"{e.Name}: {c.Version} is known but {unfinished} has not finished; resuming", Name);
                break;
            case "Downgrade":
                ctx.Log.Warn($"{e.Name}: {reason}. Vendor rollback? Nothing taken.", Name);
                return StageOutcome.Skip(reason) with { StopsPipeline = true, IsDowngrade = true };
            case "Unparsable":
                throw new AlwaysBlueException(ErrorClass.Provider, ErrorCodes.ProviderUnparsableVersion, reason);
            default:
                ctx.Log.Warn($"{e.Name}: {reason}", Name);
                return StageOutcome.Skip(reason) with { StopsPipeline = true };
        }

        // A version whose download failed its integrity checks stays quarantined until a technician looks:
        // the scheduled checks never fetch it again. --force (Run now) retries it.
        if (!ctx.Options.Force && ctx.State.Versions.TryGetValue(c.Version, out var seen)
            && seen.Stages.TryGetValue(StageNames.Acquire, out var acq) && acq.Status == StageStatus.Failed
            && acq.ErrorCode is { } code && code.StartsWith("AB3", StringComparison.Ordinal))
            return StageOutcome.Skip($"{c.Version} failed its integrity check ({code}) and is quarantined; review it, then run the app with --force (Run now) to try again") with { StopsPipeline = true };

        var vs = ctx.State.GetOrAddVersion(c.Version);
        vs.Uri = c.Uri;
        vs.Filename = c.EffectiveFilename;
        if (o.Str("SourceVersion") is { } sourceVersion) vs.SourceVersion = sourceVersion;
        vs.Sha256 ??= c.Sha256;
        vs.Size ??= c.Size;
        vs.DotVersion = o.Str("DotVersion") ?? c.Version;
        ctx.Candidate = c;
        ctx.VersionState = vs;
        vs.Stages[Name] = new StageRecord { Status = StageStatus.Succeeded, CompletedUtc = DateTimeOffset.UtcNow, Detail = o.Str("Reason") };
        return StageOutcome.Ok($"{c.Version} via {command}");
    }

    /// <summary>
    /// The first stage the policy wants for this version that has not succeeded yet, or null when the
    /// version is finished. A paused app wants nothing past the download; publishing needs a bundle.
    /// A Store app has only the publish to finish.
    /// </summary>
    /// <summary>
    /// The download is one of the two sources of truth (the state is the other): a version whose Acquire finished
    /// but whose file is no longer where the state says is fetched again, so "Already at X" never hides a missing file.
    /// </summary>
    public static bool DownloadGone(CatalogEntry e, VersionState vs)
        => Sources.SourceKinds.Downloads(e.Source.Provider) && vs.StageDone(StageNames.Acquire) && vs.DownloadPath is not null && !File.Exists(vs.DownloadPath);

    public static string? UnfinishedStage(CatalogEntry e, VersionState vs, Config.AlwaysBlueConfig cfg)
    {
        if (!Sources.SourceKinds.Downloads(e.Source.Provider))
            return !e.Schedule.Paused && e.Publish.Enabled && cfg.Features.Publish && !vs.StageDone(StageNames.Publish) ? StageNames.Publish : null;
        if (DownloadGone(e, vs)) return StageNames.Acquire;
        if (!vs.StageDone(StageNames.Acquire)) return StageNames.Acquire;
        if (e.Schedule.Paused) return null;
        var packaging = e.Packaging.Enabled && e.Packaging.Source != PackagingSource.Passthrough;
        if (!packaging) return null;
        if (!vs.StageDone(StageNames.Prepare)) return StageNames.Prepare;
        if (!vs.StageDone(StageNames.Package)) return StageNames.Package;
        if (e.Publish.Enabled && cfg.Features.Publish && !vs.StageDone(StageNames.Publish)) return StageNames.Publish;
        return null;
    }
}

