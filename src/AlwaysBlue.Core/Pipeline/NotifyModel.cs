// AlwaysBlue.Core: the notification events and the model each mail template
// is rendered from. The model is a flat dictionary of strings plus lists for
// the template's {{#each}} blocks; the template files under
// modules/AlwaysBlue.Pipeline/Templates/Mail document the tokens.
using AlwaysBlue.Catalog;
using AlwaysBlue.Sources;
using AlwaysBlue.State;

namespace AlwaysBlue.Pipeline;

public static class NotifyEvents
{
    /// <summary>Publish succeeded: the version is in the evaluation ring.</summary>
    public const string NewVersion = "NewVersion";
    /// <summary>Packaged, and publishing is off for the app: the .intunewin is waiting.</summary>
    public const string Packaged = "Packaged";
    /// <summary>A stage failed.</summary>
    public const string Failure = "Failure";
    /// <summary>AB3xxx: the download is quarantined.</summary>
    public const string IntegrityFailure = "IntegrityFailure";
    /// <summary>Three consecutive provider failures.</summary>
    public const string ProviderDegraded = "ProviderDegraded";
    /// <summary>The vendor published a version lower than the one recorded.</summary>
    public const string Downgrade = "Downgrade";
    /// <summary>Still Pending or InProgress after Notify.ReminderDays.</summary>
    public const string EvaluationReminder = "EvaluationReminder";
    /// <summary>End of a run that did something.</summary>
    public const string RunSummary = "RunSummary";

    /// <summary>The events a catalog entry may list in Notify.On.</summary>
    public static readonly string[] AppEvents = { NewVersion, Packaged, Failure, IntegrityFailure, ProviderDegraded, Downgrade, EvaluationReminder };
    public static readonly string[] All = { NewVersion, Packaged, Failure, IntegrityFailure, ProviderDegraded, Downgrade, EvaluationReminder, RunSummary };

    public static bool IsAppEvent(string? name) => name is not null && AppEvents.Contains(name, StringComparer.OrdinalIgnoreCase);
}

/// <summary>Builds the template model for each event from what the run knows.</summary>
public static class NotifyModel
{
    public const string AdminCenterAppUrl = "https://intune.microsoft.com/#view/Microsoft_Intune_Apps/SettingsMenu/~/0/appId/";
    private const string TimeFormat = "yyyy-MM-dd HH:mm 'UTC'";

    public static string AssignCommand(string app, string version) => $"AlwaysBlueService evaluate --name {app} --version {version} --assign me";

    public static string Time(DateTimeOffset? t) => t is null ? "" : t.Value.ToUniversalTime().ToString(TimeFormat, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The newest other version that passed acquisition, or null for a first version.</summary>
    public static string? PreviousVersion(AppState state, string version)
        => state.Versions.Values
            .Where(v => !string.Equals(v.Version, version, StringComparison.OrdinalIgnoreCase) && v.StageDone(StageNames.Acquire))
            .OrderByDescending(v => v.DiscoveredUtc)
            .FirstOrDefault()?.Version;

    /// <summary>One row per Intune app this version was published as: Tenant, Name, Id, Url (the admin center's app page).</summary>
    public static List<Dictionary<string, object?>> IntuneApps(VersionState? vs)
    {
        var rows = new List<Dictionary<string, object?>>();
        if (vs is null) return rows;
        foreach (var (key, id) in vs.PublishIds.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            var parts = key.Split(':', 3);
            if (parts.Length != 3 || !string.Equals(parts[0], "Intune", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(id)) continue;
            rows.Add(Row(("Tenant", parts[1]), ("Name", parts[2]), ("Id", id), ("Url", AdminCenterAppUrl + id)));
        }
        return rows;
    }

    private static Dictionary<string, object?> Row(params (string Key, object? Value)[] values)
    {
        var d = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in values) d[k] = v;
        return d;
    }

    /// <summary>The tokens every app event shares: the app, the version, where its files are, who evaluates it.</summary>
    public static Dictionary<string, object?> ForApp(CatalogEntry entry, AppState state, VersionState? vs, DownloadArtifact? artifact, VersionCandidate? candidate, string? bundlePath, string? packagePath, string? runId)
    {
        var version = vs?.Version ?? candidate?.Version ?? state.LastSeenVersion ?? "";
        var m = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["App"] = entry.Name,
            ["DisplayName"] = string.IsNullOrWhiteSpace(entry.DisplayName) ? entry.Name : entry.DisplayName,
            ["Company"] = entry.Company,
            ["Version"] = version,
            ["DotVersion"] = vs?.DotVersion ?? version,
            ["PreviousVersion"] = (version.Length > 0 ? PreviousVersion(state, version) : state.CurrentVersion) ?? "(none)",
            ["Provider"] = candidate?.Provider ?? SourceKinds.For(entry.Source.Provider).DiscoverCommand,
            ["SourceApp"] = entry.Source.App,
            ["DiscoveredUtc"] = Time(vs?.DiscoveredUtc ?? candidate?.DiscoveredAt),
            ["Uri"] = vs?.Uri ?? candidate?.Uri ?? "",
            ["Sha256"] = artifact?.Sha256 ?? vs?.Sha256 ?? candidate?.Sha256 ?? "(not provided)",
            ["Signer"] = artifact?.Signer ?? vs?.Signer ?? "(unsigned or not checked)",
            ["Size"] = (artifact?.Size ?? vs?.Size ?? candidate?.Size) is { } size ? $"{size:N0} bytes" : "",
            ["DownloadPath"] = artifact?.Path ?? vs?.DownloadPath ?? "",
            ["BundlePath"] = bundlePath ?? vs?.BundlePath ?? "",
            ["PackagePath"] = packagePath ?? vs?.IntunewinPath ?? "",
            ["EvaluationGroup"] = entry.Assignment.EvaluationGroup ?? "(none)",
            ["Intent"] = entry.Assignment.Intent,
            ["AssignedTo"] = vs is { AssignedTo.Count: > 0 } ? string.Join(", ", vs.AssignedTo) : entry.Notify.AssignTo.Count > 0 ? string.Join(", ", entry.Notify.AssignTo) : "(nobody yet)",
            ["EvaluationStatus"] = vs?.EvaluationStatus?.ToString() ?? "Pending",
            ["AssignCommand"] = AssignCommand(entry.Name, version),
            ["Steps"] = entry.Evaluation.Steps.ToList(),
            ["IntuneApps"] = IntuneApps(vs),
            ["RunId"] = runId ?? "",
            ["Host"] = Environment.MachineName,
            ["Now"] = Time(DateTimeOffset.UtcNow),
        };
        return m;
    }

    public static Dictionary<string, object?> ForFailure(AppRunContext ctx, AlwaysBlueException ex, string stage, string? quarantinePath)
    {
        var m = ForApp(ctx.Entry, ctx.State, ctx.VersionState, ctx.Artifact, ctx.Candidate, ctx.BundlePath, ctx.IntunewinPath, ctx.Options.RunId);
        m["Stage"] = stage;
        m["ErrorCode"] = ex.Code;
        m["ErrorClass"] = ex.Class.ToString();
        m["Error"] = ex.Message;
        m["ConsecutiveFailures"] = ctx.State.ConsecutiveFailures.ToString();
        m["QuarantinePath"] = quarantinePath ?? "";
        m["LogPath"] = Path.Combine(ctx.Config.Paths.LogsPath, "AlwaysBlue.log");
        return m;
    }

    public static Dictionary<string, object?> ForDowngrade(AppRunContext ctx, string? detail)
    {
        var m = ForApp(ctx.Entry, ctx.State, null, null, null, null, null, ctx.Options.RunId);
        m["Version"] = ctx.State.CurrentVersion ?? "";
        m["CurrentVersion"] = ctx.State.CurrentVersion ?? "(none)";
        m["ReportedVersion"] = ctx.State.LastSeenVersion ?? "";
        m["Reason"] = detail ?? "";
        return m;
    }

    public static Dictionary<string, object?> ForReminder(CatalogEntry entry, AppState state, VersionState vs, DateTimeOffset now)
    {
        var m = ForApp(entry, state, vs, null, null, null, null, null);
        var since = vs.Notified.TryGetValue(NotifyEvents.NewVersion, out var t) ? t : vs.DiscoveredUtc;
        m["NotifiedUtc"] = Time(since);
        m["DaysPending"] = ((int)Math.Floor((now - since).TotalDays)).ToString();
        m["EvaluationNotes"] = vs.EvaluationNotes ?? "";
        return m;
    }

    public static Dictionary<string, object?> ForRun(RunRecord run)
    {
        var apps = run.Apps.Select(a => Row(
            ("Name", a.Name),
            ("Outcome", a.Outcome.ToString()),
            ("Version", a.Version ?? ""),
            ("Detail", a.Outcome == AppOutcome.Failed ? $"{a.FailedStage} [{a.ErrorCode}] {a.Error}" : a.Detail ?? ""))).ToList();
        return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["RunId"] = run.RunId,
            ["Host"] = run.Host,
            ["User"] = run.User,
            ["StartedUtc"] = Time(run.StartedUtc),
            ["EndedUtc"] = Time(run.EndedUtc),
            ["Duration"] = run.EndedUtc is null ? "" : (run.EndedUtc.Value - run.StartedUtc).ToString(@"hh\:mm\:ss"),
            ["DryRun"] = run.DryRun ? "yes" : "no",
            ["Total"] = run.Apps.Count.ToString(),
            ["Succeeded"] = run.Succeeded.ToString(),
            ["NothingNew"] = run.NothingNew.ToString(),
            ["Failed"] = run.Failed.ToString(),
            ["Skipped"] = run.Skipped.ToString(),
            ["Apps"] = apps,
            ["Updated"] = apps.Where(a => string.Equals(a["Outcome"] as string, nameof(AppOutcome.Succeeded))).ToList(),
            ["Failures"] = apps.Where(a => string.Equals(a["Outcome"] as string, nameof(AppOutcome.Failed))).ToList(),
            ["Notes"] = run.Notes.ToList(),
            ["FatalError"] = run.FatalError ?? "",
            ["Now"] = Time(DateTimeOffset.UtcNow),
        };
    }
}
