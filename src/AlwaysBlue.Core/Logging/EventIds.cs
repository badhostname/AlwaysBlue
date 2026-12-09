// AlwaysBlue.Core: the event ids AlwaysBlue writes to its Event Viewer log, so a monitor can alert on an id
// instead of reading text. One id per run outcome, per service event and per error class (AB1..AB9).
using System.Text.RegularExpressions;

namespace AlwaysBlue.Logging;

public enum EventKind { Information, Warning, Error }

public static class EventIds
{
    // Runs
    public const int RunStarted = 1000;
    public const int RunFinished = 1001;
    public const int RunFinishedWithFailures = 1002;
    public const int RunNotStarted = 1003;
    // The service
    public const int ServiceStarted = 1100;
    public const int ServiceStopping = 1101;
    public const int ServiceRunStopped = 1102;
    // Configuration
    public const int ConfigurationInvalid = 1200;
    // Recovery
    public const int CrashRecovered = 1300;
    // Anything else
    public const int Warning = 2000;
    public const int Error = 3000;
    /// <summary>AB1xxx transient, AB2xxx provider ... AB9xxx fatal: 3100, 3200 ... 3900.</summary>
    public static int ForErrorClass(char digit) => 3000 + (digit - '0') * 100;

    private static readonly Regex Code = new(@"\[AB([1-9])\d{3}\]", RegexOptions.Compiled);

    /// <summary>
    /// The event a log line becomes: its id and kind, or null when it is not worth an event (Info chatter). The run
    /// and service lines are recognised by their component and wording (the orchestrator's and the host's).
    /// </summary>
    public static (int Id, EventKind Kind)? Classify(LogLevel level, string message, string? component)
    {
        var m = Code.Match(message);
        switch (level)
        {
            case LogLevel.Verbose:
                return null;
            case LogLevel.Info:
                if (component == "Run")
                {
                    if (message.StartsWith("Run ", StringComparison.Ordinal) && message.Contains(" finished:", StringComparison.Ordinal)) return (RunFinished, EventKind.Information);
                    if (message.Contains("app(s) due", StringComparison.Ordinal)) return (RunStarted, EventKind.Information);
                }
                if (component == "Service")
                {
                    if (message.Contains("service started", StringComparison.OrdinalIgnoreCase)) return (ServiceStarted, EventKind.Information);
                    if (message.Contains("service stopping", StringComparison.OrdinalIgnoreCase)) return (ServiceStopping, EventKind.Information);
                }
                return null;
            case LogLevel.Warn:
                if (component == "Run" && message.StartsWith("Run ", StringComparison.Ordinal) && message.Contains(" finished:", StringComparison.Ordinal)) return (RunFinishedWithFailures, EventKind.Warning);
                if (component == "Run" && message.Contains("Another run holds the lock", StringComparison.Ordinal)) return (RunNotStarted, EventKind.Warning);
                if (component == "Run" && message.Contains("did not finish", StringComparison.Ordinal) && message.Contains("crash", StringComparison.OrdinalIgnoreCase)) return (CrashRecovered, EventKind.Warning);
                if (component == "Service" && message.Contains("stopped after", StringComparison.Ordinal)) return (ServiceRunStopped, EventKind.Warning);
                if (m.Success) return (ForErrorClass(m.Groups[1].Value[0]), EventKind.Warning);
                return (Warning, EventKind.Warning);
            default:
                if (message.Contains("Invalid configuration", StringComparison.Ordinal) || message.Contains("configuration is invalid", StringComparison.OrdinalIgnoreCase)) return (ConfigurationInvalid, EventKind.Error);
                if (m.Success) return (ForErrorClass(m.Groups[1].Value[0]), EventKind.Error);
                return (Error, EventKind.Error);
        }
    }
}
