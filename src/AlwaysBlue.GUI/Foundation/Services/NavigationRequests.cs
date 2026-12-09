// Ported from Unwrapped: src/Unwrapped.GUI/Foundation/Services/NavigationRequests.cs - keep near-verbatim; port fixes by diff.
// AlwaysBlue: a way for a view to send the person somewhere else in the app -
// the Breakdown's "Manage properties…", a column header's "Properties…",
// Compare's key-property chooser, a value in the Properties section opened
// in the explorer. The main window owns navigation and listens here; a
// section the policy hides stays unreachable (the window redirects Home).
using AlwaysBlue.Models;

namespace AlwaysBlue.Services;

public static class NavigationRequests
{
    /// <summary>Raised on the UI thread: the section to show, and the object family it should open on (or null).</summary>
    public static event Action<NavigationSection, string?>? Requested;

    public static void Open(NavigationSection section, string? family = null) => Requested?.Invoke(section, family);
}
