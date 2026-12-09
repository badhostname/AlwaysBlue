// Ported from Unwrapped: src/Unwrapped.GUI/Foundation/Models/AppSettings.cs - keep near-verbatim; port fixes by diff.
// AlwaysBlue: trimmed to what the shell needs (Theme, UpdateMode, LogLevel,
// VerboseUiTrace, DataRoot). The tenant list, the gate state, the update feed
// trust token, the cache purge flag, the sync scope and the explorer's
// per-family dictionaries are Unwrapped-only; SecretProtection (DPAPI) goes
// with the tenants and returns with the Intune publish phase.
namespace AlwaysBlue.Models;

public class AppSettings
{
    // UI color theme: "Dark", "Light", or a custom imported theme name.
    public string Theme { get; set; } = "Dark";

    /// <summary>
    /// "Auto", "NotifyOnly", or "Disabled". A plain string for now: the
    /// Velopack update channel arrives with the installer phase; the key is
    /// kept so a settings.json written then reads the same.
    /// </summary>
    public string UpdateMode { get; set; } = "Auto";

    /// <summary>
    /// Minimum level written to app.log: "Debug", "Info", "Warn" or "Error".
    /// The environment variable <c>ALWAYSBLUE_LOG_LEVEL</c> wins when set.
    /// </summary>
    public string LogLevel { get; set; } = "Info";

    /// <summary>
    /// Diagnostics: when true, UI interactions (navigation, clicks, dialogs,
    /// view builds) write [TRACE] lines to app.log - see <c>UiTrace</c>.
    /// Off by default; intended for reproducing freeze/stall reports.
    /// </summary>
    public bool VerboseUiTrace { get; set; }

    /// <summary>
    /// Where AlwaysBlue keeps its working data (downloads, packaging
    /// workspaces, run records). Empty = <c>%LOCALAPPDATA%\AlwaysBlue\Data</c>.
    /// </summary>
    public string DataRoot { get; set; } = string.Empty;
}
