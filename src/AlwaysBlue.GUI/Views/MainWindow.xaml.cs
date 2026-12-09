// Ported from Unwrapped: src/Unwrapped.GUI/Views/MainWindow.xaml.cs - keep near-verbatim; port fixes by diff.
// AlwaysBlue: the close pipeline, min-size hook, jobs popup, About dialog and
// nav plumbing are near-verbatim; the account popup lives in Views/AccountPanel;
// the update handoff and the What's-New cards are removed with their subsystems;
// TaskbarIconGuard (ported from Wrapp) is attached as Wrapp does. AlwaysBlue addition: Ctrl+1..7 open the views in rail
// order (Window_PreviewKeyDown, ShortcutSection).
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using AlwaysBlue.Models;
using AlwaysBlue.Services;
using AlwaysBlue.ViewModels;
using RadioButton = System.Windows.Controls.RadioButton;
using CloseReason = AlwaysBlue.Services.CloseReason;
using Wpf.Ui.Controls;

namespace AlwaysBlue.Views;

public partial class MainWindow : FluentWindow
{
    private readonly MainViewModel _vm;
    private readonly LogsViewModel _logsVm;

    private bool _closeConfirmed;
    private bool _closePending;

    /// <summary>
    /// THE close pipeline: every close entry point - the X button, a sibling
    /// instance's close request - runs <see cref="CloseGuard.RunAsync"/> once,
    /// with the same cancellable prompts.
    /// </summary>
    private readonly CloseGuard _closeGuard;

    /// <summary>
    /// Public close entry for non-user reasons (sibling request). Mirrors the
    /// Closing handler's kickoff.
    /// </summary>
    public void BeginClose(CloseReason reason)
    {
        if (_closeConfirmed || _closePending) return;
        _closePending = true;
        _ = RunCloseAsync(reason);
    }

    // Section view instances (created once, reused on re-navigation)
    private HomeView? _homeView;
    private CatalogView? _catalogView;
    private AppsView? _appsView;
    private BundlesView? _bundlesView;
    private RunsView? _runsView;
    private ActivityView? _activityView;
    private LogsView? _logsView;
    private SettingsView? _settingsView;

    public MainWindow(MainViewModel vm, LogsViewModel logsVm)
    {
        InitializeComponent();
        _vm     = vm;
        _logsVm = logsVm;
        DataContext = vm;

        // Taskbar icon protection: class icon set at HWND creation (beats the
        // Win11 default-icon snapshot during our startup) + reassert on session
        // unlock, display and DPI changes. See TaskbarIconGuard.
        Helpers.TaskbarIconGuard.Attach(this);
        Helpers.TaskbarIconGuard.HookSessionUnlock(this);
        DpiChanged += (_, _) => Helpers.TaskbarIconGuard.Reassert(this);

        Loaded += (_, _) =>
        {
            FluentDialog.SetHost(RootDialogHost);
            NavHome.IsChecked = true;
            ContentArea.Content = GetOrCreatePage(NavigationSection.Home);
        };

        // Another view asks to take the person somewhere (Home's "Open the catalog").
        NavigationRequests.Requested += OnNavigationRequested;
        Closed += (_, _) => NavigationRequests.Requested -= OnNavigationRequested;

        // One close pipeline. No dirty scopes yet; the guard still owns the
        // background-jobs barrier and stays the single place a future dirty
        // scope (a bundle edit) plugs into.
        _closeGuard = new CloseGuard(
            new FluentCloseInteraction(),
            new CloseGuard.Jobs(
                HasActive:            () => _vm.JobTracker.HasActiveJobs,
                ActiveCount:          () => _vm.JobTracker.ActiveCount,
                MarkShuttingDown:     () => _vm.JobTracker.IsShuttingDown = true,
                RevertShutdown:       () => _vm.JobTracker.RevertShutdown(),
                CancelAllAndWaitAsync: async wait =>
                {
                    _vm.JobTracker.CancelAll();
                    await _vm.JobTracker.WaitAllAsync(wait);
                }));

        Closing += (_, e) =>
        {
            if (_closeConfirmed) return;
            e.Cancel = true;
            if (_closePending) return;
            _closePending = true;
            _ = RunCloseAsync(CloseReason.UserClose);
        };
    }

    // ------------------------------------------------------------------
    // Win32 minimum size enforcement
    // ------------------------------------------------------------------
    // FluentWindow uses custom WindowChrome, which can bypass the standard
    // WPF MinWidth/MinHeight during resize. Hooking WM_GETMINMAXINFO at the
    // Win32 level guarantees the OS enforces our minimum size before any WPF
    // layout occurs, so chrome buttons can never be pushed off-screen.

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (PresentationSource.FromVisual(this) is HwndSource source)
            source.AddHook(WndProc);
    }

    private const int WM_GETMINMAXINFO = 0x0024;

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_GETMINMAXINFO)
        {
            var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);

            // Convert DIP (device-independent pixels) to physical pixels
            var source = PresentationSource.FromVisual(this);
            double dpiX = 1.0, dpiY = 1.0;
            if (source?.CompositionTarget != null)
            {
                dpiX = source.CompositionTarget.TransformToDevice.M11;
                dpiY = source.CompositionTarget.TransformToDevice.M22;
            }

            mmi.ptMinTrackSize.x = (int)(MinWidth * dpiX);
            mmi.ptMinTrackSize.y = (int)(MinHeight * dpiY);

            Marshal.StructureToPtr(mmi, lParam, true);
            handled = true;
        }
        return IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    // ------------------------------------------------------------------

    /// <summary>The jobs list's body: a job's link goes elsewhere, so it closes the list first.</summary>
    private sealed class JobsPanel : StackPanel, FluentDialog.IClosableDialogContent
    {
        public event Action? CloseRequested;
        public void RequestClose() => CloseRequested?.Invoke();
    }

    private async void JobsButton_Click(object sender, RoutedEventArgs e)
    {
        var jobs = _vm.JobTracker.Jobs;
        var panel = new JobsPanel { MaxWidth = 700 };

        var headerRow = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerRow.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = "Current and recent background jobs.",
            FontSize = 12,
            TextWrapping = System.Windows.TextWrapping.Wrap,
            Foreground = FindBrush("TextSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center
        });
        var headerActions = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var clearButton = new System.Windows.Controls.Button
        {
            Content = "Clear completed",
            Padding = new Thickness(10, 4, 10, 4),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = TryFindResource("Help.BackgroundJobs.ClearCompleted") as string,
        };
        clearButton.Click += (_, __) => _vm.JobTracker.ClearCompleted();
        headerActions.Children.Add(clearButton);
        Grid.SetColumn(headerActions, 1);
        headerRow.Children.Add(headerActions);
        panel.Children.Add(headerRow);

        var itemsControl = new ItemsControl { ItemsSource = jobs };
        itemsControl.ItemTemplate = (DataTemplate)FindResource("JobCardTemplate");
        // AlwaysBlue: the cards' clocks tick while the list is open, and only then.
        Helpers.JobClock.SetTracker(itemsControl, _vm.JobTracker);
        // A job's link goes elsewhere (the view that started it): the list closes as it does.
        itemsControl.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler((_, a) =>
        {
            if (a.OriginalSource is FrameworkElement { Tag: "JobAction" }) panel.RequestClose();
        }));
        panel.Children.Add(itemsControl);

        var emptyPanel = new StackPanel
        {
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            Margin = new Thickness(0, 20, 0, 20)
        };
        emptyPanel.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = "",
            FontFamily = new System.Windows.Media.FontFamily("Segoe MDL2 Assets"),
            FontSize = 36, Foreground = FindBrush("TextMutedBrush"),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center, Opacity = 0.4
        });
        emptyPanel.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = "No background jobs", FontSize = 13,
            Foreground = FindBrush("TextMutedBrush"),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 0)
        });
        void UpdateEmpty(object? s, System.Collections.Specialized.NotifyCollectionChangedEventArgs a) =>
            emptyPanel.Visibility = jobs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        jobs.CollectionChanged += UpdateEmpty;
        emptyPanel.Visibility = jobs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        panel.Children.Add(emptyPanel);

        // Scrollable wrapper: long job lists get the app's gentle wheel
        // instead of the ContentDialog template viewer's raw fast scroll.
        await FluentDialog.ShowScrollableContentAsync("Background Jobs", panel, "Close");
        jobs.CollectionChanged -= UpdateEmpty;
        Helpers.JobClock.SetTracker(itemsControl, null);
    }

    private static System.Windows.Media.Brush FindBrush(string key) =>
        Application.Current.TryFindResource(key) as System.Windows.Media.Brush
        ?? System.Windows.Media.Brushes.Gray;

    /// <summary>
    /// Status-bar "About AlwaysBlue" info button - opens a FluentDialog with a
    /// splash-style header (large icon + app name + version) followed by the
    /// Markdown-rendered <c>Help.About.Overview</c> body.
    /// </summary>
    private async void AboutButton_Click(object sender, RoutedEventArgs e)
    {
        var help = TryFindResource("Help.About.Overview") as string;
        if (string.IsNullOrEmpty(help)) return;

        var panel = new System.Windows.Controls.StackPanel { MaxWidth = 580 };

        var headerStack = new System.Windows.Controls.StackPanel
        {
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 16),
        };
        headerStack.Children.Add(new System.Windows.Controls.Image
        {
            Source = new System.Windows.Media.Imaging.BitmapImage(
                new Uri("pack://application:,,,/AlwaysBlue;component/Assets/alwaysblue.png", UriKind.Absolute)),
            Width = 72,
            Height = 72,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 10),
        });
        System.Windows.Media.RenderOptions.SetBitmapScalingMode(
            headerStack.Children[^1],
            System.Windows.Media.BitmapScalingMode.HighQuality);
        headerStack.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = "AlwaysBlue",
            FontSize = 26,
            FontWeight = FontWeights.SemiBold,
            Foreground = FindBrush("TextPrimaryBrush"),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4),
        });
        headerStack.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = AppInfo.VersionDisplay,
            FontSize = 13,
            Foreground = FindBrush("TextSecondaryBrush"),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
        });
        panel.Children.Add(headerStack);

        // Markdown body (same renderer / spacing as every other help popup).
        var helpPanel = Controls.SectionHeader.BuildFormattedPanel(help, this);
        panel.Children.Add(helpPanel);

        await FluentDialog.ShowScrollableContentAsync("About AlwaysBlue", panel, "Close");
    }

    /// <summary>The one close path: run the guard; on Proceed, close for real.</summary>
    private async Task RunCloseAsync(CloseReason reason)
    {
        try
        {
            var outcome = await _closeGuard.RunAsync(reason);
            if (!outcome.Proceed) return;

            _closeConfirmed = true;
            // Unwrapped fix (candidate back-port to Wrapp): with no dirty
            // scopes and no jobs the guard completes SYNCHRONOUSLY, so
            // without a yield this Close() re-enters inside the original
            // Closing dispatch and throws InvalidOperationException
            // ("Cannot ... Close ... while a Window is closing") - leaving
            // the window permanently unclosable. Yielding lets the first
            // Closing event unwind before the confirmed close runs.
            await Task.Yield();
            Close();
        }
        finally { _closePending = false; }
    }

    /// <summary>CloseGuard's UI surface, implemented over FluentDialog.</summary>
    private sealed class FluentCloseInteraction : CloseGuard.IInteraction
    {
        public Task<bool> ConfirmCancelJobsAsync(int activeCount, string context)
            => FluentDialog.ShowSelectAsync(
                "Jobs still running",
                new System.Windows.Controls.TextBlock
                {
                    Text = context + $"{activeCount} background job(s) are still running. Stop them all and close?",
                    TextWrapping = System.Windows.TextWrapping.Wrap
                },
                "Close", "Cancel");
    }

    private void TitleDrag_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        else
            DragMove();
    }

    /// <summary>The section Ctrl+&lt;digit&gt; opens, in rail order (Home, Catalog, Apps, Runs, Activity, Bundles, Logs, Settings); null for any other key.</summary>
    public static NavigationSection? ShortcutSection(Key key, ModifierKeys modifiers)
    {
        if (modifiers != ModifierKeys.Control) return null;
        var digit = key is >= Key.D1 and <= Key.D9 ? key - Key.D1 + 1
            : key is >= Key.NumPad1 and <= Key.NumPad9 ? key - Key.NumPad1 + 1 : 0;
        return digit switch
        {
            1 => NavigationSection.Home,
            2 => NavigationSection.Catalog,
            3 => NavigationSection.Apps,
            4 => NavigationSection.Runs,
            5 => NavigationSection.Activity,
            6 => NavigationSection.Bundles,
            7 => NavigationSection.Logs,
            8 => NavigationSection.Settings,
            _ => null,
        };
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ShortcutSection(e.Key, Keyboard.Modifiers) is not { } section) return;
        OnNavigationRequested(section, null);
        e.Handled = true;
    }

    /// <summary>The Apps item's bubbles: a click lists those apps. The rail item under the bubble still opens Apps (the event goes on).</summary>
    private void NavAppsAttention_MouseDown(object sender, MouseButtonEventArgs e)
        => App.TryGetService<AppsViewModel>()?.Filter.NeedsAttention();

    private void NavAppsNewVersions_MouseDown(object sender, MouseButtonEventArgs e)
        => App.TryGetService<AppsViewModel>()?.Filter.NewVersions();

    private void NavButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton btn) return;
        if (!Enum.TryParse<NavigationSection>(btn.Tag?.ToString(), out var section)) return;

        _vm.CurrentSection = section;
        ContentArea.Content = GetOrCreatePage(section);
    }

    /// <summary>
    /// A view asked for a section: the rail follows and the page shows. The
    /// second argument (Unwrapped's object family) is unused here.
    /// </summary>
    private void OnNavigationRequested(NavigationSection section, string? family)
    {
        RadioButton? button = section switch
        {
            NavigationSection.Home => NavHome,
            NavigationSection.Catalog => NavCatalog,
            NavigationSection.Apps => NavApps,
            NavigationSection.Bundles => NavBundles,
            NavigationSection.Runs => NavRuns,
            NavigationSection.Activity => NavActivity,
            NavigationSection.Logs => NavLogs,
            NavigationSection.Settings => NavSettings,
            _ => null,
        };
        if (button is null) return;
        button.IsChecked = true;
        _vm.CurrentSection = section;
        ContentArea.Content = GetOrCreatePage(section);
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    /// <summary>Toggles the sidebar between labeled rows (168px) and centred
    /// icons only (54px). The NavItem/NavLabel styles react to
    /// <see cref="MainViewModel.IsNavCollapsed"/>; the column width is the
    /// only view-side concern.</summary>
    private void NavCollapse_Click(object sender, RoutedEventArgs e)
    {
        _vm.IsNavCollapsed = !_vm.IsNavCollapsed;
        SidebarColumn.Width = new GridLength(_vm.IsNavCollapsed ? 54 : 168);
    }

    private object? GetOrCreatePage(NavigationSection section)
    {
        Services.UiTrace.Log($"nav: {section}");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var page = CreatePageCore(section);
        // First construction of a heavy view is a real dispatcher cost; log it
        // ALWAYS when noticeable so slow navigation reports carry numbers.
        if (sw.ElapsedMilliseconds > 100)
            Services.AppLogger.Info($"[PERF] view built: {section} in {sw.ElapsedMilliseconds}ms");
        return page;
    }

    private object? CreatePageCore(NavigationSection section)
    {
        switch (section)
        {
            case NavigationSection.Home:
                _homeView ??= new HomeView { DataContext = App.GetService<HomeViewModel>() };
                return _homeView;

            case NavigationSection.Catalog:
                _catalogView ??= new CatalogView { DataContext = App.GetService<CatalogViewModel>() };
                return _catalogView;

            case NavigationSection.Apps:
                _appsView ??= new AppsView { DataContext = App.GetService<AppsViewModel>() };
                return _appsView;

            case NavigationSection.Bundles:
                _bundlesView ??= new BundlesView { DataContext = App.GetService<BundlesViewModel>() };
                return _bundlesView;

            case NavigationSection.Runs:
                _runsView ??= new RunsView { DataContext = App.GetService<RunsViewModel>() };
                return _runsView;

            case NavigationSection.Activity:
                _activityView ??= new ActivityView { DataContext = App.GetService<ActivityViewModel>() };
                return _activityView;

            case NavigationSection.Logs:
                _logsView ??= new LogsView { DataContext = _logsVm };
                return _logsView;

            case NavigationSection.Settings:
                _settingsView ??= new SettingsView();
                return _settingsView;

            default:
                return null;
        }
    }
}
