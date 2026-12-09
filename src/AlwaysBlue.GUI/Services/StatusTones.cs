// AlwaysBlue: one place that says how a status looks. Apps, Runs, Home and the
// nav bubbles show the same word in the same colour (theme brushes
// Status<Tone>BgBrush / FgBrush) with the same glyph.
namespace AlwaysBlue.Services;

public enum StatusTone
{
    Neutral,
    Info,
    Running,
    Success,
    Warning,
    Error,
}

public static class StatusTones
{
    /// <summary>The tone of a status word as AlwaysBlue writes it (Apps' status, a job's state, an evaluation).</summary>
    public static StatusTone For(string? status) => (status ?? "").Trim() switch
    {
        "Succeeded" or "Nothing new" or "Approved" or "Confirmed" or "Up to date" or "Current" or "Published" => StatusTone.Success,
        "Failed" or "Invalid" or "Rejected" => StatusTone.Error,
        "Degraded" or "Paused" or "Pinned" or "Waiting" or "Awaiting evaluation" or "Pending" or "Suggested" or "Passed over" => StatusTone.Warning,
        "Running" or "In progress" or "InProgress" or "Loading" => StatusTone.Running,
        "Never run" or "New version" or "Found" => StatusTone.Info,
        _ => StatusTone.Neutral,
    };

    /// <summary>A Segoe MDL2 glyph per tone, so the status reads without colour too.</summary>
    public static string Glyph(StatusTone tone) => tone switch
    {
        StatusTone.Success => "",  // check
        StatusTone.Error => "",    // cross
        StatusTone.Warning => "",  // warning
        StatusTone.Running => "",  // play
        StatusTone.Info => "",     // info
        _ => "",                   // dash
    };

    public static string BackgroundKey(StatusTone tone) => $"Status{tone}BgBrush";
    public static string ForegroundKey(StatusTone tone) => $"Status{tone}FgBrush";
}
