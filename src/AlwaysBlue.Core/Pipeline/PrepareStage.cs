// AlwaysBlue.Core: Prepare stage adapter: New-AlwaysBlueTemplateBundle and Invoke-AlwaysBluePrepare.
using System.Management.Automation;
using System.Security.Cryptography;
using System.Text.Json;
using AlwaysBlue.Catalog;
using AlwaysBlue.PowerShell;
using AlwaysBlue.Scheduling;
using AlwaysBlue.State;

namespace AlwaysBlue.Pipeline;

public sealed class PrepareStage : IStage
{
    private readonly RunspaceHost _host;
    public string Name => StageNames.Prepare;

    public PrepareStage(RunspaceHost host) => _host = host;

    /// <summary>Wrapp's App.Version form and version folder name: dots become underscores.</summary>
    public static string WrappVersion(string dotVersion) => dotVersion.Trim().Replace('.', '_');

    public static bool IsBundle(string root) => File.Exists(Path.Combine(root, "Script", "Config.json"));

    public async Task<StageOutcome> ExecuteAsync(AppRunContext ctx, IProgress<StageEvent> progress, CancellationToken ct)
    {
        var e = ctx.Entry;
        if (!Sources.SourceKinds.Downloads(e.Source.Provider)) return StageOutcome.Skip("A Store app needs no bundle");
        if (!e.Packaging.Enabled) return StageOutcome.Skip("Packaging disabled for this app");
        if (e.Schedule.Paused) return StageOutcome.Skip("App is paused");
        if (e.Packaging.Source == PackagingSource.Passthrough) return StageOutcome.Skip("No bundle (download only): nothing is packaged or published");
        var c = ctx.Candidate ?? throw new InvalidOperationException("Prepare needs a candidate from Discover");
        var artifact = ctx.Artifact ?? throw new InvalidOperationException("Prepare needs a verified download from Acquire");
        var vs = ctx.VersionState!;
        IProgress<string> status = new Progress<string>(s => progress.Report(new StageEvent(e.Name, Name, StageKind.Progress, s)));

        var dotVersion = vs.DotVersion ?? c.Version;
        var company = string.IsNullOrWhiteSpace(e.Company) ? e.Name : e.Company;
        var folder = AcquireStage.SafeSegment(WrappVersion(dotVersion));
        var destination = e.Packaging.BundleRoot is { Length: > 0 } root
            ? Path.Combine(Environment.ExpandEnvironmentVariables(root), AcquireStage.SafeSegment(company), AcquireStage.SafeSegment(e.DisplayName.Length > 0 ? e.DisplayName : e.Name), folder)
            : Path.Combine(ctx.BundlesPath, folder);

        if (!ctx.Options.Force && vs.StageDone(Name) && vs.BundlePath is not null && IsBundle(vs.BundlePath) && MarkerMatches(vs.BundlePath, artifact.Sha256))
        {
            ctx.BundlePath = vs.BundlePath;
            return StageOutcome.Skip($"Already prepared: {vs.BundlePath}");
        }

        var previous = FindPreviousBundle(ctx.State, c.Version, ctx.BundlesPath);
        string source, sourceKind;
        string? builtIn = null;
        if (e.Packaging.UpgradeFrom == UpgradeFrom.PreviousVersion && previous is not null) { source = previous; sourceKind = "previous version"; }
        else if (e.Packaging.Source == PackagingSource.BuiltIn)
        {
            // A built-in template is assembled for this release (AlwaysBlue's template + Wrapp's framework scripts) in staging.
            if (string.IsNullOrWhiteSpace(e.Packaging.Template))
                throw new AlwaysBlueException(ErrorClass.Validation, ErrorCodes.ValidationBundleSource, "Packaging.Source is BuiltIn but Packaging.Template names no template (appease-msi, appease-exe or psadt-v4)");
            if (ctx.Config.Paths.ResolvedWrappFrameworkPath is null)
                throw new AlwaysBlueException(ErrorClass.Fatal, ErrorCodes.FatalConfig, "Wrapp's appease-template folder was not found: set Paths.WrappFrameworkPath");
            builtIn = e.Packaging.Template.Trim();
            // A PSADT template is laid out from Wrapp's psadt-template scaffold (toolkit, Assets, Config, Strings beside Invoke-AppDeployToolkit.ps1).
            if (builtIn.StartsWith("psadt", StringComparison.OrdinalIgnoreCase) && ctx.Config.Paths.ResolvedWrappPsadtFrameworkPath is null)
                throw new AlwaysBlueException(ErrorClass.Fatal, ErrorCodes.FatalConfig, "Wrapp's psadt-template folder was not found: set Paths.WrappPsadtFrameworkPath");
            source = Path.Combine(ctx.StagingPath, folder + "-seed");
            sourceKind = $"built-in template {builtIn}";
        }
        else if (!string.IsNullOrWhiteSpace(e.Packaging.TemplateBundle)) { source = Environment.ExpandEnvironmentVariables(e.Packaging.TemplateBundle); sourceKind = "template"; }
        else throw new AlwaysBlueException(ErrorClass.Validation, ErrorCodes.ValidationBundleSource,
            previous is null
                ? $"{e.Name} has no previous bundle and no Packaging.TemplateBundle: author the first bundle in the Wrapp GUI and point TemplateBundle at it, or use a built-in template (Source BuiltIn)"
                : "Packaging.TemplateBundle is not set");
        if (builtIn is null && !IsBundle(source))
            throw new AlwaysBlueException(ErrorClass.Validation, ErrorCodes.ValidationBundleSource, $"{sourceKind} bundle is missing or not a Wrapp bundle: {source}");
        ctx.PreviousBundlePath = previous;

        status.Report($"Preparing the bundle from the {sourceKind}");
        // The icon for Icon\<name>.png: a file already here (the technician's pick, or what the Catalog cached); never a download.
        var icon = Metadata.BundleIcon.Resolve(ctx.Config, e);
        if (icon is not null) ctx.Log.Info($"{e.Name}: bundle icon from {icon.Origin}: {icon.Path}", Name);
        var parameters = new Dictionary<string, object?>
        {
            ["IconFile"] = icon?.Path,
            ["IconChosen"] = icon?.Chosen ?? false,
            // Script.IntunePackager.Output: Wrapp's own packaging at Publish wraps where the Package stage did, not beside the bundle.
            ["IntuneWinOutput"] = ctx.OutputPath,
            ["PackagingJson"] = PsErrors.Json(e.Packaging),
            ["Installer"] = artifact.Path,
            ["DotVersion"] = dotVersion,
            ["Source"] = source,
            ["Destination"] = destination,
            ["Previous"] = previous,
            ["Name"] = e.Name,
            ["DisplayName"] = string.IsNullOrWhiteSpace(e.DisplayName) ? e.Name : e.DisplayName,
            ["Company"] = company,
            ["Sha256"] = artifact.Sha256,
            ["AlwaysBlueId"] = e.AlwaysBlueId.ToString(),
            ["CatalogDir"] = ctx.Config.Paths.ResolvedCatalogPath,
            ["StagingPath"] = Path.Combine(ctx.StagingPath, folder),
            ["Placeholders"] = new Dictionary<string, string>
            {
                ["ProductCode"] = artifact.ProductCode ?? string.Empty,
                ["EvalGroup"] = e.Assignment.EvaluationGroup ?? string.Empty,
                ["InstallArgs"] = e.Packaging.InstallArgs,
                ["TagFolder"] = ctx.Config.Wrapp.EndpointTagFolder,
                ["LocalAppFolder"] = ctx.Config.Wrapp.EndpointLocalAppFolder,
            },
            ["RunId"] = ctx.Options.RunId,
            ["EnvironmentJson"] = EnvironmentJson(ctx),
            ["BuiltIn"] = builtIn,
            // Upgraded from the previous bundle, a built-in template's default detection still applies (a new MSI's ProductCode).
            ["DefaultTemplate"] = e.Packaging.Source == PackagingSource.BuiltIn && !string.IsNullOrWhiteSpace(e.Packaging.Template) ? e.Packaging.Template.Trim() : null,
            ["TemplatesPath"] = ctx.Config.Paths.ResolvedTemplatesPath,
            ["FrameworkPath"] = ctx.Config.Paths.ResolvedWrappFrameworkPath,
            ["PsadtFrameworkPath"] = ctx.Config.Paths.ResolvedWrappPsadtFrameworkPath,
            // Features.SignScripts: the scripts are signed as Prepare's last step; a missing certificate fails the app with AB9005.
            ["SigningThumbprint"] = ctx.Config.Features.SignScripts && !string.IsNullOrWhiteSpace(ctx.Config.Signing.CertThumbprint) ? ctx.Config.Signing.CertThumbprint.Trim() : null,
            ["TimestampServer"] = ctx.Config.Signing.TimestampServer,
        };
        var r = await _host.InvokeAsync(@"
param($PackagingJson, $Installer, $DotVersion, $Source, $Destination, $Previous, $Name, $DisplayName, $Company, $Sha256, $AlwaysBlueId, $CatalogDir, $StagingPath, $Placeholders, $RunId, $EnvironmentJson, $BuiltIn, $DefaultTemplate, $TemplatesPath, $FrameworkPath, $PsadtFrameworkPath, $SigningThumbprint, $TimestampServer, $IconFile, $IconChosen, $IntuneWinOutput)
$ErrorActionPreference = 'Stop'
$packaging = $PackagingJson | ConvertFrom-Json
$p = @{ Packaging = $packaging; Installer = $Installer; DotVersion = $DotVersion; Source = $Source; Destination = $Destination; Name = $Name; DisplayName = $DisplayName; Company = $Company; CatalogDir = $CatalogDir; StagingPath = $StagingPath; Placeholders = $Placeholders; RunId = $RunId }
if ($Previous) { $p['Previous'] = $Previous }
if ($Sha256) { $p['Sha256'] = $Sha256 }
if ($IconFile) { $p['IconFile'] = $IconFile; if ($IconChosen) { $p['IconChosen'] = $true } }
if ($IntuneWinOutput) { $p['IntuneWinOutput'] = $IntuneWinOutput }
if ($AlwaysBlueId) { $p['AlwaysBlueId'] = [guid]$AlwaysBlueId }
if ($EnvironmentJson) { $p['Environment'] = $EnvironmentJson | ConvertFrom-Json }
if ($DefaultTemplate) { $p['BuiltInTemplate'] = $DefaultTemplate; $p['TemplatesPath'] = $TemplatesPath }
if ($SigningThumbprint) {
    $p['SigningThumbprint'] = $SigningThumbprint
    if ($TimestampServer) { $p['TimestampServer'] = $TimestampServer }
}
try {
    if ($BuiltIn) {
        $t = @{ Template = $BuiltIn; TemplatesPath = $TemplatesPath; FrameworkPath = $FrameworkPath; Destination = $Source }
        if ($PsadtFrameworkPath) { $t['PsadtFrameworkPath'] = $PsadtFrameworkPath }
        $seed = New-AlwaysBlueTemplateBundle @t
        if ($seed.DefaultDetection) { $p['DefaultDetectionMode'] = $seed.DefaultDetection }
    }
    Invoke-AlwaysBluePrepare @p
}
finally {
    if ($BuiltIn -and (Test-Path -LiteralPath $Source)) { Remove-Item -LiteralPath $Source -Recurse -Force -ErrorAction SilentlyContinue }
}
", parameters, status, ct).ConfigureAwait(false);
        foreach (var w in r.Warnings) ctx.Log.Warn($"{e.Name}: {w}", Name);
        if (r.HadErrors) throw PsErrors.ToException(r, ErrorCodes.ValidationPrepareStep, "Invoke-AlwaysBluePrepare");
        var o = r.Output.LastOrDefault(x => x.Str("Status") is not null)
                ?? throw new AlwaysBlueException(ErrorClass.Validation, ErrorCodes.ValidationPrepareStep, "Invoke-AlwaysBluePrepare returned no result");
        if (!string.Equals(o.Str("Status"), "Succeeded", StringComparison.OrdinalIgnoreCase))
            throw new AlwaysBlueException(ErrorClass.Validation, o.Str("ErrorCode") ?? ErrorCodes.ValidationPrepareStep, o.Str("Detail") ?? "Prepare did not succeed");

        var bundle = o.Str("BundlePath") ?? destination;
        ctx.BundlePath = bundle;
        vs.BundlePath = bundle;
        vs.Stages[Name] = new StageRecord { Status = StageStatus.Succeeded, CompletedUtc = DateTimeOffset.UtcNow, Detail = bundle };
        ctx.Job.SetDetail("Bundle", bundle);
        return StageOutcome.Ok($"bundle at {bundle} (from the {o.Str("SourceKind") ?? sourceKind}; installer {o.Str("SetupFile")})");
    }

    /// <summary>
    /// alwaysblue.json's Tenants, Sites and Domains plus the policy's target tenants and sites, for
    /// Set-AlwaysBlueBundleEnvironment. Null when the config names none. ClientSecret is left out on
    /// purpose: a bundle never carries a secret, not even a reference.
    /// </summary>
    internal static string? EnvironmentJson(AppRunContext ctx)
    {
        var cfg = ctx.Config;
        if (cfg.Tenants.Count == 0 && cfg.Sites.Count == 0 && cfg.Domains.Count == 0) return null;
        return PsErrors.Json(new
        {
            Tenants = cfg.Tenants.Select(t => new { t.Key, t.Name, t.AuthFlow, t.ClientId, t.CertThumbprint, t.Domain, t.IntuneWinPath, t.Architecture, t.MinimumSupportedWindowsRelease, t.ScopeTags }),
            Sites = cfg.Sites.Select(s => new { s.Key, s.AppFolder, s.DeploymentGroups }),
            Domains = cfg.Domains.Select(d => new { d.Key, d.IsDistPath, d.AppFolder, d.TagFolder }),
            TargetTenants = ctx.Entry.Publish.Intune.Tenants,
            TargetSites = ctx.Entry.Publish.ConfigMgr.Sites,
        });
    }

    /// <summary>
    /// The bundle the new version is upgraded from: the state's newest prepared bundle of another version; when the
    /// state names none (lost, or rebuilt from the downloads), the newest bundle under <paramref name="bundlesPath"/>
    /// whose marker (Script\AlwaysBlue.json) says another version, so the bundles on disk are a source of truth too.
    /// </summary>
    internal static string? FindPreviousBundle(AppState state, string currentVersion, string? bundlesPath = null)
    {
        var known = state.Versions.Values
            .Where(v => !string.Equals(v.Version, currentVersion, StringComparison.OrdinalIgnoreCase) && v.BundlePath is not null && IsBundle(v.BundlePath))
            .OrderByDescending(v => v.Stages.TryGetValue(StageNames.Prepare, out var rec) ? rec.CompletedUtc : v.DiscoveredUtc)
            .Select(v => v.BundlePath)
            .FirstOrDefault();
        if (known is not null || bundlesPath is null || !Directory.Exists(bundlesPath)) return known;
        return Directory.EnumerateDirectories(bundlesPath)
            .Where(IsBundle)
            .Select(dir => (Dir: dir, Marker: ReadMarker(dir)))
            .Where(x => x.Marker is { Version: { Length: > 0 } v, PreparedUtc: not null } && !string.Equals(v, currentVersion, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.Marker!.PreparedUtc)
            .Select(x => x.Dir)
            .FirstOrDefault();
    }

    private sealed record BundleMarker(string? Version, DateTimeOffset? PreparedUtc);

    private static BundleMarker? ReadMarker(string bundle)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(bundle, "Script", "AlwaysBlue.json")));
            var version = doc.RootElement.TryGetProperty("Version", out var v) ? v.GetString() : null;
            DateTimeOffset? prepared = doc.RootElement.TryGetProperty("PreparedUtc", out var p) && DateTimeOffset.TryParse(p.GetString(), null, System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d : null;
            return new BundleMarker(version, prepared);
        }
        catch (Exception) { return null; }
    }

    private static bool MarkerMatches(string bundle, string sha256)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(bundle, "Script", "AlwaysBlue.json")));
            return doc.RootElement.TryGetProperty("Sha256", out var p) && string.Equals(p.GetString(), sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception) { return false; }
    }
}

