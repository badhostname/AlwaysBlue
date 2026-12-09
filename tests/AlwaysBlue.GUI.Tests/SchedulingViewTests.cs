using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AlwaysBlue.Catalog;
using AlwaysBlue.Models;
using AlwaysBlue.Services;
using AlwaysBlue.State;
using AlwaysBlue.ViewModels;
using AlwaysBlue.Views;
using Xunit;
using Xunit.Abstractions;

namespace AlwaysBlue.GUI.Tests;

/// <summary>Phase 4 in the GUI: Home's status in each state, the schedule and pins in the editor, the history, notifications. Nothing is written to the user's state.</summary>
public class SchedulingViewTests
{
    private readonly ITestOutputHelper _out;
    public SchedulingViewTests(ITestOutputHelper output) => _out = output;

    private void AssertClean(string name, IReadOnlyList<string> errors)
    {
        foreach (var e in errors) _out.WriteLine(e);
        _out.WriteLine($"rendered {Path.Combine(UiThread.RenderDir, name + ".png")}");
        var paths = UiThread.PathErrors(errors);
        Assert.True(paths.Count == 0, $"{name}: binding path errors:\n" + string.Join("\n", paths));
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var d in Descendants<T>(child)) yield return d;
        }
    }

    private static T ById<T>(DependencyObject root, string id) where T : DependencyObject
        => Descendants<T>(root).Single(x => System.Windows.Automation.AutomationProperties.GetAutomationId(x) == id);

    [Fact]
    public void Home_shows_each_status_by_priority_with_its_counts()
    {
        UiThread.Run(() =>
        {
            var g = Gui.Get();
            var home = new HomeViewModel(g.Catalog, g.Core);
            UiThread.PumpUntil(() => home.AwaitingCount != "—", TimeSpan.FromSeconds(20));
            var states = new[]
            {
                new StatusSummary(OverallStatus.Running, "1 job running", "1 failed · 2 enabled", 1, 1, 0, 0, 0, 2),
                new StatusSummary(OverallStatus.Failed, "2 apps need attention", "1 awaiting evaluation · 1 pinned · 8 enabled", 0, 2, 1, 0, 1, 8),
                new StatusSummary(OverallStatus.AwaitingEvaluation, "3 versions await evaluation", "8 enabled", 0, 0, 3, 0, 0, 8),
                new StatusSummary(OverallStatus.NewVersion, "1 new version not taken yet", "8 enabled", 0, 0, 0, 1, 0, 8),
                new StatusSummary(OverallStatus.Idle, "Everything is up to date", "8 enabled", 0, 0, 0, 0, 0, 8),
            };
            foreach (var s in states)
            {
                home.Overall = s;
                var name = $"home-status-{s.Status.ToString().ToLowerInvariant()}";
                AssertClean(name, UiThread.Render(new HomeView { DataContext = home }, name, height: 700,
                    whileShown: v =>
                    {
                        Assert.Equal(s.Title, ById<TextBlock>(v, "HomeStatusTitle").Text);
                        var action = ById<Button>(v, "HomeStatusAction");
                        Assert.Equal(s.Status is OverallStatus.Idle or OverallStatus.AwaitingEvaluation ? Visibility.Collapsed : Visibility.Visible, action.Visibility);
                    }));
            }
        });
    }

    [Fact]
    public void The_editor_schedules_weekly_slots_and_shows_the_pins()
    {
        UiThread.Run(() =>
        {
            var g = Gui.Get();
            g.Apps.Load();
            UiThread.PumpUntil(() => !g.Apps.IsLoading && g.Apps.Rows.Cast<object>().Any(), TimeSpan.FromSeconds(20));
            var real = g.Apps.Rows.Cast<AppRow>().First(r => r.Entry is not null);
            // In memory only: the policy file and the pins are never written.
            var entry = real.Entry!.Clone();
            entry.Enabled = true;
            entry.Schedule.Paused = false;
            var row = new AppRow
            {
                Name = real.Name, Path = real.Path, Entry = entry, Issues = real.Issues,
                State = new AppState { Name = real.Name, LastSeenVersion = "26.05", CurrentVersion = "25.01", NextCheckUtc = DateTimeOffset.UtcNow.AddDays(1) },
                Pin = PinRules.Evaluate(new[] { new PinRule { Rule = "26.05" } }),
            };
            Assert.Equal("Pinned", row.Status);
            var editor = new PolicyEditorViewModel(row, g.Core, g.Apps);
            editor.Frequency = ScheduleFrequency.Weekly;
            editor.At = "22:30";
            foreach (var d in editor.DayOptions) d.IsOn = d.Key is "Mon" or "Thu";
            editor.PinText = "Skips 26.05";
            Assert.StartsWith("Mon, Thu at 22:30", editor.ScheduleSummary);
            Assert.True(editor.CanSkipLatest);
            g.Apps.SelectedRow = real;
            g.Apps.Editor = editor;
            AssertClean("apps-schedule", UiThread.Render(new AppsView { DataContext = g.Apps }, "apps-schedule", height: 1800,
                whileShown: v =>
                {
                    Assert.Equal(Visibility.Visible, ById<ItemsControl>(v, "PolicyDays").IsVisible ? Visibility.Visible : Visibility.Collapsed);
                    Assert.Equal(Visibility.Visible, ById<Button>(v, "PolicyRemovePins").Visibility);
                    // Scroll the editor to the Schedule card so the render shows it.
                    var cards = ById<ScrollViewer>(v, "PolicyCards");
                    var summary = ById<TextBlock>(v, "PolicyScheduleSummary");
                    var y = summary.TransformToAncestor(cards).Transform(new Point(0, 0)).Y + cards.VerticalOffset;
                    cards.ScrollToVerticalOffset(Math.Max(0, y - 60));
                }));

            var built = editor.BuildEntry(new List<string>());
            Assert.Equal(ScheduleFrequency.Weekly, built.Schedule.Frequency);
            Assert.Equal(new[] { "Mon", "Thu" }, built.Schedule.Days);
            Assert.NotNull(built.Schedule.ConfiguredAt);
            Assert.True(PolicyEditorViewModel.ScheduleChanged(entry.Schedule, built.Schedule));
            Assert.False(PolicyEditorViewModel.ScheduleChanged(built.Schedule, built.Schedule));

            editor.IsDirty = false;
            g.Apps.SelectedRow = null;
        });
    }

    [Fact]
    public void Forgets_status_line_names_what_was_left_outside_the_work_folder()
    {
        var report = new ForgetReport();
        report.VersionsForgotten.Add("2.0");
        report.PathsRemoved.Add(@"C:\ProgramData\AlwaysBlue\Work\Downloads\App\2.0");
        report.PathsKept.Add(@"\\server\bundles\App\2_0");
        Assert.Equal(@"2.0 forgotten: 1 version forgotten (2.0), 1 file or folder removed, 1 left in place outside the work folder. Left in place (outside AlwaysBlue's work folder): \\server\bundles\App\2_0.",
            PolicyEditorViewModel.ForgetResultText("2.0", report));

        // A refusal says why, as before; nothing at all says so too.
        var refused = new ForgetReport();
        refused.Notes.Add("App 1.0 is published to Intune (Intune:t1:App): run undo-publish first");
        Assert.Equal("App 1.0 is published to Intune (Intune:t1:App): run undo-publish first", PolicyEditorViewModel.ForgetResultText("1.0", refused));
        Assert.Equal("App: nothing to forget.", PolicyEditorViewModel.ForgetResultText("App", new ForgetReport()));
    }

    [Fact]
    public void The_schedule_boxes_read_and_show_durations_in_words_and_keep_ISO_in_the_file()
    {
        UiThread.Run(() =>
        {
            var g = Gui.Get();
            g.Apps.Load();
            UiThread.PumpUntil(() => !g.Apps.IsLoading && g.Apps.Rows.Cast<object>().Any(), TimeSpan.FromSeconds(20));
            var real = g.Apps.Rows.Cast<AppRow>().First(r => r.Entry is not null);
            var entry = real.Entry!.Clone();
            entry.Schedule.Frequency = ScheduleFrequency.Interval;
            entry.Schedule.Every = "P3D";
            entry.Schedule.Jitter = "PT30M";
            entry.Schedule.Grace = "PT12H";
            var row = new AppRow { Name = real.Name, Path = real.Path, Entry = entry, Issues = real.Issues, State = new AppState { Name = real.Name } };
            var editor = new PolicyEditorViewModel(row, g.Core, g.Apps);
            Assert.Equal("30 minutes", editor.JitterText);
            Assert.Equal("12 hours", editor.GraceText);
            Assert.Equal("Every 3 days", editor.EveryText);
            Assert.False(editor.IsDirty, "showing the words must not change the policy");

            editor.JitterText = "1 h 30 min";
            Assert.Equal("PT1H30M", editor.Jitter);
            Assert.Null(editor.JitterHint);
            editor.EveryText = "every 2 hours";
            Assert.Equal("PT2H", editor.Every);
            editor.GraceText = "1 day";
            Assert.Equal("P1D", editor.Grace);
            editor.JitterText = "none";
            Assert.Equal("", editor.Jitter);

            var built = editor.BuildEntry(new List<string>());
            Assert.Equal("PT2H", built.Schedule.Every);
            Assert.Null(built.Schedule.Jitter);
            Assert.Equal("P1D", built.Schedule.Grace);

            // Text that is no duration says so under the box (and fails validation on save).
            editor.JitterText = "soon";
            Assert.NotNull(editor.JitterHint);
            Assert.Contains("in words", editor.JitterHint);
            editor.JitterText = "45 minutes";

            g.Apps.SelectedRow = real;
            g.Apps.Editor = editor;
            var errors = UiThread.Render(new AppsView { DataContext = g.Apps }, "apps-schedule-words", height: 1400,
                whileShown: v =>
                {
                    var cards = ById<ScrollViewer>(v, "PolicyCards");
                    // The cards' headers render as text or as a title with its info button, never as a type name.
                    Assert.DoesNotContain(Descendants<TextBlock>(v), t => (t.Text ?? "").StartsWith("AlwaysBlue.", StringComparison.Ordinal));
                    var scheduleHeader = Descendants<AlwaysBlue.Controls.SectionHeader>(ById<Expander>(v, "PolicyScheduleCard")).Single();
                    Assert.Equal("Help.Policy.Schedule", scheduleHeader.HelpKey);
                    Assert.Equal(Visibility.Visible, scheduleHeader.InfoButton.Visibility);
                    var jitter = ById<ComboBox>(v, "PolicyJitter");
                    Assert.Equal("45 minutes", jitter.Text);
                    Assert.Equal("Every 2 hours", ById<ComboBox>(v, "PolicyEvery").Text);
                    var y = jitter.TransformToAncestor(cards).Transform(new Point(0, 0)).Y + cards.VerticalOffset;
                    cards.ScrollToVerticalOffset(Math.Max(0, y - 220));
                });
            AssertClean("apps-schedule-words", errors);
            editor.IsDirty = false;
            g.Apps.SelectedRow = null;
        });
    }

    [Fact]
    public void Runs_lists_the_history_and_Settings_has_the_notification_switches()
    {
        UiThread.Run(() =>
        {
            var g = Gui.Get();
            var runs = new RunsViewModel(g.Jobs, g.Core);
            runs.ShowHistory = true;
            UiThread.PumpUntil(() => !runs.IsLoadingHistory, TimeSpan.FromSeconds(20));
            runs.History.Clear();
            runs.History.Add(new HistoryRow(new HistoryEntry { Utc = DateTimeOffset.UtcNow, App = "7zip", FromVersion = "25.01", Version = "26.05", Outcome = AppOutcome.Succeeded, Stage = "Package", Summary = "Stopped after Package as requested", Seconds = 41.2 }));
            runs.History.Add(new HistoryRow(new HistoryEntry { Utc = DateTimeOffset.UtcNow.AddHours(-3), App = "NotepadPlusPlus", Version = "8.9.8.1", Outcome = AppOutcome.Failed, Stage = "Acquire", ErrorCode = "AB1001", Summary = "The download timed out", Seconds = 63, Forced = true }));
            Assert.Equal("25.01 → 26.05", runs.History[0].VersionText);
            AssertClean("runs-history", UiThread.Render(new RunsView { DataContext = runs }, "runs-history",
                whileShown: v =>
                {
                    Assert.Equal(Visibility.Visible, ById<DataGrid>(v, "RunsHistoryGrid").IsVisible ? Visibility.Visible : Visibility.Collapsed);
                    Assert.Equal(2, ById<DataGrid>(v, "RunsHistoryGrid").Items.Count);
                }));

            var settings = new SettingsViewModel(new AppSettings(), g.Core.Config);
            settings.Toasts.WinGet = false;
            Assert.True(ToastPrefs.IsMuted(ProviderKind.WinGet));
            settings.Toasts.WinGet = true;
            AssertClean("settings-notifications", UiThread.Render(new SettingsView(settings), "settings-notifications",
                whileShown: v => Assert.NotNull(ById<Border>(v, "SettingsNotifications"))));
        });
    }

    // ---------------- the notification rules ----------------

    private static AppRunSummary App(string name, AppOutcome outcome, string? version = null) => new()
    {
        Name = name, Outcome = outcome, Version = version, FailedStage = outcome == AppOutcome.Failed ? "Acquire" : null,
        ErrorCode = outcome == AppOutcome.Failed ? "AB1001" : null, Error = outcome == AppOutcome.Failed ? "timed out" : null,
    };

    [Fact]
    public void A_run_tells_about_failures_and_new_versions_folds_many_and_respects_mutes()
    {
        var policies = new Dictionary<string, CatalogEntry>(StringComparer.OrdinalIgnoreCase)
        {
            ["7zip"] = new() { Name = "7zip", DisplayName = "7-Zip" },
            ["Win"] = new() { Name = "Win", DisplayName = "7-Zip (winget)", Source = new SourceSpec { Provider = ProviderKind.WinGet } },
        };
        var none = new HashSet<ProviderKind>();
        var run = new RunRecord { Apps = { App("7zip", AppOutcome.Succeeded, "26.05"), App("Win", AppOutcome.Failed), App("Same", AppOutcome.NothingNew) } };
        var toasts = RunToastPlanner.For(run, policies, none);
        Assert.Equal(2, toasts.Count);
        Assert.Equal("7-Zip (winget) failed", toasts[0].Title);
        Assert.Equal("Acquire: [AB1001] timed out", toasts[0].Text);
        Assert.True(toasts[0].IsFailure);
        Assert.Equal("7-Zip 26.05 downloaded", toasts[1].Title);
        Assert.Equal("7zip", toasts[1].App);

        Assert.Single(RunToastPlanner.For(run, policies, new HashSet<ProviderKind> { ProviderKind.WinGet }));
        Assert.Empty(RunToastPlanner.For(run, policies, none, enabled: false));
        Assert.Empty(RunToastPlanner.For(new RunRecord { Apps = { App("Same", AppOutcome.NothingNew) } }, policies, none));

        var many = new RunRecord();
        for (var i = 0; i < 5; i++) many.Apps.Add(App($"App{i}", i == 0 ? AppOutcome.Failed : AppOutcome.Succeeded, "1." + i));
        var folded = RunToastPlanner.For(many, policies, none);
        Assert.Single(folded);
        Assert.Equal("AlwaysBlue: 4 new versions, 1 failed", folded[0].Title);
        Assert.Null(folded[0].App);
    }
}
