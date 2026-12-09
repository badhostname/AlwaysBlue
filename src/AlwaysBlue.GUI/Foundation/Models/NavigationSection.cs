// Ported from Unwrapped: src/Unwrapped.GUI/Foundation/Models/NavigationSection.cs - keep near-verbatim; port fixes by diff.
// AlwaysBlue's nav rail sections. Every section is always visible in this
// phase (the policy engine that hides sections in Unwrapped is not ported);
// Home and Settings can never be hidden. AlwaysBlue adds Activity (the dashboard of what runs did).
namespace AlwaysBlue.Models;

public enum NavigationSection
{
    Home,
    Catalog,
    Apps,
    Bundles,
    Runs,
    Activity,
    Logs,
    Settings,
}
