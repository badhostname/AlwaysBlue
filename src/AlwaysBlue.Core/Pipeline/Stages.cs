// AlwaysBlue.Core: the stage contract and the context an app's run carries
// through its stages. Stages are plain async functions over the context; the
// orchestrator owns ordering, isolation, resume and state.
using AlwaysBlue.Catalog;
using AlwaysBlue.Config;
using AlwaysBlue.Logging;
using AlwaysBlue.State;

namespace AlwaysBlue.Pipeline;

public static class StageNames
{
    public const string Discover = "Discover";
    public const string Acquire = "Acquire";
    /// <summary>Post-download, pre-wrap: the new bundle is assembled (upgrade from the previous version or the template, installer placed, catalog steps run).</summary>
    public const string Prepare = "Prepare";
    /// <summary>Validate the bundle with Wrapp (Test-WrappConfig) and wrap the .intunewin.</summary>
    public const string Package = "Package";
    public const string Publish = "Publish";
    public const string Notify = "Notify";

    public static readonly string[] Order = { Discover, Acquire, Prepare, Package, Publish, Notify };

    /// <summary>Discover, Acquire and Prepare only touch the network and the work folder and may overlap across apps; the rest queue through one gate because Wrapp.Packager keeps state in globals.</summary>
    public static bool IsParallel(string stage) => stage is Discover or Acquire or Prepare;
}

public enum StageKind { Start, Progress, Success, Fail, Skip }

/// <summary>The progress contract, shaped like Wrapp's Write-WrappStep objects so both sources render the same.</summary>
public sealed record StageEvent(string App, string Stage, StageKind Kind, string? Detail = null, int Percent = -1);

public enum StageOutcomeStatus { Succeeded, Skipped, Failed }

public sealed record StageOutcome(StageOutcomeStatus Status, string? Detail = null, AlwaysBlueException? Error = null)
{
    public static StageOutcome Ok(string? detail = null) => new(StageOutcomeStatus.Succeeded, detail);
    public static StageOutcome Skip(string detail) => new(StageOutcomeStatus.Skipped, detail);
    public static StageOutcome Failed(AlwaysBlueException error) => new(StageOutcomeStatus.Failed, error.Message, error);

    /// <summary>True when the pipeline should stop after this stage without it being a failure (nothing new, policy says no).</summary>
    public bool StopsPipeline { get; init; }

    /// <summary>Discover: the vendor now publishes a lower version than the one recorded (a rollback); nothing was taken.</summary>
    public bool IsDowngrade { get; init; }
}

public interface IStage
{
    string Name { get; }
    Task<StageOutcome> ExecuteAsync(AppRunContext ctx, IProgress<StageEvent> progress, CancellationToken ct);
}

public sealed class RunOptions
{
    /// <summary>Only these catalog names; null = every due app.</summary>
    public string[]? Names { get; init; }
    /// <summary>Ignore schedules and recorded stage completions.</summary>
    public bool Force { get; init; }
    /// <summary>Stop after this stage (Discover, Acquire, Prepare, Package, Publish, Notify).</summary>
    public string? StopAfter { get; init; }
    /// <summary>
    /// Start at this stage (Acquire, Prepare, Package or Publish) instead of Discover, for the named apps only: the
    /// version comes from the state (<see cref="Version"/>, else the current one) and what earlier stages recorded
    /// (the verified download, the bundle) is loaded from disk and checked. The stages from here on run again even
    /// when they finished before. "Rebuild the bundle", "publish this version".
    /// </summary>
    public string? StartAt { get; init; }
    /// <summary>With <see cref="StartAt"/>: the recorded version to work on; null = the app's current version.</summary>
    public string? Version { get; init; }
    /// <summary>Log what would happen; never write to Intune, ConfigMgr or SMTP.</summary>
    public bool DryRun { get; init; }
    public string RunId { get; init; } = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6];

    /// <summary>The stages StartAt may name: everything after Discover and before Notify.</summary>
    public static readonly string[] StartAtStages = { StageNames.Acquire, StageNames.Prepare, StageNames.Package, StageNames.Publish };

    /// <summary>What is wrong with these options, or null.</summary>
    public string? Problem()
    {
        if (StopAfter is not null && !StageNames.Order.Contains(StopAfter, StringComparer.OrdinalIgnoreCase))
            return $"StopAfter must be one of {string.Join(", ", StageNames.Order)}";
        if (StartAt is null) return Version is null ? null : "Version needs StartAt (a stage to start from)";
        if (!StartAtStages.Contains(StartAt, StringComparer.OrdinalIgnoreCase))
            return $"StartAt must be one of {string.Join(", ", StartAtStages)}";
        if (Names is not { Length: > 0 }) return "StartAt needs the app's name: the version comes from its state";
        if (StopAfter is not null && Array.IndexOf(StageNames.Order, StopAfter) < Array.IndexOf(StageNames.Order, StartAt))
            return $"StopAfter {StopAfter} comes before StartAt {StartAt}";
        return null;
    }

    /// <summary>The same options with Force on: a run that starts at a stage redoes it.</summary>
    public RunOptions Forced() => Force ? this : new RunOptions { Names = Names, Force = true, StopAfter = StopAfter, StartAt = StartAt, Version = Version, DryRun = DryRun, RunId = RunId };
}

/// <summary>What one app's run knows. Stages read and extend it; the orchestrator persists the state at the end.</summary>
public sealed class AppRunContext
{
    public required CatalogEntry Entry { get; init; }
    public required AppState State { get; init; }
    public required AlwaysBlueConfig Config { get; init; }
    public required RunOptions Options { get; init; }
    public required IAbLog Log { get; init; }
    public required IJobHandle Job { get; init; }

    /// <summary>The version the Discover stage chose, or null when nothing newer exists.</summary>
    public VersionCandidate? Candidate { get; set; }

    /// <summary>The state record for the chosen version, created by Discover.</summary>
    public VersionState? VersionState { get; set; }

    /// <summary>The verified download, set by Acquire.</summary>
    public DownloadArtifact? Artifact { get; set; }

    /// <summary>The new version's bundle, set by Prepare.</summary>
    public string? BundlePath { get; set; }

    /// <summary>The previous version's bundle this one was upgraded from, when there was one.</summary>
    public string? PreviousBundlePath { get; set; }

    public string? IntunewinPath { get; set; }

    /// <summary>This run's log folder (Logs\&lt;RunId&gt;), where Wrapp's own log goes too; null when it could not be opened.</summary>
    public string? RunLogFolder { get; init; }
    /// <summary>Versions a technician pinned as skipped (PinStore); Discover adds them to Select's Ignore.</summary>
    public IReadOnlyList<string> SkippedVersions { get; init; } = Array.Empty<string>();

    /// <summary>The release age in effect: the policy's or Scheduling.MinReleaseAgeDays, whichever is larger.</summary>
    public int MinReleaseAgeDays => Math.Max(Entry.Source.MinReleaseAgeDays, Config.Scheduling.MinReleaseAgeDays);

    public string WorkPath => Path.Combine(Config.Paths.ResolvedDataRoot, "Work");
    public string DownloadsPath => Path.Combine(WorkPath, "Downloads", Entry.Name);
    public string BundlesPath => Path.Combine(WorkPath, "Bundles", Entry.Name);
    public string StagingPath => Path.Combine(WorkPath, "Staging", Entry.Name);
    public string OutputPath => Path.Combine(WorkPath, "Output", Entry.Name);
}

/// <summary>A provider's answer, normalized. Raw holds every property the app function returned.</summary>
public sealed class VersionCandidate
{
    public required string Version { get; init; }
    /// <summary>The source's own version string when <see cref="Version"/> was read from inside the download instead (VersionState.SourceVersion).</summary>
    public string? SourceVersion { get; init; }
    public required string Uri { get; init; }
    public string? Filename { get; init; }
    public string? Sha256 { get; init; }
    public long? Size { get; init; }
    public string? Architecture { get; init; }
    public string? Channel { get; init; }
    public string? Type { get; init; }
    public string? Language { get; init; }
    public string? Platform { get; init; }
    public string? Release { get; init; }
    public DateTimeOffset? Date { get; init; }
    /// <summary>machine or user when the source says (winget does); empty when the installer does not declare one.</summary>
    public string? Scope { get; init; }
    /// <summary>The installer technology when the source names it (winget: wix, nullsoft, inno, burn...); Type stays the file type.</summary>
    public string? InstallerType { get; init; }
    public string? Publisher { get; init; }
    /// <summary>Where the source describes this version (the winget-pkgs folder), for a technician to check.</summary>
    public string? ManifestUrl { get; init; }
    public required string Provider { get; init; }
    public DateTimeOffset DiscoveredAt { get; init; } = DateTimeOffset.UtcNow;
    public IReadOnlyDictionary<string, string?> Raw { get; init; } = new Dictionary<string, string?>();

    public string EffectiveFilename
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Filename)) return Filename;
            try { return Path.GetFileName(new Uri(Uri).LocalPath); }
            catch (UriFormatException) { return Path.GetFileName(Uri); }
        }
    }
}

public sealed class DownloadArtifact
{
    public required string Path { get; init; }
    public required string Sha256 { get; init; }
    public required long Size { get; init; }
    public string? SignatureStatus { get; init; }
    public string? Signer { get; init; }
    public string? SignerThumbprint { get; init; }
    public string? ProductCode { get; init; }
    public string? ProductVersion { get; init; }
}
