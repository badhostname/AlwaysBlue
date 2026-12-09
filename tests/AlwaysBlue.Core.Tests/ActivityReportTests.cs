// The Activity dashboard's numbers (ActivityReport): what each app is on and since when, how far each version went,
// which versions were passed over or held, the timeline of steps, the runs and the totals of a period.
using AlwaysBlue.Catalog;
using AlwaysBlue.Pipeline;
using AlwaysBlue.Services;
using AlwaysBlue.State;
using Xunit;

namespace AlwaysBlue.Core.Tests;

public sealed class ActivityReportTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-23T12:00:00Z");

    private static CatalogEntry Policy(string name, bool enabled = true, string? display = null) => new()
    {
        Name = name, DisplayName = display ?? "", Enabled = enabled,
        Source = new SourceSpec { Provider = ProviderKind.Evergreen, App = name },
    };

    private static VersionState Version(string version, DateTimeOffset found, params (string Stage, StageStatus Status, DateTimeOffset At)[] stages)
    {
        var v = new VersionState { Version = version, DotVersion = version, DiscoveredUtc = found };
        foreach (var (stage, status, at) in stages)
            v.Stages[stage] = new StageRecord { Status = status, CompletedUtc = at, ErrorCode = status == StageStatus.Failed ? "AB4003" : null, Error = status == StageStatus.Failed ? "Test-WrappConfig refused the bundle" : null };
        return v;
    }

    /// <summary>
    /// Chrome: 140 published long ago, 141 found then passed over (never downloaded), 142 downloaded, bundled and
    /// packaged two days ago (current), 143 found today and not taken. Zoom: never run. Wickr: packaging failed.
    /// </summary>
    private static (List<CatalogEntry> Policies, Dictionary<string, AppState> States, List<RunRecord> Runs) Fixture()
    {
        var chrome = new AppState { Name = "GoogleChrome", CurrentVersion = "142.0", LastSeenVersion = "143.0", LastCheckUtc = Now.AddHours(-1) };
        foreach (var v in new[]
        {
            Version("140.0", Now.AddDays(-40), (StageNames.Acquire, StageStatus.Succeeded, Now.AddDays(-40)), (StageNames.Prepare, StageStatus.Succeeded, Now.AddDays(-40)),
                (StageNames.Package, StageStatus.Succeeded, Now.AddDays(-40)), (StageNames.Publish, StageStatus.Succeeded, Now.AddDays(-39))),
            Version("141.0", Now.AddDays(-10)),
            Version("142.0", Now.AddDays(-2), (StageNames.Discover, StageStatus.Succeeded, Now.AddDays(-2)), (StageNames.Acquire, StageStatus.Succeeded, Now.AddDays(-2)),
                (StageNames.Prepare, StageStatus.Succeeded, Now.AddDays(-2)), (StageNames.Package, StageStatus.Succeeded, Now.AddDays(-2)), (StageNames.Publish, StageStatus.Skipped, Now.AddDays(-2))),
            Version("143.0", Now.AddHours(-1)),
        }) chrome.Versions[v.Version] = v;

        var wickr = new AppState { Name = "AWSWickr", CurrentVersion = "6.78.9", LastSeenVersion = "6.78.9", LastCheckUtc = Now.AddHours(-3), LastErrorCode = "AB4003" };
        wickr.Versions["6.78.9"] = Version("6.78.9", Now.AddHours(-3), (StageNames.Acquire, StageStatus.Succeeded, Now.AddHours(-3)),
            (StageNames.Prepare, StageStatus.Succeeded, Now.AddHours(-3)), (StageNames.Package, StageStatus.Failed, Now.AddHours(-3)));

        var runs = new List<RunRecord>
        {
            new() { RunId = "r-today", StartedUtc = Now.AddHours(-3), EndedUtc = Now.AddHours(-3).AddMinutes(2), Apps =
            {
                new AppRunSummary { Name = "AWSWickr", Outcome = AppOutcome.Failed, Version = "6.78.9" },
                new AppRunSummary { Name = "GoogleChrome", Outcome = AppOutcome.NothingNew },
            } },
            new() { RunId = "r-2days", StartedUtc = Now.AddDays(-2), EndedUtc = Now.AddDays(-2).AddMinutes(1), Apps = { new AppRunSummary { Name = "GoogleChrome", Outcome = AppOutcome.Succeeded, Version = "142.0" } } },
            new() { RunId = "r-old", StartedUtc = Now.AddDays(-40), Apps = { new AppRunSummary { Name = "GoogleChrome", Outcome = AppOutcome.Succeeded, Version = "140.0" } } },
        };
        var policies = new List<CatalogEntry> { Policy("GoogleChrome", display: "Google Chrome"), Policy("AWSWickr", display: "AWS Wickr"), Policy("Zoom.Zoom", enabled: false) };
        var states = new Dictionary<string, AppState>(StringComparer.OrdinalIgnoreCase) { [chrome.Name] = chrome, [wickr.Name] = wickr };
        return (policies, states, runs);
    }

    [Fact]
    public void Each_app_shows_its_version_when_it_was_taken_and_what_is_waiting()
    {
        var (policies, states, runs) = Fixture();
        var r = ActivityReport.Compute(policies, states, runs, null, Now);

        Assert.Equal(new[] { "AWSWickr", "GoogleChrome", "Zoom.Zoom" }, r.Apps.Select(a => a.Name));
        var chrome = r.Apps.Single(a => a.Name == "GoogleChrome");
        Assert.Equal("Google Chrome", chrome.DisplayName);
        Assert.Equal("142.0", chrome.CurrentVersion);
        Assert.Equal(Now.AddDays(-2), chrome.UpdatedUtc);
        Assert.Equal("143.0", chrome.LatestVersion);
        Assert.Equal(Now.AddHours(-1), chrome.LatestFoundUtc);
        Assert.True(chrome.NewVersionWaiting);
        Assert.Equal("New version", chrome.Status);
        Assert.Equal(new[] { "143.0", "142.0", "141.0", "140.0" }, chrome.Versions.Select(v => v.Version));
        Assert.Equal("142.0", chrome.Current!.Version);
        Assert.Equal(Milestone.Packaged, chrome.Current.Furthest);
        Assert.Equal(MarkState.Off, chrome.Current.Mark(Milestone.Published).State);

        var wickr = r.Apps.Single(a => a.Name == "AWSWickr");
        Assert.Equal("Failed", wickr.Status);
        Assert.Equal(Milestone.Bundled, wickr.Current!.Furthest);
        Assert.Equal(Milestone.Packaged, wickr.Current.Failure!.Milestone);
        Assert.Contains("AB4003", wickr.Current.Failure.Detail);

        var zoom = r.Apps.Single(a => a.Name == "Zoom.Zoom");
        Assert.Equal("Disabled", zoom.Status);
        Assert.False(zoom.HasRun);
        Assert.Empty(zoom.Versions);
        Assert.Null(zoom.Current);

        // A policy with a validation error keeps its row and history, shown Invalid.
        var invalid = ActivityReport.Compute(policies, states, runs, null, Now, invalid: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "googlechrome" });
        var stillThere = invalid.Apps.Single(a => a.Name == "GoogleChrome");
        Assert.Equal(("Invalid", "142.0", 4), (stillThere.Status, stillThere.CurrentVersion, stillThere.Versions.Count));
    }

    [Fact]
    public void A_version_found_before_the_newest_download_and_never_downloaded_was_skipped_and_pins_show()
    {
        var (policies, states, runs) = Fixture();
        var pins = new Dictionary<string, List<PinRule>>(StringComparer.OrdinalIgnoreCase)
        {
            ["GoogleChrome"] = new() { new PinRule { Rule = "143.*", SetUtc = Now.AddHours(-1) } },
        };
        var chrome = ActivityReport.Compute(policies, states, runs, pins, Now).Apps.Single(a => a.Name == "GoogleChrome");

        Assert.Equal(new[] { "141.0" }, chrome.SkippedVersions.Select(v => v.Version));
        // 143 is newer than the last download: waiting, not skipped; and the pin holds it back.
        var v143 = chrome.Versions.Single(v => v.Version == "143.0");
        Assert.False(v143.Skipped);
        Assert.True(v143.Held);
        Assert.False(chrome.Versions.Single(v => v.Version == "142.0").Held);
    }

    [Fact]
    public void The_timeline_and_the_totals_cover_the_period_only()
    {
        var (policies, states, runs) = Fixture();

        var week = ActivityReport.Compute(policies, states, runs, null, Now, ActivityPeriod.Week);
        Assert.Equal(new[] { "r-today", "r-2days" }, week.Runs.Select(d => d.RunId));
        Assert.All(week.Events, e => Assert.True(e.Utc >= Now.AddDays(-7)));
        Assert.True(week.Events.SequenceEqual(week.Events.OrderByDescending(e => e.Utc)));
        // Found: 143, 142, 6.78.9; downloaded: 142, 6.78.9; bundled: the same; packaged: 142 (Wickr's failed).
        Assert.Equal(new ActivityTotals(Runs: 2, AppChecks: 3, Found: 3, Downloaded: 2, Bundled: 2, Packaged: 1, Published: 0, Failures: 1, AppsUpdated: 2), week.Totals);
        var failure = Assert.Single(week.Events, e => e.Failed);
        Assert.Equal(("AWSWickr", "6.78.9", Milestone.Packaged), (failure.App, failure.Version, failure.Milestone));

        var today = ActivityReport.Compute(policies, states, runs, null, Now, ActivityPeriod.Day);
        Assert.Equal("r-today", Assert.Single(today.Runs).RunId);
        Assert.Equal(1, today.Totals.AppsUpdated);

        var all = ActivityReport.Compute(policies, states, runs, null, Now, ActivityPeriod.All);
        Assert.Equal(3, all.Runs.Count);
        Assert.Equal(1, all.Totals.Published);
        var digest = all.Runs.Single(d => d.RunId == "r-today");
        Assert.Equal((2, 0, 1, 1), (digest.Apps, digest.NewVersions, digest.NothingNew, digest.Failed));
        Assert.Equal(new[] { "AWSWickr" }, digest.FailedApps);
        Assert.Equal(TimeSpan.FromMinutes(2), digest.Duration);
        Assert.Equal(new[] { "GoogleChrome 142.0" }, all.Runs.Single(d => d.RunId == "r-2days").Updated);
    }
}
