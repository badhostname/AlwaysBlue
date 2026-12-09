// AlwaysBlue.Core: the Activity dashboard's numbers - for every app policy, the
// version it is on, when it was taken, the newest version found and how far each
// version went (found, downloaded, bundled, packaged, published), the versions
// passed over; a timeline of those steps across apps; one digest per run; and
// the totals of a period. Pure: it reads the policies, the app states, the run
// records and the pins it is given, so Home, the Activity view, the CLI and the
// tests compute the same thing.
using AlwaysBlue.Catalog;
using AlwaysBlue.Pipeline;
using AlwaysBlue.State;

namespace AlwaysBlue.Services;

/// <summary>The steps a version goes through, in order. Each is a stage of a run that finished with this version.</summary>
public enum Milestone { Found, Downloaded, Bundled, Packaged, Published }

/// <summary>Where a version stands at one milestone.</summary>
public enum MarkState
{
    /// <summary>Not reached (yet).</summary>
    None,
    /// <summary>Reached, at <see cref="MilestoneMark.Utc"/>.</summary>
    Done,
    /// <summary>The stage failed for this version.</summary>
    Failed,
    /// <summary>The stage was skipped: the policy does not package or publish, the app was paused, nothing to do.</summary>
    Off,
}

public sealed record MilestoneMark(Milestone Milestone, MarkState State, DateTimeOffset? Utc, string? Detail);

/// <summary>The period the totals and the timeline cover.</summary>
public enum ActivityPeriod { Day, Week, Month, Quarter, All }

/// <summary>One version of one app and how far it went.</summary>
public sealed class VersionActivity
{
    public required string App { get; init; }
    public required string Version { get; init; }
    public DateTimeOffset FoundUtc { get; init; }
    public required IReadOnlyList<MilestoneMark> Marks { get; init; }
    /// <summary>The app's current version (the newest one downloaded and verified).</summary>
    public bool IsCurrent { get; init; }
    /// <summary>Never downloaded, and a version found after it was: it was passed over.</summary>
    public bool Skipped { get; init; }
    /// <summary>Held back by a pin (AlwaysBlueService pin, the policy's Hold back card).</summary>
    public bool Held { get; init; }
    public EvaluationStatus? Evaluation { get; init; }

    /// <summary>The last milestone reached; Found at least.</summary>
    public Milestone Furthest => Marks.LastOrDefault(m => m.State == MarkState.Done)?.Milestone ?? Milestone.Found;

    /// <summary>The milestone that failed, when one did.</summary>
    public MilestoneMark? Failure => Marks.FirstOrDefault(m => m.State == MarkState.Failed);

    public MilestoneMark Mark(Milestone m) => Marks[(int)m];
}

/// <summary>One app policy's story: what it is on, since when, what was found, what was passed over.</summary>
public sealed class AppActivity
{
    public required string Name { get; init; }
    public required string DisplayName { get; init; }
    public bool Enabled { get; init; }
    public string? Source { get; init; }
    /// <summary>A run has worked on this app at least once (there is a state).</summary>
    public bool HasRun { get; init; }

    public string? CurrentVersion { get; init; }
    /// <summary>When the current version was downloaded and verified: the app's last update.</summary>
    public DateTimeOffset? UpdatedUtc { get; init; }
    public string? LatestVersion { get; init; }
    /// <summary>When the newest version was first found.</summary>
    public DateTimeOffset? LatestFoundUtc { get; init; }
    /// <summary>The last check found a newer version than the current one, not taken yet (StatusSummary's rule).</summary>
    public bool NewVersionWaiting { get; init; }
    public DateTimeOffset? LastCheckUtc { get; init; }
    public DateTimeOffset? NextCheckUtc { get; init; }
    public FailureRecord? LastFailure { get; init; }
    /// <summary>The last run of this app failed and nothing has succeeded since.</summary>
    public bool Failing { get; init; }
    /// <summary>"Held: every version until Dec 1" when a pin holds the app, else null.</summary>
    public string? HoldText { get; init; }
    /// <summary>The policy file has a validation error: runs skip the app until it is fixed (its history still shows).</summary>
    public bool Invalid { get; init; }

    /// <summary>Every version found, newest first.</summary>
    public required IReadOnlyList<VersionActivity> Versions { get; init; }
    public IReadOnlyList<VersionActivity> SkippedVersions => Versions.Where(v => v.Skipped).ToList();

    /// <summary>The current version's steps (the newest version's when none is current yet).</summary>
    public VersionActivity? Current => Versions.FirstOrDefault(v => v.IsCurrent) ?? Versions.FirstOrDefault();

    /// <summary>One word for the table: Invalid, Disabled, Never run, Failed, Pinned, New version, Up to date.</summary>
    public string Status =>
        Invalid ? "Invalid"
        : !Enabled ? "Disabled"
        : !HasRun ? "Never run"
        : Failing ? "Failed"
        : NewVersionWaiting ? (HoldText is not null ? "Pinned" : "New version")
        : "Up to date";
}

/// <summary>One step of one version, for the timeline.</summary>
public sealed record ActivityEvent(DateTimeOffset Utc, string App, string DisplayName, string Version, Milestone Milestone, bool Failed, string? Detail);

/// <summary>One run in a line: when, how long, how many apps it checked, what it found.</summary>
public sealed record RunDigest(string RunId, DateTimeOffset StartedUtc, TimeSpan? Duration, int Apps, int NewVersions, int NothingNew,
    int Failed, int Skipped, bool DryRun, string Host, string User, string? FatalError, IReadOnlyList<string> Updated, IReadOnlyList<string> FailedApps);

/// <summary>What happened in a period: runs and app checks, and how many versions reached each milestone.</summary>
public sealed record ActivityTotals(int Runs, int AppChecks, int Found, int Downloaded, int Bundled, int Packaged, int Published, int Failures, int AppsUpdated);

public sealed class ActivityReport
{
    public required IReadOnlyList<AppActivity> Apps { get; init; }
    /// <summary>Every milestone reached or failed in the period, newest first.</summary>
    public required IReadOnlyList<ActivityEvent> Events { get; init; }
    /// <summary>The runs in the period, newest first.</summary>
    public required IReadOnlyList<RunDigest> Runs { get; init; }
    public required ActivityTotals Totals { get; init; }
    public ActivityPeriod Period { get; init; }
    public DateTimeOffset NowUtc { get; init; }

    /// <summary>The start of a period (MinValue for All).</summary>
    public static DateTimeOffset Since(ActivityPeriod period, DateTimeOffset nowUtc) => period switch
    {
        ActivityPeriod.Day => nowUtc.AddDays(-1),
        ActivityPeriod.Week => nowUtc.AddDays(-7),
        ActivityPeriod.Month => nowUtc.AddDays(-30),
        ActivityPeriod.Quarter => nowUtc.AddDays(-90),
        _ => DateTimeOffset.MinValue,
    };

    private static readonly (Milestone Milestone, string Stage)[] StageOf =
    {
        (Milestone.Found, StageNames.Discover),
        (Milestone.Downloaded, StageNames.Acquire),
        (Milestone.Bundled, StageNames.Prepare),
        (Milestone.Packaged, StageNames.Package),
        (Milestone.Published, StageNames.Publish),
    };

    /// <summary>
    /// The report over these policies (every one gets a row, enabled or not), their states (by policy name), the run
    /// records (any order) and the pins (by policy name). Apps with a state but no policy any more are left out.
    /// <paramref name="invalid"/> names the policies whose file has a validation error (CatalogStore.ReadAll).
    /// </summary>
    public static ActivityReport Compute(IEnumerable<CatalogEntry> policies, IReadOnlyDictionary<string, AppState> states,
        IEnumerable<RunRecord> runs, IReadOnlyDictionary<string, List<PinRule>>? pins, DateTimeOffset nowUtc, ActivityPeriod period = ActivityPeriod.Week,
        ISet<string>? invalid = null)
    {
        var since = Since(period, nowUtc);
        var apps = new List<AppActivity>();
        var events = new List<ActivityEvent>();
        // One row per policy name (two files naming the same policy count once).
        foreach (var p in policies.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
        {
            var display = string.IsNullOrWhiteSpace(p.DisplayName) ? p.Name : p.DisplayName;
            var verdict = pins is not null && pins.TryGetValue(p.Name, out var rules) ? PinRules.Evaluate(rules) : PinVerdict.None;
            states.TryGetValue(p.Name, out var s);
            var versions = s is null ? new List<VersionActivity>() : Versions(s, verdict);
            foreach (var v in versions)
                foreach (var m in v.Marks)
                    if (m.State is MarkState.Done or MarkState.Failed && m.Utc is { } at && at >= since)
                        events.Add(new ActivityEvent(at, p.Name, display, v.Version, m.Milestone, m.State == MarkState.Failed, m.Detail));

            var current = s?.CurrentVersion is { } cv ? versions.FirstOrDefault(v => string.Equals(v.Version, cv, StringComparison.OrdinalIgnoreCase)) : null;
            var latest = s?.LastSeenVersion is { } lv ? versions.FirstOrDefault(v => string.Equals(v.Version, lv, StringComparison.OrdinalIgnoreCase)) : null;
            apps.Add(new AppActivity
            {
                Name = p.Name,
                DisplayName = display,
                Enabled = p.Enabled,
                Source = p.Source.Provider.ToString(),
                HasRun = s is not null && (s.LastCheckUtc is not null || s.Versions.Count > 0),
                CurrentVersion = s?.CurrentVersion,
                UpdatedUtc = current?.Mark(Milestone.Downloaded).Utc ?? current?.FoundUtc,
                LatestVersion = s?.LastSeenVersion,
                LatestFoundUtc = latest?.FoundUtc,
                NewVersionWaiting = p.Enabled && s is { LastErrorCode: null, LastSeenVersion: { } seen } && !string.Equals(seen, s.CurrentVersion, StringComparison.OrdinalIgnoreCase),
                LastCheckUtc = s?.LastCheckUtc,
                NextCheckUtc = s?.NextCheckUtc,
                LastFailure = s?.LastFailure,
                Failing = s is not null && (s.LastErrorCode is not null || s.Degraded),
                HoldText = verdict.Holds(nowUtc) ? verdict.Describe(nowUtc) : null,
                Invalid = invalid?.Contains(p.Name) == true,
                Versions = versions,
            });
        }

        var digests = runs.Where(r => r.StartedUtc >= since).OrderByDescending(r => r.StartedUtc).Select(Digest).ToList();
        // Newest first; steps of one run written in the same instant read furthest first (Packaged before Bundled).
        events.Sort((a, b) =>
        {
            var c = b.Utc.CompareTo(a.Utc);
            return c != 0 ? c : b.Milestone.CompareTo(a.Milestone);
        });
        int Count(Milestone m) => events.Count(e => e.Milestone == m && !e.Failed);
        var totals = new ActivityTotals(
            digests.Count,
            digests.Sum(d => d.Apps),
            Count(Milestone.Found), Count(Milestone.Downloaded), Count(Milestone.Bundled), Count(Milestone.Packaged), Count(Milestone.Published),
            events.Count(e => e.Failed) + digests.Count(d => d.FatalError is not null),
            apps.Count(a => a.UpdatedUtc is { } u && u >= since));
        return new ActivityReport { Apps = apps, Events = events, Runs = digests, Totals = totals, Period = period, NowUtc = nowUtc };
    }

    /// <summary>One app's versions, newest first, with their milestones, skipped and held flags.</summary>
    internal static List<VersionActivity> Versions(AppState s, PinVerdict verdict)
    {
        var ordered = s.Versions.Values.OrderByDescending(v => v.DiscoveredUtc).ToList();
        // The newest download decides which older versions were passed over: found before it, never downloaded.
        var lastDownloadFound = ordered.Where(v => v.StageDone(StageNames.Acquire)).Select(v => (DateTimeOffset?)v.DiscoveredUtc).FirstOrDefault();
        var list = new List<VersionActivity>(ordered.Count);
        foreach (var v in ordered)
        {
            var marks = new List<MilestoneMark>(StageOf.Length);
            foreach (var (milestone, stage) in StageOf)
            {
                v.Stages.TryGetValue(stage, out var r);
                if (milestone == Milestone.Found)
                {
                    // Found is when the version was first seen; a later failed Discover of it does not undo that.
                    marks.Add(new MilestoneMark(milestone, MarkState.Done, v.DiscoveredUtc, r?.Detail));
                    continue;
                }
                var state = r?.Status switch
                {
                    StageStatus.Succeeded => MarkState.Done,
                    StageStatus.Failed => MarkState.Failed,
                    StageStatus.Skipped => MarkState.Off,
                    _ => MarkState.None,
                };
                var detail = r is null ? null : state == MarkState.Failed ? ((r.ErrorCode is null ? "" : $"[{r.ErrorCode}] ") + (r.Error ?? r.Detail)) : r.Detail;
                marks.Add(new MilestoneMark(milestone, state, state == MarkState.None ? null : r?.CompletedUtc, detail));
            }
            var downloaded = v.StageDone(StageNames.Acquire);
            list.Add(new VersionActivity
            {
                App = s.Name,
                Version = v.Version,
                FoundUtc = v.DiscoveredUtc,
                Marks = marks,
                IsCurrent = string.Equals(v.Version, s.CurrentVersion, StringComparison.OrdinalIgnoreCase),
                Skipped = !downloaded && lastDownloadFound is { } after && v.DiscoveredUtc < after,
                Held = verdict.SkippedVersions.Any(pattern => PinMatches(pattern, v.Version)),
                Evaluation = v.EvaluationStatus,
            });
        }
        return list;
    }

    /// <summary>A pin pattern as Select's Ignore reads it: the exact version, or a prefix ending in ".*".</summary>
    private static bool PinMatches(string pattern, string version)
        => pattern.EndsWith(".*", StringComparison.Ordinal)
            ? version.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase) || string.Equals(version, pattern[..^2], StringComparison.OrdinalIgnoreCase)
            : string.Equals(pattern, version, StringComparison.OrdinalIgnoreCase);

    /// <summary>One run record in a line.</summary>
    public static RunDigest Digest(RunRecord r) => new(
        r.RunId, r.StartedUtc, r.EndedUtc is { } end ? end - r.StartedUtc : null, r.Apps.Count, r.Succeeded, r.NothingNew, r.Failed, r.Skipped,
        r.DryRun, r.Host, r.User, r.FatalError,
        r.Apps.Where(a => a.Outcome == AppOutcome.Succeeded).Select(a => a.Version is null ? a.Name : $"{a.Name} {a.Version}").ToList(),
        r.Apps.Where(a => a.Outcome == AppOutcome.Failed).Select(a => a.Name).ToList());
}
