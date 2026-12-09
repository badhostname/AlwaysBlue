// AlwaysBlue.Core: what the state store remembers between runs. One AppState
// per catalog entry, one RunRecord per run.
using System.Text.Json.Serialization;

namespace AlwaysBlue.State;

public enum StageStatus { Pending, Succeeded, Failed, Skipped }

public sealed class StageRecord
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public StageStatus Status { get; set; } = StageStatus.Pending;
    public DateTimeOffset? CompletedUtc { get; set; }
    public string? Detail { get; set; }
    public string? ErrorCode { get; set; }
    public string? Error { get; set; }
}

/// <summary>Everything recorded about one version of one app, keyed by its raw version string.</summary>
public sealed class VersionState
{
    public string Version { get; set; } = string.Empty;
    public string? DotVersion { get; set; }
    /// <summary>
    /// What the source called this version when the real one was read from inside the download (a policy check with
    /// OnMismatch Adopt): a date stamp, a build number, a wrong version. Discover treats the source saying this
    /// again as "Same". Null when the source's version is the version.
    /// </summary>
    public string? SourceVersion { get; set; }
    public string? Uri { get; set; }
    public string? Filename { get; set; }
    public string? Sha256 { get; set; }
    public long? Size { get; set; }
    public string? Signer { get; set; }
    public string? SignerThumbprint { get; set; }
    public string? ProductCode { get; set; }
    public DateTimeOffset DiscoveredUtc { get; set; }
    public string? DownloadPath { get; set; }
    public string? BundlePath { get; set; }
    public string? IntunewinPath { get; set; }
    public Dictionary<string, StageRecord> Stages { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> PublishIds { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What the read-back after a publish found in the tenant, keyed like PublishIds (Intune:&lt;tenant id&gt;:&lt;app name&gt;).</summary>
    public Dictionary<string, PublishedAppRecord> Published { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Notification event (NewVersion, Packaged, Downgrade:&lt;version&gt; ...) -> when it was sent, so a resumed run never resends.</summary>
    public Dictionary<string, DateTimeOffset> Notified { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Evaluation: who is looking at this version (UPNs), since when, where they are, and their notes.</summary>
    public List<string> AssignedTo { get; set; } = new();
    public DateTimeOffset? AssignedAt { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public EvaluationStatus? EvaluationStatus { get; set; }
    public string? EvaluationNotes { get; set; }
    /// <summary>When the last EvaluationReminder went out; null until one has.</summary>
    public DateTimeOffset? LastReminderUtc { get; set; }

    /// <summary>
    /// Every time the download was proven: the first download, a re-verification, a reuse, a repair (fetched again
    /// after the file went missing or changed), a rebuild (state recovered from the record beside the file).
    /// The latest also sits in Sha256, Size and Signer. Newest last; capped at <see cref="MaxVerifications"/>.
    /// </summary>
    public List<VerificationRecord> Verifications { get; set; } = new();

    public const int MaxVerifications = 50;

    public void AddVerification(VerificationRecord record)
    {
        Verifications.Add(record);
        if (Verifications.Count > MaxVerifications) Verifications.RemoveRange(0, Verifications.Count - MaxVerifications);
    }

    public bool StageDone(string stage) => Stages.TryGetValue(stage, out var r) && r.Status == StageStatus.Succeeded;
}

/// <summary>One proof of a version's download: when, the hash and size found, who signed it, which run, and how it came to be checked.</summary>
public sealed class VerificationRecord
{
    public DateTimeOffset Utc { get; set; }
    public string Sha256 { get; set; } = string.Empty;
    public long Size { get; set; }
    public string? Signer { get; set; }
    public string? RunId { get; set; }
    public string Host { get; set; } = Environment.MachineName;
    /// <summary>Downloaded, Reverified, Reused, Repaired (fetched again after the file went missing or changed) or Rebuilt (state recovered from the record beside the file).</summary>
    public string How { get; set; } = "Downloaded";
}

/// <summary>One published Intune app as Get-AlwaysBluePublishedApp read it back right after the publish.</summary>
public sealed class PublishedAppRecord
{
    public string TenantId { get; set; } = string.Empty;
    public string AppId { get; set; } = string.Empty;
    /// <summary>The package's AppName in the bundle (the PublishIds key part).</summary>
    public string AppName { get; set; } = string.Empty;
    public string? DisplayName { get; set; }
    /// <summary>Intune's displayVersion.</summary>
    public string? Version { get; set; }
    public List<string> AssignmentIds { get; set; } = new();
    /// <summary>Intune's committedContentVersion.</summary>
    public string? ContentVersion { get; set; }
    public DateTimeOffset ReadBackUtc { get; set; }
}

public sealed class AppState
{
    public string Name { get; set; } = string.Empty;
    public Guid AlwaysBlueId { get; set; }

    /// <summary>The newest version that passed acquisition (verified on disk). Null until one has.</summary>
    public string? CurrentVersion { get; set; }

    /// <summary>The newest version the provider reported, verified or not.</summary>
    public string? LastSeenVersion { get; set; }

    public DateTimeOffset? LastCheckUtc { get; set; }
    public DateTimeOffset? NextCheckUtc { get; set; }
    public int ConsecutiveFailures { get; set; }
    public bool Degraded { get; set; }
    public string? LastErrorStage { get; set; }
    public string? LastErrorCode { get; set; }
    public string? LastError { get; set; }
    public string? LastRunId { get; set; }

    /// <summary>When the last scheduled run of this app started. Written before the run; put back when the run fails, so the slot can be retried.</summary>
    public DateTimeOffset? LastRunUtc { get; set; }

    /// <summary>
    /// The run working on this app right now (its RunId), written with LastRunUtc before the stages start and cleared
    /// when the app's run ends. Still set when no run is alive: that run crashed, and the next run puts
    /// <see cref="PreviousRunUtc"/> back and counts the crash against <see cref="RunSlotUtc"/> so the slot is retried.
    /// </summary>
    public string? RunInProgress { get; set; }
    public DateTimeOffset? PreviousRunUtc { get; set; }
    public DateTimeOffset? RunSlotUtc { get; set; }

    /// <summary>When a run of this app last ended without failing (a new version or nothing new).</summary>
    public DateTimeOffset? LastSuccessUtc { get; set; }

    /// <summary>The last failure, kept after later successes (LastError* clear on success; this does not).</summary>
    public FailureRecord? LastFailure { get; set; }

    /// <summary>The slot (or interval due time) the current run of failures counts against.</summary>
    public DateTimeOffset? RetrySlotUtc { get; set; }

    /// <summary>Failures in RetrySlotUtc: the first try and two retries 15 minutes apart, then the app waits for its next slot (at once after an integrity or validation failure).</summary>
    public int SlotFailures { get; set; }

    public Dictionary<string, VersionState> Versions { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public VersionState GetOrAddVersion(string version)
    {
        if (!Versions.TryGetValue(version, out var v))
        {
            v = new VersionState { Version = version, DiscoveredUtc = DateTimeOffset.UtcNow };
            Versions[version] = v;
        }
        return v;
    }
}

/// <summary>One failed run of an app: when, where, what.</summary>
public sealed class FailureRecord
{
    public DateTimeOffset Utc { get; set; }
    public string? RunId { get; set; }
    public string? Version { get; set; }
    public string? Stage { get; set; }
    public string? Code { get; set; }
    public string? Message { get; set; }
}

public enum AppOutcome { Succeeded, NothingNew, Skipped, Failed, Stopped }

public sealed class AppRunSummary
{
    public string Name { get; set; } = string.Empty;
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AppOutcome Outcome { get; set; }
    public string? Version { get; set; }
    public string? Detail { get; set; }
    public string? FailedStage { get; set; }
    public string? ErrorCode { get; set; }
    public string? Error { get; set; }
    public Dictionary<string, StageStatus> Stages { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public TimeSpan Duration { get; set; }
    /// <summary>The verified download this run used (Work\Downloads\&lt;app&gt;\&lt;version&gt;), the prepared bundle, the .intunewin.</summary>
    public string? DownloadPath { get; set; }
    public string? BundlePath { get; set; }
    public string? PackagePath { get; set; }
}

public sealed class RunRecord
{
    public string RunId { get; set; } = string.Empty;
    public DateTimeOffset StartedUtc { get; set; }
    public DateTimeOffset? EndedUtc { get; set; }
    public string Host { get; set; } = Environment.MachineName;
    public string User { get; set; } = Environment.UserName;
    public bool DryRun { get; set; }
    public List<AppRunSummary> Apps { get; set; } = new();
    public List<string> Notes { get; set; } = new();

    /// <summary>Set when the run itself could not proceed (lock held, config invalid, PowerShell host failed).</summary>
    public string? FatalError { get; set; }

    public int Succeeded => Apps.Count(a => a.Outcome == AppOutcome.Succeeded);
    public int NothingNew => Apps.Count(a => a.Outcome == AppOutcome.NothingNew);
    public int Failed => Apps.Count(a => a.Outcome == AppOutcome.Failed);
    public int Skipped => Apps.Count(a => a.Outcome is AppOutcome.Skipped or AppOutcome.Stopped);

    /// <summary>0 = all apps succeeded or had nothing new, 1 = at least one app failed, 2 = the run itself could not start.</summary>
    public int ExitCode => FatalError is not null ? 2 : Failed > 0 ? 1 : 0;
}
