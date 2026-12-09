// AlwaysBlue.Core: Package stage adapter: New-AlwaysBluePackage (Test-WrappConfig + IntuneWinAppUtil).
using System.Management.Automation;
using System.Security.Cryptography;
using System.Text.Json;
using AlwaysBlue.Catalog;
using AlwaysBlue.PowerShell;
using AlwaysBlue.Scheduling;
using AlwaysBlue.State;

namespace AlwaysBlue.Pipeline;

public sealed class PackageStage : IStage
{
    private readonly RunspaceHost _host;
    public string Name => StageNames.Package;

    public PackageStage(RunspaceHost host) => _host = host;

    public async Task<StageOutcome> ExecuteAsync(AppRunContext ctx, IProgress<StageEvent> progress, CancellationToken ct)
    {
        var e = ctx.Entry;
        if (!Sources.SourceKinds.Downloads(e.Source.Provider)) return StageOutcome.Skip("A Store app needs no package");
        if (!e.Packaging.Enabled) return StageOutcome.Skip("Packaging disabled for this app");
        if (e.Schedule.Paused) return StageOutcome.Skip("App is paused");
        if (ctx.BundlePath is null) return StageOutcome.Skip("No bundle to package");
        var vs = ctx.VersionState!;
        IProgress<string> status = new Progress<string>(s => progress.Report(new StageEvent(e.Name, Name, StageKind.Progress, s)));
        if (ctx.Config.Paths.ResolvedWrappPackagerModulePath is null)
            throw new AlwaysBlueException(ErrorClass.Fatal, ErrorCodes.FatalConfig, "Wrapp.Packager module not found: set Paths.WrappPackagerModulePath");

        var dryRun = ctx.Options.DryRun || ctx.Config.Features.DryRun;
        if (!ctx.Options.Force && !dryRun && vs.StageDone(Name) && vs.IntunewinPath is not null && File.Exists(vs.IntunewinPath))
        {
            ctx.IntunewinPath = vs.IntunewinPath;
            return StageOutcome.Skip($"Already wrapped: {vs.IntunewinPath}");
        }

        Directory.CreateDirectory(ctx.OutputPath);
        status.Report(dryRun ? "Validating (dry run)" : "Validating and wrapping");
        var r = await _host.InvokeAsync(@"
param($Bundle, $OutputPath, $Validate)
$ErrorActionPreference = 'Stop'
$p = @{ Bundle = $Bundle; OutputPath = $OutputPath }
if ($Validate) { $p['Validate'] = $true }
New-AlwaysBluePackage @p
", new Dictionary<string, object?> { ["Bundle"] = ctx.BundlePath, ["OutputPath"] = ctx.OutputPath, ["Validate"] = dryRun }, status, ct).ConfigureAwait(false);
        foreach (var w in r.Warnings) ctx.Log.Warn($"{e.Name}: {w}", Name);
        if (r.HadErrors) throw PsErrors.ToException(r, ErrorCodes.ValidationWrap, "New-AlwaysBluePackage");
        var o = r.Output.LastOrDefault(x => x.Str("Status") is not null)
                ?? throw new AlwaysBlueException(ErrorClass.Validation, ErrorCodes.ValidationWrap, "New-AlwaysBluePackage returned no result");
        foreach (var w in o.Strings("Warnings")) if (!string.IsNullOrWhiteSpace(w)) ctx.Log.Warn($"{e.Name}: Wrapp config warning: {w}", Name);
        var produced = o.Str("IntunewinPath");
        if (dryRun) return StageOutcome.Ok($"validated; wrap skipped (dry run) -> {produced}");
        if (produced is null || !File.Exists(produced))
            throw new AlwaysBlueException(ErrorClass.Validation, ErrorCodes.ValidationWrap, $"No .intunewin at {produced ?? "(none)"}");

        ctx.IntunewinPath = produced;
        vs.IntunewinPath = produced;
        vs.Stages[Name] = new StageRecord { Status = StageStatus.Succeeded, CompletedUtc = DateTimeOffset.UtcNow, Detail = produced };
        ctx.Job.SetDetail("Package", produced);
        return StageOutcome.Ok($"{Path.GetFileName(produced)} ({new FileInfo(produced).Length:N0} bytes)");
    }
}

