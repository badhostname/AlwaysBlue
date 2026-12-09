// Phase 5: who is told what, when, and what `evaluate` writes. The decisions are
// static functions; the mail itself is the module's job (Pester covers it).
using System.Text.Json;
using AlwaysBlue.Catalog;
using AlwaysBlue.Config;
using AlwaysBlue.Logging;
using AlwaysBlue.Pipeline;
using AlwaysBlue.PowerShell;
using AlwaysBlue.Services;
using AlwaysBlue.State;
using Xunit;

namespace AlwaysBlue.Tests;

public class NotifyEventSelectionTests
{
    private static CatalogEntry Entry() => new() { Name = "App", Source = new SourceSpec { App = "App" } };

    private static VersionState Version(bool packaged = false, bool published = false, params string[] notified)
    {
        var vs = new VersionState { Version = "2.0" };
        if (packaged) vs.Stages[StageNames.Package] = new StageRecord { Status = StageStatus.Succeeded };
        if (published)
        {
            vs.Stages[StageNames.Publish] = new StageRecord { Status = StageStatus.Succeeded };
            vs.PublishIds[PublishStage.PublishKey("t1", "App 2.0")] = "app-1";
        }
        foreach (var n in notified) vs.Notified[n] = DateTimeOffset.UtcNow;
        return vs;
    }

    [Fact]
    public void A_published_version_is_NewVersion_once()
    {
        Assert.Equal(NotifyEvents.NewVersion, NotifyStage.ChooseEvent(Entry(), Version(packaged: true, published: true), publishEnabled: true));
        Assert.Null(NotifyStage.ChooseEvent(Entry(), Version(packaged: true, published: true, NotifyEvents.NewVersion), publishEnabled: true));
    }

    [Fact]
    public void A_packaged_version_is_Packaged_only_when_publishing_is_off()
    {
        Assert.Equal(NotifyEvents.Packaged, NotifyStage.ChooseEvent(Entry(), Version(packaged: true), publishEnabled: false));
        Assert.Null(NotifyStage.ChooseEvent(Entry(), Version(packaged: true), publishEnabled: true));
        Assert.Null(NotifyStage.ChooseEvent(Entry(), Version(packaged: true, published: false, NotifyEvents.Packaged), publishEnabled: false));
        Assert.Null(NotifyStage.ChooseEvent(Entry(), Version(), publishEnabled: false));
    }

    [Fact]
    public void A_publish_record_without_app_ids_is_not_a_publication()
    {
        var vs = Version(packaged: true);
        vs.Stages[StageNames.Publish] = new StageRecord { Status = StageStatus.Succeeded };
        Assert.Null(NotifyStage.ChooseEvent(Entry(), vs, publishEnabled: true));
    }

    [Fact]
    public void Failure_class_maps_to_the_event()
    {
        Assert.Equal(NotifyEvents.IntegrityFailure, NotifyService.FailureEvent(new AlwaysBlueException(ErrorClass.Integrity, ErrorCodes.IntegritySha256, "x"), becameDegraded: false));
        Assert.Equal(NotifyEvents.ProviderDegraded, NotifyService.FailureEvent(new AlwaysBlueException(ErrorClass.Provider, ErrorCodes.ProviderFailed, "x"), becameDegraded: true));
        Assert.Equal(NotifyEvents.Failure, NotifyService.FailureEvent(new AlwaysBlueException(ErrorClass.Provider, ErrorCodes.ProviderFailed, "x"), becameDegraded: false));
        Assert.Equal(NotifyEvents.Failure, NotifyService.FailureEvent(new AlwaysBlueException(ErrorClass.Publish, ErrorCodes.PublishGraph, "x"), becameDegraded: false));
    }

    [Fact]
    public void A_downgrade_is_recognised_by_the_discover_detail()
    {
        Assert.True(NotifyService.IsDowngrade("'24.07' is lower than the recorded 24.09"));
        Assert.False(NotifyService.IsDowngrade("Already at 24.09"));
        Assert.False(NotifyService.IsDowngrade(null));
    }

    [Fact]
    public void Catalog_rejects_an_unknown_event_in_Notify_On()
    {
        var e = Entry();
        e.Notify.On.Add("Bogus");
        Assert.Contains(CatalogStore.Validate(e), i => i.FieldPath == "Notify.On" && i.Severity == "Error");
        e.Notify.On.Clear();
        e.Notify.On.AddRange(NotifyEvents.AppEvents);
        Assert.DoesNotContain(CatalogStore.Validate(e), i => i.FieldPath == "Notify.On");
    }
}

public class NotifyRecipientTests
{
    private static readonly AlwaysBlueConfig Cfg = Config();

    private static AlwaysBlueConfig Config()
    {
        var c = new AlwaysBlueConfig();
        c.Notifications.Owners.AddRange(new[] { "owners@corp.example", "Tech@corp.example" });
        c.Notifications.Security.Add("security@corp.example");
        return c;
    }

    private static CatalogEntry Entry(params string[] on)
    {
        var e = new CatalogEntry { Name = "App", Source = new SourceSpec { App = "App" } };
        e.Notify.On = on.ToList();
        e.Notify.To.AddRange(new[] { "tech@corp.example", "lead@corp.example" });
        e.Notify.AssignTo.Add("tech@corp.example");
        return e;
    }

    [Fact]
    public void NewVersion_goes_to_the_app_list_and_the_assignees_without_duplicates()
        => Assert.Equal(new[] { "tech@corp.example", "lead@corp.example" }, NotifyService.RecipientsFor(NotifyEvents.NewVersion, Entry(NotifyEvents.NewVersion), Cfg));

    [Fact]
    public void An_event_not_listed_in_Notify_On_has_no_app_recipients()
    {
        Assert.Empty(NotifyService.RecipientsFor(NotifyEvents.NewVersion, Entry(NotifyEvents.Failure), Cfg));
        Assert.Empty(NotifyService.RecipientsFor(NotifyEvents.Packaged, Entry(NotifyEvents.NewVersion), Cfg));
        Assert.Empty(NotifyService.RecipientsFor(NotifyEvents.Downgrade, Entry(NotifyEvents.NewVersion), Cfg));
    }

    [Fact]
    public void Failure_adds_the_owners_and_IntegrityFailure_adds_security()
    {
        Assert.Equal(new[] { "tech@corp.example", "lead@corp.example", "owners@corp.example" }, NotifyService.RecipientsFor(NotifyEvents.Failure, Entry(NotifyEvents.Failure), Cfg));
        Assert.Equal(new[] { "owners@corp.example", "Tech@corp.example" }, NotifyService.RecipientsFor(NotifyEvents.Failure, Entry(NotifyEvents.NewVersion), Cfg));
        Assert.Equal(new[] { "security@corp.example", "owners@corp.example", "Tech@corp.example" }, NotifyService.RecipientsFor(NotifyEvents.IntegrityFailure, Entry(NotifyEvents.NewVersion), Cfg));
        Assert.Equal(new[] { "owners@corp.example", "Tech@corp.example" }, NotifyService.RecipientsFor(NotifyEvents.ProviderDegraded, Entry(), Cfg));
    }

    [Fact]
    public void Reminders_go_to_the_assignees_else_the_app_list()
    {
        var vs = new VersionState { Version = "1.0", AssignedTo = { "bob@corp.example" } };
        Assert.Equal(new[] { "bob@corp.example" }, NotifyService.RecipientsFor(NotifyEvents.EvaluationReminder, Entry(), Cfg, vs));
        Assert.Equal(new[] { "tech@corp.example", "lead@corp.example" }, NotifyService.RecipientsFor(NotifyEvents.EvaluationReminder, Entry(), Cfg, new VersionState()));
    }

    [Fact]
    public void RunSummary_goes_to_the_owners_when_switched_on()
    {
        Assert.Equal(new[] { "owners@corp.example", "Tech@corp.example" }, NotifyService.RecipientsFor(NotifyEvents.RunSummary, null, Cfg));
        var off = Config();
        off.Notifications.RunSummary = false;
        Assert.Empty(NotifyService.RecipientsFor(NotifyEvents.RunSummary, null, off));
    }
}

public class ReminderSelectionTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 26, 12, 0, 0, TimeSpan.Zero);

    private static (CatalogEntry, AppState) App(int reminderDays, EvaluationStatus? status, int notifiedDaysAgo, int? lastReminderDaysAgo = null)
    {
        var e = new CatalogEntry { Name = "App", Source = new SourceSpec { App = "App" } };
        e.Notify.ReminderDays = reminderDays;
        var vs = new VersionState { Version = "1.0", EvaluationStatus = status };
        vs.Notified[NotifyEvents.NewVersion] = Now.AddDays(-notifiedDaysAgo);
        if (lastReminderDaysAgo is { } d) vs.LastReminderUtc = Now.AddDays(-d);
        var s = new AppState { Name = "App" };
        s.Versions["1.0"] = vs;
        return (e, s);
    }

    [Fact]
    public void A_pending_version_older_than_ReminderDays_is_due()
    {
        Assert.Single(NotifyService.DueReminders(new[] { App(7, EvaluationStatus.Pending, 8) }, Now));
        Assert.Single(NotifyService.DueReminders(new[] { App(7, EvaluationStatus.InProgress, 7) }, Now));
        Assert.Empty(NotifyService.DueReminders(new[] { App(7, EvaluationStatus.Pending, 6) }, Now));
    }

    [Fact]
    public void A_recent_reminder_holds_it_back_and_an_old_one_does_not()
    {
        Assert.Empty(NotifyService.DueReminders(new[] { App(7, EvaluationStatus.Pending, 20, lastReminderDaysAgo: 1) }, Now));
        Assert.Single(NotifyService.DueReminders(new[] { App(7, EvaluationStatus.Pending, 20, lastReminderDaysAgo: 8) }, Now));
    }

    [Fact]
    public void Finished_versions_unknown_versions_and_ReminderDays_zero_are_never_due()
    {
        Assert.Empty(NotifyService.DueReminders(new[] { App(7, EvaluationStatus.Approved, 30) }, Now));
        Assert.Empty(NotifyService.DueReminders(new[] { App(7, EvaluationStatus.Rejected, 30) }, Now));
        Assert.Empty(NotifyService.DueReminders(new[] { App(7, null, 30) }, Now));
        Assert.Empty(NotifyService.DueReminders(new[] { App(0, EvaluationStatus.Pending, 30) }, Now));
        var (e, s) = App(7, EvaluationStatus.Pending, 30);
        s.Versions["1.0"].Notified.Clear();
        Assert.Empty(NotifyService.DueReminders(new[] { (e, s) }, Now));
    }
}

public class EvaluationTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 26, 9, 30, 0, TimeSpan.Zero);

    [Fact]
    public void Assigning_yourself_takes_a_pending_version_in_progress()
    {
        var vs = new VersionState { Version = "1.0", EvaluationStatus = EvaluationStatus.Pending };
        var changed = Evaluation.Apply(vs, Evaluation.ParseAssignees("me", () => "bob@corp.example"), null, null, "bob@corp.example", Now);
        Assert.Equal(new[] { "bob@corp.example" }, vs.AssignedTo);
        Assert.Equal(Now, vs.AssignedAt);
        Assert.Equal(EvaluationStatus.InProgress, vs.EvaluationStatus);
        Assert.Contains("assigned to bob@corp.example", changed);
    }

    [Fact]
    public void A_status_and_notes_are_recorded_with_the_author()
    {
        var vs = new VersionState { Version = "1.0", EvaluationStatus = EvaluationStatus.InProgress, AssignedTo = { "bob@corp.example" } };
        Evaluation.Apply(vs, null, EvaluationStatus.Rejected, "crashes on start", "bob@corp.example", Now);
        Evaluation.Apply(vs, null, null, "vendor confirmed", "ann@corp.example", Now.AddHours(1));
        Assert.Equal(EvaluationStatus.Rejected, vs.EvaluationStatus);
        Assert.Equal(new[] { "bob@corp.example" }, vs.AssignedTo);
        Assert.Equal("2026-10-26 09:30 bob@corp.example: crashes on start" + Environment.NewLine + "2026-10-26 10:30 ann@corp.example: vendor confirmed", vs.EvaluationNotes);
    }

    [Fact]
    public void Assigning_others_keeps_an_explicit_status_and_an_approved_version_stays_approved()
    {
        var vs = new VersionState { Version = "1.0", EvaluationStatus = EvaluationStatus.Approved };
        Evaluation.Apply(vs, Evaluation.ParseAssignees("ann@corp.example; me, ann@corp.example", () => "bob@corp.example"), null, null, "bob@corp.example", Now);
        Assert.Equal(new[] { "ann@corp.example", "bob@corp.example" }, vs.AssignedTo);
        Assert.Equal(EvaluationStatus.Approved, vs.EvaluationStatus);
        Evaluation.Apply(vs, new[] { "ann@corp.example" }, EvaluationStatus.Pending, null, "bob@corp.example", Now);
        Assert.Equal(EvaluationStatus.Pending, vs.EvaluationStatus);
    }

    [Fact]
    public void Nothing_to_change_is_an_error()
        => Assert.Throws<ArgumentException>(() => Evaluation.Apply(new VersionState(), Array.Empty<string>(), null, "  ", "bob", Now));
}

public class NotifyModelTests
{
    [Fact]
    public void The_app_model_carries_the_previous_version_the_admin_center_links_and_the_assign_command()
    {
        var e = new CatalogEntry { Name = "7zip", DisplayName = "7-Zip", Company = "Igor Pavlov", Source = new SourceSpec { App = "7zip" } };
        e.Evaluation.Steps.AddRange(new[] { "Install", "Open an archive" });
        e.Notify.AssignTo.Add("tech@corp.example");
        var s = new AppState { Name = "7zip", CurrentVersion = "24.09" };
        var old = s.GetOrAddVersion("24.08");
        old.Stages[StageNames.Acquire] = new StageRecord { Status = StageStatus.Succeeded };
        old.DiscoveredUtc = DateTimeOffset.UtcNow.AddDays(-30);
        var older = s.GetOrAddVersion("24.07");
        older.Stages[StageNames.Acquire] = new StageRecord { Status = StageStatus.Succeeded };
        older.DiscoveredUtc = DateTimeOffset.UtcNow.AddDays(-60);
        var vs = s.GetOrAddVersion("24.09");
        vs.PublishIds[PublishStage.PublishKey("00000000-0000-0000-0000-000000000001", "Igor Pavlov 7-Zip 24.09")] = "app-1";

        var m = NotifyModel.ForApp(e, s, vs, null, null, @"D:\b", @"D:\p.intunewin", "run-1");
        Assert.Equal("24.08", m["PreviousVersion"]);
        Assert.Equal("AlwaysBlueService evaluate --name 7zip --version 24.09 --assign me", m["AssignCommand"]);
        Assert.Equal("tech@corp.example", m["AssignedTo"]);
        var apps = Assert.IsType<List<Dictionary<string, object?>>>(m["IntuneApps"]);
        Assert.Single(apps);
        Assert.Equal(NotifyModel.AdminCenterAppUrl + "app-1", apps[0]["Url"]);
        Assert.Equal("00000000-0000-0000-0000-000000000001", apps[0]["Tenant"]);
        Assert.Equal(new[] { "Install", "Open an archive" }, Assert.IsType<List<string>>(m["Steps"]));
        Assert.Equal(@"D:\b", m["BundlePath"]);
    }

    [Fact]
    public void The_run_model_splits_updated_and_failed_apps()
    {
        var run = new RunRecord { RunId = "r1", StartedUtc = DateTimeOffset.UtcNow.AddMinutes(-2), EndedUtc = DateTimeOffset.UtcNow };
        run.Apps.Add(new AppRunSummary { Name = "A", Outcome = AppOutcome.Succeeded, Version = "1.0" });
        run.Apps.Add(new AppRunSummary { Name = "B", Outcome = AppOutcome.Failed, FailedStage = "Discover", ErrorCode = "AB2003", Error = "boom" });
        run.Apps.Add(new AppRunSummary { Name = "C", Outcome = AppOutcome.NothingNew, Detail = "Already at 2.0" });
        var m = NotifyModel.ForRun(run);
        Assert.Equal("1", m["Succeeded"]);
        Assert.Equal("1", m["Failed"]);
        Assert.Single(Assert.IsType<List<Dictionary<string, object?>>>(m["Updated"]));
        var failures = Assert.IsType<List<Dictionary<string, object?>>>(m["Failures"]);
        Assert.Equal("Discover [AB2003] boom", failures[0]["Detail"]);
        Assert.Equal(3, Assert.IsType<List<Dictionary<string, object?>>>(m["Apps"]).Count);
    }
}

/// <summary>The orchestrator with a notifier whose SMTP is not configured: every hook is a log line, never a change of outcome.</summary>
public class NotifyFailureSafetyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ab-notify-" + Guid.NewGuid().ToString("N"));
    private readonly AlwaysBlueConfig _cfg;
    private readonly MemoryLog _log = new();

    public NotifyFailureSafetyTests()
    {
        var catalogDir = Path.Combine(_root, "catalog");
        Directory.CreateDirectory(catalogDir);
        var cfgPath = Path.Combine(_root, "alwaysblue.json");
        File.WriteAllText(cfgPath, JsonSerializer.Serialize(new { Paths = new { DataRoot = _root, CatalogPath = catalogDir }, Notifications = new { Owners = new[] { "owners@corp.example" } } }));
        _cfg = AlwaysBlueConfig.Load(cfgPath);
        var entry = new CatalogEntry { Name = "Bad", DisplayName = "Bad", Source = new SourceSpec { App = "Bad" }, Packaging = new PackagingSpec { Enabled = false } };
        entry.Notify.To.Add("tech@corp.example");
        new CatalogStore(catalogDir).Save(entry);
    }

    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch (IOException) { } }

    [Fact]
    public async Task A_failure_without_SMTP_is_a_warning_and_the_app_still_fails_normally()
    {
        var store = new JsonStateStore(_cfg.Paths.StatePath);
        using var host = new RunspaceHost(new RunspaceHostOptions(), _log);
        var notify = new NotifyService(_cfg, host, store, _log);
        IStage Stage(string n) => n == StageNames.Discover
            ? new FakeStage(n, _ => throw new AlwaysBlueException(ErrorClass.Integrity, ErrorCodes.IntegritySha256, "hash mismatch"))
            : new FakeStage(n, _ => StageOutcome.Ok());
        var orch = new RunOrchestrator(_cfg, new CatalogStore(_cfg.Paths.ResolvedCatalogPath), store, StageNames.Order.Select(Stage).ToList(), NullJobSink.Instance, _log) { Notifier = notify };
        var run = await orch.RunAsync(new RunOptions(), CancellationToken.None);

        Assert.Equal(1, run.Failed);
        Assert.Equal(ErrorCodes.IntegritySha256, run.Apps[0].ErrorCode);
        Assert.Contains(_log.Entries, l => l.Level == LogLevel.Warn && l.Component == "Notify" && l.Message.Contains("IntegrityFailure") && l.Message.Contains("SMTP not configured"));
        // The run summary wanted to go out too, and was held back the same way.
        Assert.Contains(_log.Entries, l => l.Level == LogLevel.Warn && l.Component == "Notify" && l.Message.Contains("RunSummary"));
    }
}
