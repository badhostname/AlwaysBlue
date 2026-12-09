// AlwaysBlue: Settings > Updates - the version running, a check of the release
// feed (GitHub badhostname/AlwaysBlue), and "Update and restart", which stops the
// AlwaysBlue service, downloads the release and restarts on it (UpdateService).
// A development build says so and offers nothing. Checked once in the
// background when the card is first shown; never applied without the technician.
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AlwaysBlue.Services;
using Velopack;

namespace AlwaysBlue.ViewModels;

public sealed partial class UpdatesViewModel : ObservableObject
{
    private readonly UpdateService _updates;
    private UpdateInfo? _available;
    private bool _checkedOnce;

    public UpdatesViewModel(UpdateService? updates = null)
    {
        _updates = updates ?? new UpdateService();
        _status = _updates.IsInstalled
            ? "Not checked yet."
            : "This copy was not installed with the AlwaysBlue installer (a development build), so it does not update itself.";
    }

    public string VersionText => $"{AppInfo.NameAndVersion}";
    public string FeedText => _updates.Feed;
    public bool IsInstalled => _updates.IsInstalled;

    [ObservableProperty] private string _status;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private int _progress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate))]
    private string? _availableVersion;
    public bool HasUpdate => AvailableVersion is not null;

    /// <summary>The first time the card shows: one check in the background.</summary>
    public void CheckOnce()
    {
        if (_checkedOnce || !IsInstalled) return;
        _checkedOnce = true;
        _ = CheckAsync();
    }

    [RelayCommand]
    private async Task CheckAsync()
    {
        if (!IsInstalled || IsBusy) return;
        IsBusy = true;
        Status = "Checking for a newer version...";
        try
        {
            _available = await Task.Run(_updates.CheckAsync);
            AvailableVersion = _available?.TargetFullRelease.Version.ToString();
            Status = _available is null
                ? $"AlwaysBlue is up to date (checked {DateTime.Now:HH:mm})."
                : $"Version {AvailableVersion} is available. Update and restart stops the AlwaysBlue service, installs it, and starts the service again.";
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Update: the check failed ({ex.Message})");
            Status = $"The check failed: {ex.Message}";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task ApplyAsync()
    {
        if (_available is not { } info || IsBusy) return;
        IsBusy = true;
        Status = $"Stopping the service and downloading {AvailableVersion}...";
        try
        {
            var why = await Task.Run(() => _updates.ApplyAsync(info, p => Post(() => Progress = p)));
            // Returns only when the update could not go ahead; otherwise AlwaysBlue restarts into the new version.
            if (why is not null) Status = why;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Update: applying failed ({ex.Message})");
            Status = $"The update failed: {ex.Message}";
        }
        finally { IsBusy = false; }
    }

    private static void Post(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }
}
