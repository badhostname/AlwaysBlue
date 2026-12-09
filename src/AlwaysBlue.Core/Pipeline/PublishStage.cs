// AlwaysBlue.Core: Publish stage adapter: Set-AlwaysBluePublishMode, Publish-AlwaysBluePackage and the read-back
// (Get-AlwaysBluePublishedApp); for a Store app (a source that downloads nothing), Publish-AlwaysBlueStoreApp.
using System.Collections;
using System.Management.Automation;
using AlwaysBlue.Catalog;
using AlwaysBlue.Config;
using AlwaysBlue.PowerShell;
using AlwaysBlue.Scheduling;
using AlwaysBlue.Sources;
using AlwaysBlue.State;

namespace AlwaysBlue.Pipeline;

/// <summary>
/// Publish: the prepared bundle goes to Intune through Publish-AlwaysBluePackage
/// (Wrapp.Packager's Invoke-WrappPackaging). The bundle's Config.json says what
/// and where; the catalog says whether, and may narrow the tenants. A dry run is
/// Wrapp's validation mode: it signs in and reads, and changes nothing.
/// Authentication is per tenant: ClientCert / Interactive / DeviceCode are
/// Wrapp's, ClientSecret / ManagedIdentity tokens are acquired by the module
/// (the secret reference is resolved there; C# only hands the references over)
/// and injected through Wrapp's token map. After a real publish the app is read
/// back and remembered in VersionState.Published. ConfigMgr joins in Phase 7.
/// </summary>
public sealed class PublishStage : IStage
{
    private readonly RunspaceHost _host;
    public string Name => StageNames.Publish;

    public PublishStage(RunspaceHost host) => _host = host;

    /// <summary>The key a published app is remembered by in VersionState.PublishIds and Published.</summary>
    public static string PublishKey(string tenantId, string appName) => $"Intune:{tenantId}:{appName}";

    /// <summary>
    /// Tenant id -> the Intune app of the most recently published earlier version, for supersedence
    /// and UpdateContent. A tenant where that version had several apps is left out: which one a new
    /// package replaces is not something to guess.
    /// </summary>
    public static IReadOnlyDictionary<string, string> PreviousAppIds(AppState state, string currentVersion)
    {
        var last = state.Versions.Values
            .Where(v => !string.Equals(v.Version, currentVersion, StringComparison.OrdinalIgnoreCase) && v.PublishIds.Count > 0)
            .OrderByDescending(v => v.Stages.TryGetValue(StageNames.Publish, out var rec) ? rec.CompletedUtc : v.DiscoveredUtc)
            .FirstOrDefault();
        if (last is null) return new Dictionary<string, string>();
        return last.PublishIds
            .Select(kv => (Parts: kv.Key.Split(':', 3), Id: kv.Value))
            .Where(x => x.Parts.Length == 3 && x.Parts[0] == "Intune" && !string.IsNullOrWhiteSpace(x.Id))
            .GroupBy(x => x.Parts[1], StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single().Id, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The config's tenants as the module's -Tenants objects: Key, Name, AuthFlow, ClientId, CertThumbprint and the
    /// ClientSecret as the "secret:&lt;name&gt;" reference it is in the config. The module resolves it; no secret value
    /// passes through here.
    /// </summary>
    public static object[] TenantParameters(AlwaysBlueConfig cfg) =>
        cfg.Tenants.Where(t => !string.IsNullOrWhiteSpace(t.Key)).Select(t => (object)new Hashtable(StringComparer.OrdinalIgnoreCase)
        {
            ["Key"] = t.Key.Trim(),
            ["Name"] = t.Name,
            ["AuthFlow"] = t.AuthFlow,
            ["ClientId"] = t.ClientId,
            ["CertThumbprint"] = t.CertThumbprint,
            ["ClientSecret"] = t.ClientSecret,
        }).ToArray();

    /// <summary>The config's Secrets settings as the module's -Secrets hashtable (Provider, Vault, Path = the Dpapi folder).</summary>
    public static Hashtable SecretsParameter(AlwaysBlueConfig cfg) => new(StringComparer.OrdinalIgnoreCase)
    {
        ["Provider"] = cfg.Secrets.Provider,
        ["Vault"] = cfg.Secrets.Vault,
        ["Path"] = DpapiPath(cfg),
    };

    /// <summary>Where the Dpapi provider keeps &lt;name&gt;.xml: &lt;DataRoot&gt;\State\secrets.</summary>
    public static string DpapiPath(AlwaysBlueConfig cfg) => Path.Combine(cfg.Paths.ResolvedDataRoot, "State", "secrets");

    /// <summary>Whether the module should look the previous version's app up by lineage: the state knows none and the mode wants one.</summary>
    public static bool NeedsPreviousLookup(IntunePublishSpec spec, IReadOnlyDictionary<string, string> previous) =>
        previous.Count == 0 && (spec.Mode == IntunePublishMode.UpdateContent || (spec.Mode == IntunePublishMode.NewVersion && spec.Supersede));

    public async Task<StageOutcome> ExecuteAsync(AppRunContext ctx, IProgress<StageEvent> progress, CancellationToken ct)
    {
        var e = ctx.Entry;
        if (!e.Publish.Enabled || !ctx.Config.Features.Publish) return StageOutcome.Skip("Publish disabled");
        if (e.Schedule.Paused) return StageOutcome.Skip("App is paused");
        if (!ScheduleEvaluator.InMaintenanceWindow(e.Schedule, DateTimeOffset.Now)) return StageOutcome.Skip("Outside the maintenance window");
        if (!SourceKinds.Downloads(e.Source.Provider)) return await PublishStoreAppAsync(ctx, progress, ct).ConfigureAwait(false);
        var vs = ctx.VersionState;
        var bundle = ctx.BundlePath ?? vs?.BundlePath;
        if (vs is null || bundle is null || !PrepareStage.IsBundle(bundle)) return StageOutcome.Skip("No prepared bundle to publish");
        if (ctx.Config.Paths.ResolvedWrappPackagerModulePath is null)
            throw new AlwaysBlueException(ErrorClass.Fatal, ErrorCodes.FatalConfig, "Wrapp.Packager module not found: set Paths.WrappPackagerModulePath");

        var dryRun = ctx.Options.DryRun || ctx.Config.Features.DryRun;
        if (!ctx.Options.Force && !dryRun && vs.StageDone(Name))
            return StageOutcome.Skip($"Already published: {string.Join(", ", vs.PublishIds.Select(kv => $"{kv.Key} = {kv.Value}"))}");

        IProgress<string> status = new Progress<string>(s => progress.Report(new StageEvent(e.Name, Name, StageKind.Progress, s)));
        status.Report(dryRun ? "Validating the publish (dry run)" : "Publishing to Intune");
        var tenants = e.Publish.Intune.Tenants.Where(t => !string.IsNullOrWhiteSpace(t)).ToArray();
        var previous = PreviousAppIds(ctx.State, vs.Version);
        var tenantParameters = TenantParameters(ctx.Config);
        var secrets = SecretsParameter(ctx.Config);
        var dpapiPath = DpapiPath(ctx.Config);
        var r = await _host.InvokeAsync(@"
param($Bundle, $TenantIds, $Validate, $Mode, $Supersede, $PreviousAppIds, $Tenants, $Secrets, $DpapiPath, $LookupPrevious, $LogPath)
$ErrorActionPreference = 'Stop'
$m = @{ Bundle = $Bundle; Mode = $Mode; PreviousAppIds = $PreviousAppIds; Supersede = [bool]$Supersede; Tenants = $Tenants; Secrets = $Secrets; DpapiPath = $DpapiPath }
if ($LookupPrevious) { $m['LookupPrevious'] = $true }
$null = Set-AlwaysBluePublishMode @m
$p = @{ Bundle = $Bundle; Target = 'Intune'; Tenants = $Tenants; Secrets = $Secrets; DpapiPath = $DpapiPath }
if ($TenantIds -and $TenantIds.Count -gt 0) { $p['TenantIds'] = [string[]]$TenantIds }
if ($LogPath) { $p['LogPath'] = $LogPath }   # Wrapp's own CMTrace log lands beside this run's log
if ($Validate) { $p['Validate'] = $true }
Publish-AlwaysBluePackage @p
", new Dictionary<string, object?>
        {
            ["Bundle"] = bundle, ["TenantIds"] = tenants.Length > 0 ? tenants : null, ["Validate"] = dryRun,
            ["Mode"] = e.Publish.Intune.Mode.ToString(), ["Supersede"] = e.Publish.Intune.Supersede, ["PreviousAppIds"] = previous,
            ["Tenants"] = tenantParameters, ["Secrets"] = secrets, ["DpapiPath"] = dpapiPath,
            ["LookupPrevious"] = NeedsPreviousLookup(e.Publish.Intune, previous),
            ["LogPath"] = ctx.RunLogFolder,
        }, status, ct).ConfigureAwait(false);
        foreach (var w in r.Warnings) ctx.Log.Warn($"{e.Name}: {w}", Name);
        if (r.HadErrors)
        {
            var ex = PsErrors.ToException(r, ErrorCodes.PublishGraph, "Publish-AlwaysBluePackage");
            // The app is already in every tenant that failed (an earlier run published it and stopped before recording it).
            // Recorded as published so later checks don't collide again; the ids are not known.
            if (ex.Code == ErrorCodes.PublishCollision && !dryRun)
            {
                ctx.Log.Warn($"{e.Name}: already in Intune, recorded as published: {ex.Message}", Name);
                vs.Stages[Name] = new StageRecord { Status = StageStatus.Succeeded, CompletedUtc = DateTimeOffset.UtcNow, Detail = "Already in Intune: " + ex.Message };
                return StageOutcome.Skip("Already in Intune: " + ex.Message);
            }
            throw ex;
        }
        var o = r.Output.LastOrDefault(x => x.Str("Status") is not null)
                ?? throw new AlwaysBlueException(ErrorClass.Publish, ErrorCodes.PublishGraph, "Publish-AlwaysBluePackage returned no result");

        var apps = o.Objects("Apps").Select(a => (Name: a.Str("Name") ?? "", Id: a.Str("Id"), Tenant: a.Str("TenantId") ?? "")).ToList();
        foreach (var log in o.Strings("LogFiles")) ctx.Job.SetDetail("Wrapp log", log);
        if (dryRun) return StageOutcome.Ok($"validated (dry run): {o.Str("Detail")}");

        foreach (var a in apps.Where(a => !string.IsNullOrWhiteSpace(a.Id)))
        {
            vs.PublishIds[PublishKey(a.Tenant, a.Name)] = a.Id!;
            ctx.Job.SetDetail($"Intune {a.Tenant}", $"{a.Name} ({a.Id})");
        }
        vs.Stages[Name] = new StageRecord { Status = StageStatus.Succeeded, CompletedUtc = DateTimeOffset.UtcNow, Detail = o.Str("Detail") };

        // Read-back: what Intune really has now (assignments, content version), best-effort: the publish stands either way.
        var published = apps.Where(a => !string.IsNullOrWhiteSpace(a.Id)).ToList();
        if (published.Count > 0)
        {
            status.Report("Reading the published app(s) back");
            await ReadBackAsync(ctx, vs, published, tenantParameters, secrets, dpapiPath, ct).ConfigureAwait(false);
        }
        return StageOutcome.Ok(o.Str("Detail"));
    }

    /// <summary>
    /// Publish-AlwaysBlueStoreApp's parameters for a Store app: what the Store says about it (the candidate), the
    /// policy's name, evaluation group and intent, and the tenants: the policy's, else every tenant in alwaysblue.json
    /// (a Store app has no bundle to route it). AB4007 when there is no tenant at all.
    /// </summary>
    public static Dictionary<string, object?> StoreParameters(AppRunContext ctx, bool dryRun)
    {
        var e = ctx.Entry;
        var c = ctx.Candidate ?? throw new InvalidOperationException("Publish needs a candidate from Discover");
        string? Raw(string key) => c.Raw.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;
        var tenants = e.Publish.Intune.Tenants.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).ToArray();
        if (tenants.Length == 0) tenants = ctx.Config.Tenants.Select(t => t.Key.Trim()).Where(k => k.Length > 0).ToArray();
        if (tenants.Length == 0)
            throw new AlwaysBlueException(ErrorClass.Validation, ErrorCodes.ValidationPublishRouting,
                "No tenant to publish the Store app to: add one to alwaysblue.json, or name it in Publish.Intune.Tenants");
        return new Dictionary<string, object?>
        {
            ["ProductId"] = Raw("PackageIdentifier") ?? e.Source.App.Trim(),
            ["DisplayName"] = string.IsNullOrWhiteSpace(e.DisplayName) ? Raw("PackageName") ?? e.Name : e.DisplayName,
            ["Publisher"] = c.Publisher ?? (string.IsNullOrWhiteSpace(e.Company) ? "" : e.Company),
            ["Description"] = Raw("Description") ?? "",
            ["InformationUrl"] = Raw("InformationUrl"),
            ["PrivacyUrl"] = Raw("PrivacyUrl"),
            ["IconUrl"] = Raw("IconUrl"),
            // A Store app declared per-user installs in the user's context; anything else system-wide.
            ["RunAsAccount"] = string.Equals(c.Scope, "user", StringComparison.OrdinalIgnoreCase) ? "user" : "system",
            ["TenantIds"] = tenants,
            ["AssignmentGroup"] = string.IsNullOrWhiteSpace(e.Assignment.EvaluationGroup) ? null : e.Assignment.EvaluationGroup.Trim(),
            ["Intent"] = string.Equals(e.Assignment.Intent, "required", StringComparison.OrdinalIgnoreCase) ? "required" : "available",
            ["AlwaysBlueId"] = e.AlwaysBlueId.ToString(),
            ["Version"] = c.Version,
            ["Tenants"] = TenantParameters(ctx.Config),
            ["Secrets"] = SecretsParameter(ctx.Config),
            ["DpapiPath"] = DpapiPath(ctx.Config),
            ["Validate"] = dryRun,
        };
    }

    /// <summary>
    /// A Store app: Publish-AlwaysBlueStoreApp adds it (once: an app with the same product ID is reused) and assigns the
    /// evaluation group. Nothing is packaged; Intune installs it from the Store and keeps it current.
    /// </summary>
    private async Task<StageOutcome> PublishStoreAppAsync(AppRunContext ctx, IProgress<StageEvent> progress, CancellationToken ct)
    {
        var e = ctx.Entry;
        var vs = ctx.VersionState;
        if (vs is null || ctx.Candidate is null) return StageOutcome.Skip("No Store app found to publish");
        var dryRun = ctx.Options.DryRun || ctx.Config.Features.DryRun;
        if (!ctx.Options.Force && !dryRun && vs.StageDone(Name))
            return StageOutcome.Skip($"Already in Intune: {string.Join(", ", vs.PublishIds.Select(kv => $"{kv.Key} = {kv.Value}"))}");

        IProgress<string> status = new Progress<string>(s => progress.Report(new StageEvent(e.Name, Name, StageKind.Progress, s)));
        status.Report(dryRun ? "Checking the Store app in Intune (dry run)" : "Adding the Store app to Intune");
        var r = await _host.InvokeAsync(@"
param($ProductId, $DisplayName, $Publisher, $Description, $InformationUrl, $PrivacyUrl, $IconUrl, $RunAsAccount, $TenantIds, $AssignmentGroup, $Intent, $AlwaysBlueId, $Version, $Tenants, $Secrets, $DpapiPath, $Validate)
$ErrorActionPreference = 'Stop'
$p = @{ ProductId = $ProductId; DisplayName = $DisplayName; Publisher = $Publisher; Description = $Description; RunAsAccount = $RunAsAccount
        TenantIds = [string[]]$TenantIds; Intent = $Intent; AlwaysBlueId = $AlwaysBlueId; Version = $Version; Tenants = $Tenants; Secrets = $Secrets; DpapiPath = $DpapiPath }
foreach ($k in 'InformationUrl', 'PrivacyUrl', 'IconUrl', 'AssignmentGroup') { $v = Get-Variable -Name $k -ValueOnly; if ($v) { $p[$k] = $v } }
if ($Validate) { $p['Validate'] = $true }
Publish-AlwaysBlueStoreApp @p
", StoreParameters(ctx, dryRun), status, ct).ConfigureAwait(false);
        foreach (var w in r.Warnings) ctx.Log.Warn($"{e.Name}: {w}", Name);
        if (r.HadErrors) throw PsErrors.ToException(r, ErrorCodes.PublishGraph, "Publish-AlwaysBlueStoreApp");
        var o = r.Output.LastOrDefault(x => x.Str("Status") is not null)
                ?? throw new AlwaysBlueException(ErrorClass.Publish, ErrorCodes.PublishGraph, "Publish-AlwaysBlueStoreApp returned no result");
        if (dryRun) return StageOutcome.Ok($"validated (dry run): {o.Str("Detail")}");

        foreach (var a in o.Objects("Apps"))
        {
            if (a.Str("Id") is not { Length: > 0 } id) continue;
            var tenant = a.Str("TenantId") ?? "";
            var name = a.Str("Name") ?? e.Name;
            vs.PublishIds[PublishKey(tenant, name)] = id;
            vs.Published[PublishKey(tenant, name)] = new PublishedAppRecord { TenantId = tenant, AppId = id, AppName = name, DisplayName = name, Version = ctx.Candidate.Version, ReadBackUtc = DateTimeOffset.UtcNow };
            ctx.Job.SetDetail($"Intune {tenant}", $"{name} ({id})");
        }
        vs.Stages[Name] = new StageRecord { Status = StageStatus.Succeeded, CompletedUtc = DateTimeOffset.UtcNow, Detail = o.Str("Detail") };
        ctx.State.CurrentVersion = ctx.Candidate.Version;
        return StageOutcome.Ok(o.Str("Detail"));
    }

    private async Task ReadBackAsync(AppRunContext ctx, VersionState vs, List<(string Name, string? Id, string Tenant)> apps,
        object[] tenantParameters, Hashtable secrets, string dpapiPath, CancellationToken ct)
    {
        var items = apps.Select(a => (object)new Hashtable(StringComparer.OrdinalIgnoreCase) { ["TenantId"] = a.Tenant, ["AppId"] = a.Id, ["AppName"] = a.Name }).ToArray();
        PsInvocationResult r;
        try
        {
            r = await _host.InvokeAsync(@"
param($Items, $Tenants, $Secrets, $DpapiPath)
$ErrorActionPreference = 'Stop'
foreach ($i in $Items) {
    $r = Get-AlwaysBluePublishedApp -TenantId $i.TenantId -AppId $i.AppId -Tenants $Tenants -Secrets $Secrets -DpapiPath $DpapiPath
    foreach ($a in @($r.Apps)) {
        [PSCustomObject]@{
            TenantId = $i.TenantId; AppName = $i.AppName; AppId = $a.Id; DisplayName = $a.DisplayName; Version = $a.Version
            AssignmentIds = @(@($a.Assignments) | ForEach-Object { $_.Id }); ContentVersion = $a.ContentVersion
        }
    }
}
", new Dictionary<string, object?> { ["Items"] = items, ["Tenants"] = tenantParameters, ["Secrets"] = secrets, ["DpapiPath"] = dpapiPath }, null, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            ctx.Log.Warn($"{ctx.Entry.Name}: read-back after the publish failed: {ex.Message}", Name);
            return;
        }
        foreach (var w in r.Warnings) ctx.Log.Warn($"{ctx.Entry.Name}: {w}", Name);
        if (r.HadErrors)
        {
            ctx.Log.Warn($"{ctx.Entry.Name}: read-back after the publish failed ({ErrorCodes.PublishReadBack}): {PsErrors.ToException(r, ErrorCodes.PublishReadBack, "Get-AlwaysBluePublishedApp").Message}", Name);
        }
        foreach (var p in r.Output.Where(x => x.Str("AppId") is not null))
        {
            var record = new PublishedAppRecord
            {
                TenantId = p.Str("TenantId") ?? "",
                AppId = p.Str("AppId") ?? "",
                AppName = p.Str("AppName") ?? "",
                DisplayName = p.Str("DisplayName"),
                Version = p.Str("Version"),
                AssignmentIds = p.Strings("AssignmentIds").Where(s => !string.IsNullOrWhiteSpace(s)).ToList(),
                ContentVersion = p.Str("ContentVersion"),
                ReadBackUtc = DateTimeOffset.UtcNow,
            };
            vs.Published[PublishKey(record.TenantId, record.AppName)] = record;
            ctx.Log.Info($"{ctx.Entry.Name}: {record.AppName} ({record.AppId}) in {record.TenantId}: {record.AssignmentIds.Count} assignment(s), content version {record.ContentVersion ?? "?"}", Name);
        }
    }
}
