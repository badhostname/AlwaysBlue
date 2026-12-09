// The Activity view and Home's Recent activity card over a scratch catalog and state: the tiles, the apps table with
// its five-step track, the selected app's versions (current, passed over), the timeline with a tile's step filter,
// and the runs. Rendered off-screen at the default and the narrowest width.
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AlwaysBlue.Pipeline;
using AlwaysBlue.Services;
using AlwaysBlue.State;
using AlwaysBlue.ViewModels;
using AlwaysBlue.Views;
using Xunit;
using Xunit.Abstractions;

namespace AlwaysBlue.GUI.Tests;

public sealed class ActivityViewTests : IDisposable
{
    private readonly ITestOutputHelper _out;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ab-activity-" + Guid.NewGuid().ToString("N"));

    public ActivityViewTests(ITestOutputHelper output) => _out = output;

    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch (IOException) { } }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var d in Descendants<T>(child)) yield return d;
        }
    }

    private static T ById<T>(DependencyObject root, string id) where T : FrameworkElement
        => Descendants<T>(root).Single(e => System.Windows.Automation.AutomationProperties.GetAutomationId(e) == id);

    private static string RepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "AlwaysBlue.slnx"))) return d.FullName;
        throw new DirectoryNotFoundException("the repository root (AlwaysBlue.slnx) was not found above the test folder");
    }

    /// <summary>
    /// A core over its own catalog (Chrome, Wickr) and data folder, with Chrome on 142 (141 passed over, 143 found
    /// an hour ago) and Wickr's packaging failed ten minutes ago, and two runs this week.
    /// </summary>
    private CorePipelineService ScratchCore()
    {
        var catalog = Directory.CreateDirectory(Path.Combine(_root, "catalog")).FullName;
        var template = File.ReadAllText(Path.Combine(RepoRoot(), "modules", "AlwaysBlue.Pipeline", "Templates", "CatalogEntry.json"));
        foreach (var (name, display) in new[] { ("GoogleChrome", "Google Chrome"), ("AWSWickr", "AWS Wickr") })
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(template)!.AsObject();
            node["Name"] = name;
            node["DisplayName"] = display;
            node["Enabled"] = true;
            node["AlwaysBlueId"] = Guid.NewGuid().ToString();
            node["Source"]!["Provider"] = "Evergreen";
            node["Source"]!["App"] = name;
            // Chrome is a valid policy; Wickr's packaging names no template bundle (a validation error): it still shows, as Invalid.
            if (name == "GoogleChrome") node["Packaging"]!["Enabled"] = false;
            File.WriteAllText(Path.Combine(catalog, name + ".json"), node.ToJsonString());
        }
        var data = Path.Combine(_root, "data");
        var config = Path.Combine(_root, "alwaysblue.json");
        File.WriteAllText(config, System.Text.Json.JsonSerializer.Serialize(new { Paths = new { CatalogPath = catalog, DataRoot = data } }));

        var now = DateTimeOffset.UtcNow;
        var store = new JsonStateStore(Path.Combine(data, "State"));
        VersionState V(string version, DateTimeOffset found, params (string Stage, StageStatus Status)[] stages)
        {
            var v = new VersionState { Version = version, DotVersion = version, DiscoveredUtc = found };
            foreach (var (stage, status) in stages)
                v.Stages[stage] = new StageRecord { Status = status, CompletedUtc = found.AddMinutes(1), ErrorCode = status == StageStatus.Failed ? "AB4003" : null, Error = status == StageStatus.Failed ? "Test-WrappConfig refused the bundle" : null };
            return v;
        }
        var chrome = new AppState { Name = "GoogleChrome", CurrentVersion = "142.0", LastSeenVersion = "143.0", LastCheckUtc = now.AddHours(-1) };
        foreach (var v in new[]
        {
            V("141.0", now.AddDays(-5)),
            V("142.0", now.AddDays(-2), (StageNames.Acquire, StageStatus.Succeeded), (StageNames.Prepare, StageStatus.Succeeded), (StageNames.Package, StageStatus.Succeeded), (StageNames.Publish, StageStatus.Skipped)),
            V("143.0", now.AddHours(-1)),
        }) chrome.Versions[v.Version] = v;
        var wickr = new AppState
        {
            Name = "AWSWickr", CurrentVersion = "6.78.9", LastSeenVersion = "6.78.9", LastCheckUtc = now.AddMinutes(-10), LastErrorCode = "AB4003",
            LastFailure = new FailureRecord { Utc = now.AddMinutes(-10), Stage = StageNames.Package, Version = "6.78.9", Code = "AB4003", Message = "Test-WrappConfig refused the bundle" }
        };
        wickr.Versions["6.78.9"] = V("6.78.9", now.AddMinutes(-10), (StageNames.Acquire, StageStatus.Succeeded), (StageNames.Prepare, StageStatus.Succeeded), (StageNames.Package, StageStatus.Failed));
        store.SaveApp(chrome);
        store.SaveApp(wickr);
        store.SaveRun(new RunRecord
        {
            RunId = "20990101-000001-aaaaaa", StartedUtc = now.AddMinutes(-10), EndedUtc = now.AddMinutes(-10).AddMinutes(2), Apps =
        {
            new AppRunSummary { Name = "AWSWickr", Outcome = AppOutcome.Failed, Version = "6.78.9" },
            new AppRunSummary { Name = "GoogleChrome", Outcome = AppOutcome.NothingNew },
        }
        });
        store.SaveRun(new RunRecord
        {
            RunId = "20990101-000000-bbbbbb", StartedUtc = now.AddDays(-2), EndedUtc = now.AddDays(-2).AddSeconds(40),
            Apps = { new AppRunSummary { Name = "GoogleChrome", Outcome = AppOutcome.Succeeded, Version = "142.0" } }
        });

        var before = Environment.GetEnvironmentVariable("ALWAYSBLUE_CONFIG");
        Environment.SetEnvironmentVariable("ALWAYSBLUE_CONFIG", config);
        try { return new CorePipelineService(new BackgroundJobTracker()); }
        finally { Environment.SetEnvironmentVariable("ALWAYSBLUE_CONFIG", before); }
    }

    private void AssertClean(string name, IReadOnlyList<string> errors)
    {
        var paths = UiThread.PathErrors(errors);
        Assert.True(paths.Count == 0, $"{name}: binding path errors:\n" + string.Join("\n", paths));
        _out.WriteLine($"{name}: {Path.Combine(UiThread.RenderDir, name + ".png")}");
    }

    [Fact]
    public void Activity_shows_each_apps_version_its_steps_the_versions_passed_over_the_timeline_and_the_runs()
    {
        UiThread.Run(() =>
        {
            Gui.Get();   // the scratch view preferences and pane layout
            using var core = ScratchCore();
            var vm = new ActivityViewModel(core);
            Assert.True(UiThread.PumpUntil(() => !vm.IsLoading && vm.AppRows.Count == 2, TimeSpan.FromSeconds(20)), $"loaded {vm.AppRows.Count} apps; error {vm.Error}");
            vm.Tab = ActivityTab.Apps;
            vm.Period = ActivityPeriod.Week;
            Assert.True(UiThread.PumpUntil(() => !vm.IsLoading, TimeSpan.FromSeconds(20)));

            var tiles = vm.Tiles.ToDictionary(t => t.Key, t => t.Value);
            // Found: 141 (five days ago), 142, 143 and Wickr's 6.78.9.
            Assert.Equal(("2", "3", "4", "2", "2", "1", "0", "1"),
                (tiles["Runs"], tiles["Checks"], tiles["Found"], tiles["Downloaded"], tiles["Bundled"], tiles["Packaged"], tiles["Published"], tiles["Failures"]));
            Assert.Contains("**2** apps", vm.Subtitle);

            var chrome = vm.AppRows.Cast<ActivityAppRow>().Single(r => r.Name == "GoogleChrome");
            Assert.Equal(("New version", "142.0", "143.0", "Packaged", "141.0"), (chrome.Status, chrome.CurrentText, chrome.LatestText, chrome.ReachedText, chrome.SkippedText));
            Assert.Equal(new[] { "Done", "Done", "Done", "Done", "Off" }, chrome.Track.Select(m => m.State));
            Assert.Contains("Newer: 143.0", chrome.Summary);
            var wickr = vm.AppRows.Cast<ActivityAppRow>().Single(r => r.Name == "AWSWickr");
            Assert.Equal(("Invalid", "Packaged failed"), (wickr.Status, wickr.ReachedText));
            Assert.Contains("[AB4003]", wickr.FailureText);

            vm.SelectedApp = chrome;
            foreach (var (name, width) in new[] { ("activity-apps-1240", 1240.0 - 168), ("activity-apps-narrow", 1180.0 - 168) })
            {
                AssertClean(name, UiThread.Render(new ActivityView { DataContext = vm }, name, width, 900, whileShown: v =>
                {
                    Assert.Empty(NarrowWindowTests.CutOff(v));
                    var versions = ById<ItemsControl>(v, "ActivityVersions");
                    Assert.Equal(3, versions.Items.Count);
                    var skipped = ById<TextBlock>(v, "ActivitySkipped");
                    Assert.Equal(Visibility.Visible, skipped.Visibility);
                    Assert.Contains("141.0", skipped.Text);
                    Assert.Contains(Descendants<StatusBadge>(v), b => b.Text == "Passed over");
                    Assert.Contains(Descendants<StatusBadge>(v), b => b.Text == "Current");
                    Assert.Equal(8, ById<ItemsControl>(v, "ActivityTiles").Items.Count);
                }));
            }

            // The Packaged tile: the timeline of that step only; Show every step brings the rest back.
            vm.OpenTileCommand.Execute(vm.Tiles.Single(t => t.Key == "Packaged"));
            Assert.Equal(ActivityTab.Timeline, vm.Tab);
            var packaged = vm.EventRows.Cast<ActivityEventRow>().ToList();
            Assert.Equal(("Google Chrome", "142.0", "Packaged"), (packaged.Single().App, packaged.Single().Version, packaged.Single().StepText));
            AssertClean("activity-timeline", UiThread.Render(new ActivityView { DataContext = vm }, "activity-timeline", 1240 - 168, 700, whileShown: v =>
            {
                Assert.Equal(Visibility.Visible, ById<Button>(v, "ActivityClearStep").Visibility);
                Assert.Empty(NarrowWindowTests.CutOff(v));
            }));
            vm.OpenTileCommand.Execute(vm.Tiles.Single(t => t.Key == "Failures"));
            Assert.Equal("Packaged failed", Assert.Single(vm.EventRows.Cast<ActivityEventRow>()).StepText);
            vm.ClearStepFilterCommand.Execute(null);
            Assert.True(vm.EventRows.Count > 3);
            vm.SearchText = "wickr";
            Assert.All(vm.EventRows.Cast<ActivityEventRow>(), e => Assert.Equal("AWS Wickr", e.App));
            vm.SearchText = "";

            vm.Tab = ActivityTab.Runs;
            var runs = vm.RunRows.Cast<ActivityRunRow>().ToList();
            Assert.Equal(2, runs.Count);
            Assert.Equal(("Failed", "failed: AWSWickr; 1 with nothing new"), (runs[0].Outcome, runs[0].WhatText));
            Assert.Equal(("Succeeded", "took GoogleChrome 142.0", "40 s"), (runs[1].Outcome, runs[1].WhatText, runs[1].DurationText));
            AssertClean("activity-runs", UiThread.Render(new ActivityView { DataContext = vm }, "activity-runs", 1180 - 168, 700,
                whileShown: v => Assert.Empty(NarrowWindowTests.CutOff(v))));

            // Today only: one run, and the steps of the week's earlier days drop out.
            vm.Period = ActivityPeriod.Day;
            Assert.True(UiThread.PumpUntil(() => !vm.IsLoading && vm.RunRows.Count == 1, TimeSpan.FromSeconds(20)));
            Assert.Equal("1", vm.Tiles.Single(t => t.Key == "Runs").Value);
            vm.Period = ActivityPeriod.Week;
            vm.Tab = ActivityTab.Apps;
        });
    }

    [Fact]
    public void Home_shows_the_last_run_and_the_weeks_updates()
    {
        UiThread.Run(() =>
        {
            var g = Gui.Get();
            using var core = ScratchCore();
            var home = new HomeViewModel(g.Catalog, core);
            Assert.True(UiThread.PumpUntil(() => home.HasRecentUpdates && !home.LastRunLine.StartsWith("Reading"), TimeSpan.FromSeconds(20)), home.LastRunLine);
            Assert.StartsWith("Last run ", home.LastRunLine);
            Assert.EndsWith(": 2 apps checked, nothing new, 1 failed", home.LastRunLine);
            Assert.StartsWith("2 apps updated, 2 runs", home.UpdatedLine);
            // One row per app version, its latest step first: Chrome 143 found, Wickr's packaging failed, Chrome 142 packaged...
            var rows = home.RecentUpdates.ToList();
            Assert.Contains(rows, r => r.Title == "Google Chrome 143.0" && r.BadgeText == "Found");
            Assert.Contains(rows, r => r.Title == "AWS Wickr 6.78.9" && r.BadgeText == "Failed" && r.Step == "Packaged failed");
            Assert.Contains(rows, r => r.Title == "Google Chrome 142.0" && r.BadgeText == "Packaged");
            Assert.Equal(rows.Count, rows.Select(r => r.Title).Distinct().Count());
            AssertClean("home-activity", UiThread.Render(new HomeView { DataContext = home }, "home-activity", 1240 - 168, 1400, whileShown: v =>
            {
                Assert.Equal(Visibility.Visible, ById<Border>(v, "HomeActivity").Visibility);
                Assert.Equal(rows.Count, ById<ItemsControl>(v, "HomeRecentUpdates").Items.Count);
                Assert.Empty(NarrowWindowTests.CutOff(v));
            }));
        });
    }
}
