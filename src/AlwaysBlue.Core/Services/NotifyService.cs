// AlwaysBlue.Core: the notifier. One place decides who hears about an event,
// renders and sends it through Send-AlwaysBlueNotification (the module owns
// the templates and the transport), and remembers what went out. The
// orchestrator calls it for failures, downgrades, reminders and the run
// summary; the Notify stage calls it for NewVersion and Packaged. Every entry
// point the orchestrator uses is failure-safe: a mail problem is a Warn line.
using AlwaysBlue.Catalog;
using AlwaysBlue.Config;
using AlwaysBlue.Logging;
using AlwaysBlue.Pipeline;
using AlwaysBlue.PowerShell;
using AlwaysBlue.State;

namespace AlwaysBlue.Services;

public sealed class NotifyService
{
    private readonly AlwaysBlueConfig _cfg;
    private readonly RunspaceHost _host;
    private readonly IStateStore _store;
    private readonly IAbLog _log;
    private const string Component = "Notify";

    public NotifyService(AlwaysBlueConfig cfg, RunspaceHost host, IStateStore store, IAbLog log)
    {
        _cfg = cfg;
        _host = host;
        _store = store;
        _log = log;
    }

    public sealed record SendResult(bool Sent, string? Subject, IReadOnlyList<string> To, string Detail, string? HtmlBody = null, string? TextBody = null);

    /// <summary>Features.Notify.</summary>
    public bool Enabled => _cfg.Features.Notify;

    /// <summary>Smtp.Host is set.</summary>
    public bool Configured => !string.IsNullOrWhiteSpace(_cfg.Smtp.Host);

    // -----------------------------------------------------------------------
    // Pure decisions (unit tested)
    // -----------------------------------------------------------------------

    /// <summary>
    /// Who gets an event. The app's own list (Notify.To, and AssignTo for NewVersion) only when the
    /// event is in Notify.On; the global Owners and Security lists always get theirs. Reminders go to
    /// the assignees, else Notify.To, regardless of Notify.On (Notify.ReminderDays = 0 turns them off).
    /// </summary>
    public static IReadOnlyList<string> RecipientsFor(string ev, CatalogEntry? entry, AlwaysBlueConfig cfg, VersionState? vs = null)
    {
        var to = new List<string>();
        var listed = entry is not null && entry.Notify.On.Contains(ev, StringComparer.OrdinalIgnoreCase);
        switch (ev)
        {
            case NotifyEvents.NewVersion:
                if (listed) { to.AddRange(entry!.Notify.To); to.AddRange(vs is { AssignedTo.Count: > 0 } ? vs.AssignedTo : entry.Notify.AssignTo); }
                break;
            case NotifyEvents.Packaged:
            case NotifyEvents.Downgrade:
                if (listed) to.AddRange(entry!.Notify.To);
                break;
            case NotifyEvents.Failure:
                if (listed) to.AddRange(entry!.Notify.To);
                to.AddRange(cfg.Notifications.Owners);
                break;
            case NotifyEvents.IntegrityFailure:
                if (listed) to.AddRange(entry!.Notify.To);
                to.AddRange(cfg.Notifications.Security);
                to.AddRange(cfg.Notifications.Owners);
                break;
            case NotifyEvents.ProviderDegraded:
                if (listed) to.AddRange(entry!.Notify.To);
                to.AddRange(cfg.Notifications.Owners);
                break;
            case NotifyEvents.EvaluationReminder:
                if (entry is not null) to.AddRange(vs is { AssignedTo.Count: > 0 } ? vs.AssignedTo : entry.Notify.To);
                break;
            case NotifyEvents.RunSummary:
                if (cfg.Notifications.RunSummary) to.AddRange(cfg.Notifications.Owners);
                break;
        }
        return to.Select(a => a?.Trim() ?? "").Where(a => a.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>IntegrityFailure for AB3xxx, ProviderDegraded when this failure tipped the app into Degraded, else Failure.</summary>
    public static string FailureEvent(AlwaysBlueException ex, bool becameDegraded)
    {
        if (ex.Class == ErrorClass.Integrity || ex.Code.StartsWith("AB3", StringComparison.Ordinal)) return NotifyEvents.IntegrityFailure;
        if (becameDegraded) return NotifyEvents.ProviderDegraded;
        return NotifyEvents.Failure;
    }

    /// <summary>The Discover stage's downgrade skip, recognised by its text until DiscoverStage carries a flag.</summary>
    public static bool IsDowngrade(string? detail)
        => detail is not null && (detail.Contains("is lower than the recorded", StringComparison.OrdinalIgnoreCase)
                                  || detail.Contains("downgrade", StringComparison.OrdinalIgnoreCase)
                                  || detail.Contains("rollback", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Versions still Pending or InProgress whose NewVersion mail (or last reminder) is older than
    /// the app's Notify.ReminderDays. ReminderDays 0 means never.
    /// </summary>
    public static IReadOnlyList<(CatalogEntry Entry, AppState State, VersionState Version)> DueReminders(IEnumerable<(CatalogEntry Entry, AppState State)> apps, DateTimeOffset now)
    {
        var due = new List<(CatalogEntry, AppState, VersionState)>();
        foreach (var (entry, state) in apps)
        {
            var days = entry.Notify.ReminderDays;
            if (days <= 0) continue;
            var interval = TimeSpan.FromDays(days);
            foreach (var vs in state.Versions.Values)
            {
                if (vs.EvaluationStatus is not (EvaluationStatus.Pending or EvaluationStatus.InProgress)) continue;
                if (!vs.Notified.TryGetValue(NotifyEvents.NewVersion, out var told)) continue;
                var last = vs.LastReminderUtc is { } r && r > told ? r : told;
                if (now - last >= interval) due.Add((entry, state, vs));
            }
        }
        return due;
    }

    // -----------------------------------------------------------------------
    // Sending
    // -----------------------------------------------------------------------

    /// <summary>
    /// Renders and sends one event through Send-AlwaysBlueNotification. With preview, renders only.
    /// Throws AlwaysBlueException (AB1004 for SMTP, AB4009 for a missing template); callers in the
    /// orchestrator wrap it, the Notify stage lets it fail the stage.
    /// </summary>
    public async Task<SendResult> SendAsync(string ev, IReadOnlyDictionary<string, object?> model, IReadOnlyList<string> to, bool preview, CancellationToken ct)
    {
        if (to.Count == 0) return new SendResult(false, null, to, "no recipients");
        if (!preview && !Configured) throw new AlwaysBlueException(ErrorClass.Fatal, ErrorCodes.FatalConfig, "SMTP not configured (Smtp.Host)");

        var smtp = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Host"] = _cfg.Smtp.Host ?? "",
            ["Port"] = _cfg.Smtp.Port,
            ["UseStartTls"] = _cfg.Smtp.UseStartTls,
            ["From"] = string.IsNullOrWhiteSpace(_cfg.Smtp.From) ? $"alwaysblue@{Environment.MachineName.ToLowerInvariant()}" : _cfg.Smtp.From,
        };
        var r = await _host.InvokeAsync(@"
param($Event, $Model, $To, $Smtp, $CredentialRef, $Provider, $Vault, $SecretsPath, $UserName, $TemplatesPath, $Preview)
$ErrorActionPreference = 'Stop'
if ($CredentialRef -and -not $Preview) {
    if (Get-Command -Name Resolve-AlwaysBlueSecret -ErrorAction SilentlyContinue) {
        $s = @{ Reference = $CredentialRef; Provider = $Provider; Path = $SecretsPath; AsCredential = $true; UserName = $UserName }
        if ($Vault) { $s['Vault'] = $Vault }
        $Smtp['Credential'] = Resolve-AlwaysBlueSecret @s
    }
    else { Write-Warning 'Resolve-AlwaysBlueSecret is not available; sending without SMTP credentials' }
}
$p = @{ Event = $Event; Model = $Model; To = [string[]]$To; Smtp = $Smtp }
if ($TemplatesPath) { $p['TemplatesPath'] = $TemplatesPath }
if ($Preview) { $p['Preview'] = $true }
Send-AlwaysBlueNotification @p
", new Dictionary<string, object?>
        {
            ["Event"] = ev, ["Model"] = model, ["To"] = to.ToArray(), ["Smtp"] = smtp,
            ["CredentialRef"] = string.IsNullOrWhiteSpace(_cfg.Smtp.Credential) ? null : _cfg.Smtp.Credential,
            ["Provider"] = _cfg.Secrets.Provider, ["Vault"] = _cfg.Secrets.Vault,
            ["SecretsPath"] = Path.Combine(_cfg.Paths.StatePath, "secrets"),
            ["UserName"] = string.IsNullOrWhiteSpace(_cfg.Smtp.From) ? "smtp" : _cfg.Smtp.From,
            ["TemplatesPath"] = _cfg.Paths.ResolvedMailTemplatesPath, ["Preview"] = preview,
        }, null, ct).ConfigureAwait(false);
        foreach (var w in r.Warnings) _log.Warn(w, Component);
        if (r.HadErrors) throw PsErrors.ToException(r, ErrorCodes.TransientSmtp, "Send-AlwaysBlueNotification");
        var o = r.Output.LastOrDefault(x => x.Str("Status") is not null)
                ?? throw new AlwaysBlueException(ErrorClass.Transient, ErrorCodes.TransientSmtp, "Send-AlwaysBlueNotification returned no result");
        return new SendResult(o.Bool("Sent"), o.Str("Subject"), o.Strings("To"), o.Str("Detail") ?? "", o.Str("HtmlBody"), o.Str("TextBody"));
    }

    // -----------------------------------------------------------------------
    // Orchestrator hooks: never throw
    // -----------------------------------------------------------------------

    /// <summary>Failure, IntegrityFailure or ProviderDegraded for an app whose run just failed. The state is saved by the caller.</summary>
    public async Task NotifyAppFailureAsync(AppRunContext ctx, AlwaysBlueException ex, string failedStage, bool becameDegraded, bool dryRun, CancellationToken ct)
    {
        var ev = FailureEvent(ex, becameDegraded);
        await TrySendAsync(ev, ctx.Entry, ctx.VersionState, dryRun,
            () => NotifyModel.ForFailure(ctx, ex, failedStage, ev == NotifyEvents.IntegrityFailure ? _store.QuarantinePath : null), ct).ConfigureAwait(false);
    }

    /// <summary>Downgrade: once per reported version, remembered on the current version's record.</summary>
    public async Task NotifyDowngradeAsync(AppRunContext ctx, string? detail, bool dryRun, CancellationToken ct)
    {
        var current = ctx.State.CurrentVersion is { } cv && ctx.State.Versions.TryGetValue(cv, out var v) ? v : null;
        var key = $"{NotifyEvents.Downgrade}:{ctx.State.LastSeenVersion ?? "?"}";
        if (current is not null && current.Notified.ContainsKey(key)) return;
        var sent = await TrySendAsync(NotifyEvents.Downgrade, ctx.Entry, null, dryRun, () => NotifyModel.ForDowngrade(ctx, detail), ct).ConfigureAwait(false);
        if (sent && current is not null) current.Notified[key] = DateTimeOffset.UtcNow;
    }

    /// <summary>RunSummary to the owners, only for a run that did something (never for an empty tick).</summary>
    public async Task NotifyRunSummaryAsync(RunRecord run, CancellationToken ct)
    {
        if (run.Succeeded == 0 && run.Failed == 0) return;
        await TrySendAsync(NotifyEvents.RunSummary, null, null, run.DryRun, () => NotifyModel.ForRun(run), ct).ConfigureAwait(false);
    }

    /// <summary>EvaluationReminder for every version still waiting past its app's ReminderDays.</summary>
    public async Task SendRemindersAsync(IReadOnlyList<CatalogEntry> entries, bool dryRun, CancellationToken ct)
    {
        if (!Enabled || !Configured) return;
        var now = DateTimeOffset.UtcNow;
        List<(CatalogEntry Entry, AppState State, VersionState Version)> due;
        try { due = DueReminders(entries.Select(e => (e, _store.GetApp(e.Name))), now).ToList(); }
        catch (Exception ex) { _log.Warn($"Reminders: could not read the state: {ex.Message}", Component); return; }
        foreach (var (entry, state, vs) in due)
        {
            if (ct.IsCancellationRequested) return;
            var sent = await TrySendAsync(NotifyEvents.EvaluationReminder, entry, vs, dryRun, () => NotifyModel.ForReminder(entry, state, vs, now), ct).ConfigureAwait(false);
            if (!sent) continue;
            vs.LastReminderUtc = now;
            try { _store.SaveApp(state); }
            catch (Exception ex) { _log.Warn($"{entry.Name}: reminder sent but the state could not be saved: {ex.Message}", Component); }
        }
    }

    /// <summary>End of run: the summary, then the reminders.</summary>
    public async Task AfterRunAsync(RunRecord run, IReadOnlyList<CatalogEntry> entries, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || !Enabled) return;
        await NotifyRunSummaryAsync(run, ct).ConfigureAwait(false);
        await SendRemindersAsync(entries, run.DryRun, ct).ConfigureAwait(false);
    }

    /// <summary>Sends (or previews in a dry run) and logs; true when a mail went out. Any problem is a Warn line.</summary>
    private async Task<bool> TrySendAsync(string ev, CatalogEntry? entry, VersionState? vs, bool dryRun, Func<IReadOnlyDictionary<string, object?>> model, CancellationToken ct)
    {
        var who = entry?.Name ?? "run";
        try
        {
            if (!Enabled) return false;
            var to = RecipientsFor(ev, entry, _cfg, vs);
            if (to.Count == 0) { _log.Info($"{who}: {ev} has no recipients; nothing sent", Component); return false; }
            if (!Configured) { _log.Warn($"{who}: {ev} not sent: SMTP not configured (Smtp.Host)", Component); return false; }
            var r = await SendAsync(ev, model(), to, preview: dryRun, ct).ConfigureAwait(false);
            if (dryRun) { _log.Info($"{who}: dry run, would send {ev} to {string.Join(", ", to)}: {r.Subject}", Component); return false; }
            _log.Info($"{who}: {ev} sent to {string.Join(", ", to)}: {r.Subject}", Component);
            return r.Sent;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            _log.Warn($"{who}: {ev} not sent: {ex.Message}", Component);
            return false;
        }
    }
}
