// AlwaysBlue: the Windows service (AlwaysBlueService.exe serve) runs from the
// same install folder as the GUI, so an update cannot replace its files while it
// runs. Before an update the GUI (or Velopack's before-update hook) stops it and
// leaves a marker; after the update the new version's hook, or the GUI's next
// start, starts it again. The technician needs no elevation for this:
// scripts\Install-AlwaysBlueService.ps1 grants the installing user the right to
// start and stop this one service. Everything here is best effort and quick
// (Velopack gives a hook 15 seconds).
using System.IO;
using System.ServiceProcess;

namespace AlwaysBlue.Services;

public static class ServiceUpdateControl
{
    /// <summary>The service's name (Install-AlwaysBlueService.ps1, Host's AddWindowsService).</summary>
    public const string ServiceName = "AlwaysBlue";

    /// <summary>Left by a stop for an update: the service is started again after it.</summary>
    public static string MarkerPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AlwaysBlue", "service-stopped-for-update");

    /// <summary>The service's state, or null when it is not installed on this machine.</summary>
    public static ServiceControllerStatus? Status()
    {
        try
        {
            using var sc = new ServiceController(ServiceName);
            return sc.Status;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    /// <summary>
    /// Stops the service when it runs and leaves the marker. Null when it is stopped (or not installed); otherwise why it
    /// could not be stopped (no right to stop it, or it did not stop in time).
    /// </summary>
    public static string? StopForUpdate(TimeSpan wait)
    {
        try
        {
            using var sc = new ServiceController(ServiceName);
            if (sc.Status is ServiceControllerStatus.Stopped) return null;
            if (sc.Status is not ServiceControllerStatus.StopPending) sc.Stop();
            WriteMarker();
            sc.WaitForStatus(ServiceControllerStatus.Stopped, wait);
            AppLogger.Info($"Update: the {ServiceName} service was stopped for the update");
            return null;
        }
        catch (InvalidOperationException ex) when (ex.InnerException is System.ComponentModel.Win32Exception { NativeErrorCode: 1060 })
        {
            return null;   // not installed
        }
        catch (InvalidOperationException ex)
        {
            return $"The {ServiceName} service could not be stopped ({ex.InnerException?.Message ?? ex.Message}). Run scripts\\Install-AlwaysBlueService.ps1 once as an administrator (it lets you stop and start the service), or stop it yourself.";
        }
        catch (System.ServiceProcess.TimeoutException)
        {
            return $"The {ServiceName} service did not stop within {wait.TotalSeconds:0} seconds (a run may be finishing). Try again in a minute.";
        }
    }

    /// <summary>Starts the service when an update stopped it (the marker is there), and removes the marker.</summary>
    public static void StartAfterUpdate()
    {
        if (!File.Exists(MarkerPath)) return;
        try
        {
            using var sc = new ServiceController(ServiceName);
            if (sc.Status is ServiceControllerStatus.Stopped) sc.Start();
            AppLogger.Info($"Update: the {ServiceName} service was started again after the update");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            AppLogger.Warn($"Update: the {ServiceName} service could not be started again ({ex.InnerException?.Message ?? ex.Message}); start it yourself (Start-Service {ServiceName})");
        }
        finally
        {
            try { File.Delete(MarkerPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static void WriteMarker()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(MarkerPath)!);
            File.WriteAllText(MarkerPath, DateTimeOffset.UtcNow.ToString("o"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
