// AlwaysBlue.Core: Windows Event Log sink. Writes to AlwaysBlue's own log (Event Viewer > Applications and
// Services Logs > AlwaysBlue) under the "AlwaysBlue" source: run boundaries, warnings and errors, with one event
// id per outcome and per error class (EventIds), so SCOM, Sentinel or a plain Event Viewer filter sees a failed
// run without reading CMTrace files. Info chatter stays out. Creating the log needs administrator rights once
// (Install-AlwaysBlueService.ps1 does it); without it the sink stays silent and says so, it never breaks a run.
using System.Diagnostics;
using System.Runtime.Versioning;

namespace AlwaysBlue.Logging;

[SupportedOSPlatform("windows")]
public sealed class EventLogSink : IAbLog, IDisposable
{
    public const string Source = "AlwaysBlue";
    public const string LogName = "AlwaysBlue";

    private readonly EventLog? _log;
    private readonly string _component;

    public bool Available => _log is not null;
    public string? Unavailable { get; }
    /// <summary>The log the source is registered in: AlwaysBlue, or Application for a source an older install created there.</summary>
    public string? ActualLogName { get; }

    public EventLogSink(IAbLog? diagnostics = null)
    {
        _component = "EventLog";
        try
        {
            string logName;
            if (EventLog.SourceExists(Source))
            {
                logName = EventLog.LogNameFromSourceName(Source, ".");
                if (!string.Equals(logName, LogName, StringComparison.OrdinalIgnoreCase))
                    diagnostics?.Warn($"Event Log source '{Source}' is registered in the {logName} log, not in AlwaysBlue's own: run scripts/Install-AlwaysBlueService.ps1 (or, as administrator, delete the source and create it in the '{LogName}' log) to move it", _component);
            }
            else
            {
                EventLog.CreateEventSource(new EventSourceCreationData(Source, LogName));
                logName = LogName;
                diagnostics?.Info($"Event Log '{LogName}' with source '{Source}' created", _component);
            }
            _log = new EventLog(logName) { Source = Source };
            ActualLogName = logName;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
        {
            Unavailable = $"Event Log source '{Source}' is not available ({ex.GetType().Name}: {ex.Message}). Run once as administrator, or scripts/Install-AlwaysBlueService.ps1, to create it.";
            diagnostics?.Warn(Unavailable, _component);
        }
    }

    public void Info(string message, string? component = null) => Write(LogLevel.Info, message, component);
    public void Warn(string message, string? component = null) => Write(LogLevel.Warn, message, component);
    public void Error(string message, string? component = null) => Write(LogLevel.Error, message, component);
    public void Exception(string context, Exception ex, string? component = null)
        => Write(LogLevel.Error, $"{context}: {ex.GetType().Name}: {ex.Message}", component);

    private void Write(LogLevel level, string message, string? component)
    {
        if (_log is null) return;
        if (EventIds.Classify(level, message, component) is not { } e) return;
        try
        {
            var text = $"[{component ?? "AlwaysBlue"}] {Redactor.Redact(message)}";
            if (text.Length > 31_000) text = text[..31_000];
            var type = e.Kind switch { EventKind.Error => EventLogEntryType.Error, EventKind.Warning => EventLogEntryType.Warning, _ => EventLogEntryType.Information };
            _log.WriteEntry(text, type, e.Id);
        }
        catch (Exception) { /* the Event Log is a convenience, never a failure path */ }
    }

    public void Dispose() => _log?.Dispose();
}
