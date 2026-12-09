// AlwaysBlue: updates through Velopack from the GitHub releases of
// badhostname/AlwaysBlue (ALWAYSBLUE_UPDATE_URL names another feed: a GitHub
// repository, an https folder or a share). A development build is not
// installed and never updates. Applying an update stops the AlwaysBlue service
// first (ServiceUpdateControl), downloads, and restarts the GUI on the new
// version; the new version starts the service again.
using System.IO;
using Velopack;
using Velopack.Sources;

namespace AlwaysBlue.Services;

public sealed class UpdateService
{
    public const string DefaultFeed = "https://github.com/badhostname/AlwaysBlue";

    private readonly Lazy<UpdateManager?> _manager;

    public UpdateService(string? feed = null)
    {
        Feed = string.IsNullOrWhiteSpace(feed) ? (Environment.GetEnvironmentVariable("ALWAYSBLUE_UPDATE_URL") is { Length: > 0 } env ? env : DefaultFeed) : feed;
        _manager = new Lazy<UpdateManager?>(Create);
    }

    public string Feed { get; }

    /// <summary>Installed by the Velopack installer (a development or portable build is not).</summary>
    public bool IsInstalled => _manager.Value is { IsInstalled: true, IsPortable: false };

    private UpdateManager? Create()
    {
        try
        {
            if (Feed.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
                return new UpdateManager(new GithubSource(Feed.TrimEnd('/'), accessToken: null, prerelease: false));
            if (Path.IsPathRooted(Feed) && !Feed.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                return new UpdateManager(new SimpleFileSource(new DirectoryInfo(Feed)));
            return new UpdateManager(Feed);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Update: the update feed {Feed} cannot be used ({ex.Message})");
            return null;
        }
    }

    /// <summary>The newer release on the feed, or null when this is the newest (or the build is not installed).</summary>
    public async Task<UpdateInfo?> CheckAsync()
    {
        if (!IsInstalled || _manager.Value is not { } mgr) return null;
        return await mgr.CheckForUpdatesAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Stops the service, downloads the release and restarts AlwaysBlue on it. Returns why it could not, or never returns
    /// (the process exits into the updater).
    /// </summary>
    public async Task<string?> ApplyAsync(UpdateInfo info, Action<int>? progress)
    {
        if (_manager.Value is not { } mgr) return "AlwaysBlue is not installed from its installer, so it cannot update itself.";
        if (ServiceUpdateControl.StopForUpdate(TimeSpan.FromSeconds(60)) is { } why) return why;
        try
        {
            await mgr.DownloadUpdatesAsync(info, progress).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Nothing was replaced: the service goes back to work on this version.
            ServiceUpdateControl.StartAfterUpdate();
            return $"The update could not be downloaded: {ex.Message}";
        }
        AppLogger.Info($"Update: applying {info.TargetFullRelease.Version} and restarting");
        mgr.ApplyUpdatesAndRestart(info.TargetFullRelease);
        return null;
    }
}
