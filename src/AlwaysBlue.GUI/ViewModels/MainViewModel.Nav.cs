// AlwaysBlue: what the nav rail shows beside each item - a thin loading bar
// while the view reads its lists, and a count bubble (versions awaiting
// evaluation on Home, apps that need attention on Apps, jobs running on Runs).
// Kept apart from the ported MainViewModel.cs.
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using AlwaysBlue.Services;

namespace AlwaysBlue.ViewModels;

public sealed partial class NavStatus : ObservableObject
{
    [ObservableProperty] private bool _catalogBusy;
    [ObservableProperty] private bool _appsBusy;
    [ObservableProperty] private bool _runsBusy;
    /// <summary>Versions published and not evaluated yet (Home's Awaiting evaluation).</summary>
    [ObservableProperty] private int _awaitingEvaluation;
    /// <summary>Apps that are Failed, Degraded or Invalid.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAppsNewVersions))]
    private int _appsNeedingAttention;

    /// <summary>Enabled apps whose last check found a newer version not taken yet (Home's "new versions not taken").</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAppsNewVersions))]
    private int _appsNewVersions;

    /// <summary>The rail shows icons only (MainViewModel.IsNavCollapsed): one bubble fits over an icon's corner.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAppsNewVersions))]
    private bool _navCollapsed;

    /// <summary>The new-versions bubble shows beside the attention one; collapsed, it yields to the attention one (the more pressing count).</summary>
    public bool ShowAppsNewVersions => AppsNewVersions > 0 && (!NavCollapsed || AppsNeedingAttention == 0);
}

public partial class MainViewModel
{
    /// <summary>The rail's loading bars and count bubbles.</summary>
    public NavStatus NavStatus { get; } = new();

    /// <summary>Follows the views' loading and counts (called once by the composition root, on the UI thread).</summary>
    public void WatchNav(CatalogViewModel catalog, AppsViewModel apps, HomeViewModel home, CorePipelineService core)
    {
        NavStatus.CatalogBusy = catalog.IsLoading;
        catalog.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CatalogViewModel.IsLoading)) NavStatus.CatalogBusy = catalog.IsLoading;
        };
        void AppsChanged(object? _, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(AppsViewModel.IsLoading) or nameof(AppsViewModel.Subtitle) or null)
            {
                NavStatus.AppsBusy = apps.IsLoading;
                NavStatus.AppsNeedingAttention = apps.NeedingAttention;
                NavStatus.AppsNewVersions = apps.NewVersions;
            }
        }
        apps.PropertyChanged += AppsChanged;
        AppsChanged(null, new PropertyChangedEventArgs(null));
        NavStatus.NavCollapsed = IsNavCollapsed;
        PropertyChanged += (_, e) => { if (e.PropertyName == nameof(IsNavCollapsed)) NavStatus.NavCollapsed = IsNavCollapsed; };
        NavStatus.AwaitingEvaluation = home.Awaiting.Count;
        home.Awaiting.CollectionChanged += (_, _) => NavStatus.AwaitingEvaluation = home.Awaiting.Count;
        NavStatus.RunsBusy = core.IsRunning;
        core.RunningChanged += running =>
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.CheckAccess()) NavStatus.RunsBusy = running;
            else dispatcher.BeginInvoke(() => NavStatus.RunsBusy = running);
        };
    }
}
