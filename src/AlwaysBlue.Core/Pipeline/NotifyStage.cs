// AlwaysBlue.Core: Notify stage adapter: Send-AlwaysBlueNotification for the
// happy path (NewVersion after a publish, Packaged when publishing is off).
// Failure-class events never reach this stage; NotifyService sends them from
// the orchestrator's catch block.
using AlwaysBlue.Catalog;
using AlwaysBlue.Services;
using AlwaysBlue.State;

namespace AlwaysBlue.Pipeline;

public sealed class NotifyStage : IStage
{
    private readonly NotifyService _notify;
    public string Name => StageNames.Notify;

    public NotifyStage(NotifyService notify) => _notify = notify;

    /// <summary>
    /// NewVersion when the version is published (Publish done and app ids recorded) and nobody was told;
    /// Packaged when it is wrapped, publishing is off for the app, and nobody was told; else null.
    /// A version whose event was already sent (a resumed or forced run) gets nothing.
    /// </summary>
    public static string? ChooseEvent(CatalogEntry entry, VersionState vs, bool publishEnabled)
    {
        if (vs.StageDone(StageNames.Publish) && vs.PublishIds.Count > 0)
            return vs.Notified.ContainsKey(NotifyEvents.NewVersion) ? null : NotifyEvents.NewVersion;
        if (!publishEnabled && vs.StageDone(StageNames.Package))
            return vs.Notified.ContainsKey(NotifyEvents.Packaged) ? null : NotifyEvents.Packaged;
        return null;
    }

    public async Task<StageOutcome> ExecuteAsync(AppRunContext ctx, IProgress<StageEvent> progress, CancellationToken ct)
    {
        var e = ctx.Entry;
        if (!ctx.Config.Features.Notify) return StageOutcome.Skip("Notifications disabled");
        var vs = ctx.VersionState;
        if (vs is null) return StageOutcome.Skip("Nothing to notify");

        var publishEnabled = e.Publish.Enabled && ctx.Config.Features.Publish;
        var ev = ChooseEvent(e, vs, publishEnabled);
        if (ev is null)
        {
            if (vs.Notified.Count > 0) return StageOutcome.Skip($"Already sent: {string.Join(", ", vs.Notified.Keys)}");
            return StageOutcome.Skip(publishEnabled ? "Nothing to notify: not published" : "Nothing to notify: not packaged");
        }
        if (!e.Notify.On.Contains(ev, StringComparer.OrdinalIgnoreCase)) return StageOutcome.Skip($"{ev} is not in Notify.On");
        if (!_notify.Configured) return StageOutcome.Skip("SMTP not configured (Smtp.Host)");

        var to = NotifyService.RecipientsFor(ev, e, ctx.Config, vs);
        if (to.Count == 0) return StageOutcome.Skip($"{ev}: no recipients (Notify.To / Notify.AssignTo)");

        var dryRun = ctx.Options.DryRun || ctx.Config.Features.DryRun;
        if (ev == NotifyEvents.NewVersion && !dryRun)
        {
            // The version enters evaluation when its technicians hear about it.
            vs.EvaluationStatus ??= EvaluationStatus.Pending;
            if (vs.AssignedTo.Count == 0 && e.Notify.AssignTo.Count > 0)
            {
                vs.AssignedTo = e.Notify.AssignTo.ToList();
                vs.AssignedAt = DateTimeOffset.UtcNow;
            }
        }

        progress.Report(new StageEvent(e.Name, Name, StageKind.Progress, dryRun ? $"Rendering {ev} (dry run)" : $"Sending {ev} to {string.Join(", ", to)}"));
        var model = NotifyModel.ForApp(e, ctx.State, vs, ctx.Artifact, ctx.Candidate, ctx.BundlePath, ctx.IntunewinPath, ctx.Options.RunId);
        var r = await _notify.SendAsync(ev, model, to, preview: dryRun, ct).ConfigureAwait(false);
        if (dryRun)
        {
            ctx.Log.Info($"{e.Name}: dry run, would send {ev} to {string.Join(", ", to)}: {r.Subject}", Name);
            return StageOutcome.Ok($"would send {ev} to {string.Join(", ", to)} (dry run): {r.Subject}");
        }
        vs.Notified[ev] = DateTimeOffset.UtcNow;
        vs.Stages[Name] = new StageRecord { Status = StageStatus.Succeeded, CompletedUtc = DateTimeOffset.UtcNow, Detail = $"{ev} to {string.Join(", ", to)}" };
        ctx.Job.SetDetail("Notified", $"{ev}: {string.Join(", ", to)}");
        return StageOutcome.Ok($"{ev} sent to {string.Join(", ", to)}: {r.Subject}");
    }
}
