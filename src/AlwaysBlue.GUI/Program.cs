// Ported from Unwrapped: src/Unwrapped.GUI/Program.cs - keep near-verbatim; port fixes by diff.
// AlwaysBlue: Velopack's hook processor runs first (as in Wrapp's Program.cs). Its
// update hooks stop the AlwaysBlue service before the install folder is replaced
// and start it again after, since the service runs from that folder.
using System;
using AlwaysBlue.Services;
using Velopack;

namespace AlwaysBlue;

/// <summary>
/// Explicit entry point (csproj StartupObject). Keep this method free of
/// anything with side effects (logging, mutexes, settings) so an installer
/// hook invocation stays instant and clean.
/// </summary>
public static class Program
{
    [STAThread]
    public static void Main()
    {
        // AlwaysBlue has no stylus/touch features, yet WPF routes every mouse
        // event through the WISP stylus stack - a code path captured UI-freeze
        // stacks were parked in. Disabling it removes that plumbing entirely;
        // touch degrades to standard mouse promotion. Must be set before any
        // WPF type loads.
        AppContext.SetSwitch("Switch.System.Windows.Input.Stylus.DisableStylusAndTouchSupport", true);

        // Installer and updater hooks return here and exit; a normal start falls through.
        // Updates are applied only when the technician asks (Settings > Updates), never at start.
        VelopackApp.Build()
            .SetAutoApplyOnStartup(false)
            .OnBeforeUpdateFastCallback(_ => ServiceUpdateControl.StopForUpdate(TimeSpan.FromSeconds(12)))
            .OnAfterUpdateFastCallback(_ => ServiceUpdateControl.StartAfterUpdate())
            .OnBeforeUninstallFastCallback(_ => ServiceUpdateControl.StopForUpdate(TimeSpan.FromSeconds(25)))
            .Run();

        App.Main();
    }
}
