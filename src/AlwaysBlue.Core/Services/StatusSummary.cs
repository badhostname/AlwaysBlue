// AlwaysBlue.Core: one status for the whole of AlwaysBlue, by priority, with
// the counts behind it - what Home's status card, the tray icon and
// `AlwaysBlueService status` say. Pure: the same apps give the same answer.
using AlwaysBlue.Catalog;
using AlwaysBlue.State;

namespace AlwaysBlue.Services;

/// <summary>From the most to the least pressing.</summary>
public enum OverallStatus
{
    /// <summary>A run is going.</summary>
    Running,
    /// <summary>At least one enabled app failed its last run or is Degraded.</summary>
    Failed,
    /// <summary>Published versions wait for their evaluation.</summary>
    AwaitingEvaluation,
    /// <summary>A newer version was found and not taken yet (too young, paused, pinned, or not run to the end).</summary>
    NewVersion,
    /// <summary>Nothing needs anyone.</summary>
    Idle,
}

public sealed record StatusSummary(
    OverallStatus Status, string Title, string Detail,
    int Running, int Failed, int Awaiting, int NewVersions, int Pinned, int Enabled)
{
    /// <summary>The word a StatusBadge shows for it.</summary>
    public string Word => Status switch
    {
        OverallStatus.Running => "Running",
        OverallStatus.Failed => "Failed",
        OverallStatus.AwaitingEvaluation => "Awaiting evaluation",
        OverallStatus.NewVersion => "New version",
        _ => "Up to date",
    };

    /// <summary>
    /// The summary of these apps. <paramref name="running"/> is how many runs or app jobs go now (0 = none);
    /// <paramref name="pins"/> the PinStore's rules by app.
    /// </summary>
    public static StatusSummary Compute(IEnumerable<CatalogEntry> policies, IReadOnlyDictionary<string, AppState> states,
        int running, IReadOnlyDictionary<string, List<PinRule>>? pins, DateTimeOffset nowUtc)
    {
        var enabled = policies.Where(p => p.Enabled).ToList();
        AppState StateOf(CatalogEntry p) => states.TryGetValue(p.Name, out var s) ? s : new AppState { Name = p.Name };

        var failed = enabled.Count(p => StateOf(p) is { } s && (s.LastErrorCode is not null || s.Degraded));
        var awaiting = states.Values.Sum(s => s.Versions.Values.Count(v => v.EvaluationStatus is EvaluationStatus.Pending or EvaluationStatus.InProgress));
        var newVersions = enabled.Count(p => StateOf(p) is { LastSeenVersion: { } seen } s && s.LastErrorCode is null
                                             && !string.Equals(seen, s.CurrentVersion, StringComparison.OrdinalIgnoreCase));
        var pinned = enabled.Count(p => pins is not null && pins.TryGetValue(p.Name, out var r) && PinRules.Evaluate(r).Any(nowUtc));

        string Plural(int n, string one, string many) => n == 1 ? one : many;
        var (status, title) =
            running > 0 ? (OverallStatus.Running, $"{running} {Plural(running, "job", "jobs")} running")
            : failed > 0 ? (OverallStatus.Failed, $"{failed} {Plural(failed, "app needs", "apps need")} attention")
            : awaiting > 0 ? (OverallStatus.AwaitingEvaluation, $"{awaiting} {Plural(awaiting, "version awaits", "versions await")} evaluation")
            : newVersions > 0 ? (OverallStatus.NewVersion, $"{newVersions} new {Plural(newVersions, "version", "versions")} not taken yet")
            : (OverallStatus.Idle, enabled.Count == 0 ? "No apps enabled yet" : "Everything is up to date");

        var parts = new List<string>();
        if (failed > 0 && status != OverallStatus.Failed) parts.Add($"{failed} failed");
        if (awaiting > 0 && status != OverallStatus.AwaitingEvaluation) parts.Add($"{awaiting} awaiting evaluation");
        if (newVersions > 0 && status != OverallStatus.NewVersion) parts.Add($"{newVersions} new {Plural(newVersions, "version", "versions")} waiting");
        if (pinned > 0) parts.Add($"{pinned} pinned");
        parts.Add($"{enabled.Count} enabled");
        return new StatusSummary(status, title, string.Join(" · ", parts), running, failed, awaiting, newVersions, pinned, enabled.Count);
    }
}
