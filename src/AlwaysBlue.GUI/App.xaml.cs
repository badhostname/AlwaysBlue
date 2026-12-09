// Ported from Unwrapped: src/Unwrapped.GUI/App.xaml.cs - keep near-verbatim; port fixes by diff.
// AlwaysBlue: the startup scaffolding (class handlers, exception hooks, splash,
// service graph, field-help propagation) is near-verbatim; the enterprise
// policy, the update probe and gates, MSAL, the tenant store, the cache purge
// and the engine wiring are removed - they return with their phases.
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AlwaysBlue.Models;
using AlwaysBlue.Services;
using AlwaysBlue.ViewModels;
using AlwaysBlue.Views;

namespace AlwaysBlue;

public partial class App : Application
{
    /// <summary>
    /// Per-user named mutex signalling other instances at startup (non-blocking;
    /// every launch is a full instance - shared state is instance-safe).
    /// </summary>
    private Mutex? _singleInstanceMutex;

    private static ServiceRegistry? _registry;

    /// <summary>
    /// Resolves a singleton from the composition registry. Valid only after
    /// startup has built the graph; throws otherwise (a caller running before
    /// the graph exists is a bug, not a recoverable state).
    /// </summary>
    public static T GetService<T>() where T : class =>
        _registry?.Get<T>() ?? throw new InvalidOperationException(
            $"App.GetService<{typeof(T).Name}>() called before the service graph was built.");

    /// <summary>Non-throwing resolve: null before the graph exists or when nothing is registered (the GUI tests build no graph).</summary>
    public static T? TryGetService<T>() where T : class
        => _registry is not null && _registry.TryGet<T>(out var svc) ? svc : null;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // AlwaysBlue: only AlwaysBlue.exe starts the app. Another host that
        // creates App just for its resources (the GUI tests) gets no splash,
        // no main window and no error dialogs on the desktop.
        if (System.Reflection.Assembly.GetEntryAssembly() != typeof(App).Assembly) return;

        // The wheel standard for every ScrollViewer, list and table in the
        // app (a gentle pixel step, inner scrollables first). Views set
        // nothing; see SmoothScroll.
        Helpers.SmoothScroll.Install();

        // Global ComboBox wheel fix: a closed ComboBox otherwise swallows the
        // wheel and changes its selection mid-page-scroll. Registered as a
        // CLASS handler, not an implicit style - a style-based hookup shadowed
        // Wpf.Ui's themed dropdown look. The handler bails when the dropdown is
        // open, so open dropdowns still wheel-scroll their items.
        Helpers.ScrollBubbling.RegisterClassHandler(typeof(System.Windows.Controls.ComboBox));

        // An open dropdown is a separate popup window that cannot follow a
        // scrolling page: a wheel over the list scrolls the list, any scroll
        // of the page around it closes the list (see ScrollBubbling).
        Helpers.ScrollBubbling.RegisterDropDownScrollGuard();

        // Click-to-caret for every text input in the app.
        Helpers.ClickToCaret.Register();

        // Stall attribution breadcrumb: record every click's target so a
        // [STALL] log line can name what the user did right before a freeze.
        EventManager.RegisterClassHandler(typeof(Window),
            UIElement.PreviewMouseDownEvent,
            new MouseButtonEventHandler((_, args) =>
            {
                if (args.OriginalSource is not DependencyObject src) return;
                var element = src as FrameworkElement;
                var name = element?.Name;
                var desc = string.IsNullOrEmpty(name)
                    ? src.GetType().Name
                    : $"{src.GetType().Name} \"{name}\"";
                UiStallMonitor.RecordInput(desc);
                if (UiTrace.Enabled)
                    UiTrace.Log($"click: {desc}");
            }), handledEventsToo: true);

        _singleInstanceMutex = new Mutex(initiallyOwned: true,
            name: "Local\\AlwaysBlue.SingleInstance", out var createdNew);
        AppLogger.Info(createdNew
            ? "Application starting"
            : "Application starting (additional instance -- another AlwaysBlue is already running)");

        // Truthful instance registry (pid lock) + close-request channel. A
        // request drives the normal close pipeline.
        InstanceCoordinator.RegisterInstance();
        InstanceCoordinator.CloseRequested += () => Dispatcher.BeginInvoke(() =>
        {
            AppLogger.Info("InstanceCoordinator: close requested by another instance");
            if (MainWindow is Views.MainWindow main)
                main.BeginClose(Services.CloseReason.SiblingCloseRequest);
            else
                Shutdown();   // still at the splash - nothing to save
        });

        // --- Unhandled exception hooks ---

        DispatcherUnhandledException += (_, args) =>
        {
            AppLogger.Exception("DispatcherUnhandledException", args.Exception);
            SafeFireAndForget.Run(
                () => FluentDialog.ShowExceptionAsync("unexpected error", args.Exception),
                "dispatcher-unhandled-dialog");
            args.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            var ex = args.ExceptionObject as Exception
                     ?? new Exception("Non-Exception object thrown: " + args.ExceptionObject);
            AppLogger.Exception(
                $"AppDomain.UnhandledException (terminating={args.IsTerminating})", ex);
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            AppLogger.Exception("TaskScheduler.UnobservedTaskException", args.Exception);
            args.SetObserved();
        };

        SafeFireAndForget.Run(StartupCoreAsync, "startup", showDialog: true);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Drop the pid registration (deletes its file).
        InstanceCoordinator.ReleaseInstance();

        // Drain the log queue so pending entries land on disk before exit.
        AppLogger.FlushAndShutdown();

        try
        {
            _singleInstanceMutex?.ReleaseMutex();
        }
        catch { /* not owned; can happen on the "already running" exit path */ }
        finally
        {
            _singleInstanceMutex?.Dispose();
            _singleInstanceMutex = null;
        }
        base.OnExit(e);
    }

    public static event Action<string>? ThemeChanged;

    /// <summary>
    /// Current editor theme name ("vs-dark" / "vs"). Unwrapped feeds this to
    /// its Monaco editors; AlwaysBlue keeps the seam for the editors that
    /// arrive with the policy phase.
    /// </summary>
    public static string CurrentEditorTheme { get; private set; } = "vs-dark";

    /// <summary>
    /// Applies a theme by name: "Dark", "Light", or a custom imported theme.
    /// The engine lives in <see cref="ThemeService"/>.
    /// </summary>
    public static void ApplyTheme(string? themeName) => ThemeService.Apply(themeName);

    /// <summary>Called by <see cref="ThemeService"/> after every apply so
    /// any subscriber follows the theme.</summary>
    internal static void NotifyThemeApplied(string editorTheme)
    {
        CurrentEditorTheme = editorTheme;
        ThemeChanged?.Invoke(editorTheme);
    }

    private async Task StartupCoreAsync()
    {
        // Exceptions propagate out to SafeFireAndForget which logs + shows a dialog.
        UiStallMonitor.Start(Dispatcher);
        var perf = System.Diagnostics.Stopwatch.StartNew();

        // Load settings first so the correct theme is applied before any window appears
        var settings = SettingsService.Load();
        UiTrace.Enabled = settings.VerboseUiTrace;
        if (UiTrace.Enabled) AppLogger.Info("UiTrace: verbose UI tracing is ON (Settings toggle)");

        AppLogger.Info($"Applying theme: {settings.Theme}");
        ApplyTheme(settings.Theme);

        // Prevent the default OnLastWindowClose from shutting the app down when
        // the splash closes before the main window has been shown.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        AppLogger.Info("Showing SplashWindow");
        var splash = new SplashWindow();
        splash.Show();

        // No update probe yet (Velopack arrives with the installer phase):
        // the splash shows briefly so the launch reads the same as the
        // sister apps, then continues.
        splash.Vm.StatusText = "Starting...";
        await Task.Delay(TimeSpan.FromMilliseconds(600));
        splash.Vm.StatusText = string.Empty;
        splash.Vm.Continue();

        var splashOk = await splash.ResultTask;
        if (!splashOk)
        {
            AppLogger.Info("Splash cancelled - shutting down");
            splash.Close();
            Shutdown();
            return;
        }

        // Build the service graph.
        AppLogger.Info("Creating services and view models");
        var registry = new ServiceRegistry();
        registry.Register(settings);
        var jobTracker = registry.Register(new BackgroundJobTracker());
        var logsVm = registry.Register(new LogsViewModel());
        var catalogSource = registry.Register(new CatalogSource());
        // AlwaysBlue.Core: config, catalog policy, state and the orchestrator; the
        // runspace pool opens on the first run, not at startup.
        var core = registry.Register(new CorePipelineService(jobTracker));
        // What the configuration and the policies' bundles know about tenants, sites and domains
        // (refreshed off the UI thread when the catalog changes or a run finishes).
        var known = registry.Register(new KnownEnvironmentService(core));
        // The technician's sign-in (MSAL, created on first use): one state per known tenant (alwaysblue.json's
        // and the bundles'), its tokens handed to every PowerShell call as $Global:WrappTokenMap.
        var auth = new AuthSession(core.Config, WindowHelper.GetMainWindowHwnd);
        auth.UseTenants(() => known.AllTenants);
        known.Changed += auth.NotifyTenantsChanged;
        registry.Register<IAuthSession>(auth);
        registry.Register(auth);
        core.TokenMapProvider = auth.BuildTokenMap;
        // The Catalog's winget list, descriptions and icons (downloads happen in the background, on demand).
        // Left null in the test host, so no test downloads anything.
        core.Metadata = CatalogMetadata.Create(core);
        // Settings > Tenants, Sites and Domains, written to alwaysblue.json; the account flyout adds tenants through it.
        var environment = registry.Register(new EnvironmentEditorViewModel(core.Config, auth, known));
        var accountVm = registry.Register(new AccountViewModel(auth, environment));
        var mainVm = registry.Register(new MainViewModel(jobTracker, accountVm));
        // Settings shows (read-only) the pipeline configuration the GUI really runs with, and edits the environment.
        registry.Register(new SettingsViewModel(settings, core.Config, auth, environment));
        var appsVm = registry.Register(new AppsViewModel(core));
        registry.Register(new BundlesViewModel(core));
        var catalogVm = registry.Register(new CatalogViewModel(catalogSource, jobTracker, core, appsVm));
        var homeVm = registry.Register(new HomeViewModel(catalogVm, core));
        // The nav rail's loading bars and count bubbles follow these views.
        mainVm.WatchNav(catalogVm, appsVm, homeVm, core);
        registry.Register(new RunsViewModel(jobTracker, core, auth, known));
        registry.Register(new ActivityViewModel(core));
        _registry = registry;

        var window = new Views.MainWindow(mainVm, logsVm);

        // ShutdownMode flips to OnMainWindowClose below, so the close itself
        // ends the process; OnExit drains the log. The sign-in's refresh
        // handles are released with it (the cache file keeps the accounts).
        window.Closed += (_, _) =>
        {
            AppLogger.Info("MainWindow closed - shutting down");
            try { auth.Dispose(); } catch (Exception ex) { AppLogger.Warn($"[MSAL] dispose failed ({ex.Message})"); }
            try { core.Dispose(); } catch (Exception ex) { AppLogger.Warn($"Core: dispose failed ({ex.Message})"); }
        };

        AppLogger.Info("Showing MainWindow");
        window.Show();
        // The notification-area icon: the overall status, and a notification when a run (the service's too) ends.
        TrayService? tray = null;
        try { tray = new TrayService(core, homeVm); }
        catch (Exception ex) { AppLogger.Warn($"Tray: not shown ({ex.Message})"); }
        window.Closed += (_, _) => tray?.Dispose();
        // A run whose sign-in ran out asks for a fresh one mid-run (the account dialog); the balloon says why it appeared.
        auth.SignInNeededMidRun += tenant => AppsViewModel.Post(() => tray?.Show(new[]
        {
            new RunToast("Sign in to continue publishing",
                $"The sign-in to {(string.IsNullOrWhiteSpace(tenant.Name) ? tenant.Key : tenant.Name)} ran out. Sign in again in the account dialog to let the run go on.",
                null, false),
        }));
        splash.Close();

        ShutdownMode = ShutdownMode.OnMainWindowClose;
        MainWindow   = window;
        AppLogger.Info($"[PERF] startup: work total {perf.ElapsedMilliseconds}ms");

        // The catalog loads itself in the background (a job on the status
        // bar); Home's counts follow it.
        catalogVm.Load();
        appsVm.Load();
        // The PowerShell pool opens now, in the background, rather than when the first action needs it.
        core.WarmUp();
        // An update stopped the AlwaysBlue service and its after-update hook did not start it again: start it now.
        _ = Task.Run(Services.ServiceUpdateControl.StartAfterUpdate);

        // If the primary settings.json was corrupt at load, tell the user now
        // that the UI is up -- silently swallowing this would look like their
        // settings vanished for no reason.
        if (SettingsService.PrimaryWasCorruptOnLoad)
        {
            SafeFireAndForget.Run(
                () => FluentDialog.ShowWarningAsync(
                    "Settings recovered",
                    "Your settings file could not be read and appeared to be corrupt. AlwaysBlue has " +
                    "recovered from a backup where possible, otherwise it started from defaults. " +
                    "Review Settings and save to write a clean file."),
                "settings-corrupt-warn");
        }
    }

    /// <summary>
    /// Invoked from the FieldLabel style's Loaded EventSetter. If the label has
    /// a ToolTip, copy it to the first input sibling in the same logical parent
    /// so the user sees the same help text whether they hover the label or the
    /// input. Explicit ToolTips already set on the input are preserved.
    /// </summary>
    private void FieldLabel_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBlock label) return;
        if (label.ToolTip is null) return;
        PropagateFieldHelp(label, label.ToolTip);
    }

    /// <summary>
    /// Copies a label's help tooltip onto its associated input. Looks in the
    /// label's logical parent first; when that yields no input, falls back to
    /// the grandparent, but only at inputs that FOLLOW the label's own panel -
    /// a preceding input belongs to a different field. Shared by the
    /// FieldLabel style's Loaded hook and <see cref="Controls.FieldLabelRow"/>.
    /// </summary>
    internal static void PropagateFieldHelp(FrameworkElement labelRoot, object tooltip)
    {
        var parent = System.Windows.LogicalTreeHelper.GetParent(labelRoot);
        if (parent is null) return;

        var target = FindFirstInput(parent, labelRoot);
        if (target is null && System.Windows.LogicalTreeHelper.GetParent(parent) is { } grandparent)
            target = FindFirstInputAfter(grandparent, parent);

        if (target is null || target.ToolTip is not null) return;
        // A bound ToolTip reads null while enabled - setting a local value
        // would silently kill the binding.
        if (System.Windows.Data.BindingOperations.GetBindingBase(
                target, FrameworkElement.ToolTipProperty) is not null) return;
        target.ToolTip = tooltip;
        System.Windows.Controls.ToolTipService.SetShowOnDisabled(target, true);
    }

    private static System.Windows.Controls.Control? FindFirstInput(
        System.Windows.DependencyObject parent,
        System.Windows.DependencyObject exclude)
    {
        foreach (var child in System.Windows.LogicalTreeHelper.GetChildren(parent))
        {
            if (ReferenceEquals(child, exclude)) continue;
            if (child is System.Windows.Controls.TextBox
                     or System.Windows.Controls.ComboBox
                     or System.Windows.Controls.CheckBox
                     or System.Windows.Controls.PasswordBox
                     or System.Windows.Controls.DatePicker
                     or System.Windows.Controls.RadioButton
                     or System.Windows.Controls.Slider)
                return (System.Windows.Controls.Control)child;
            if (child is System.Windows.DependencyObject dep)
            {
                var found = FindFirstInput(dep, exclude);
                if (found is not null) return found;
            }
        }
        return null;
    }

    /// <summary>
    /// Like <see cref="FindFirstInput"/> but only considers logical children
    /// AFTER <paramref name="afterSubtree"/> - used for the grandparent
    /// fallback so a label never adopts an input rendered before it.
    /// </summary>
    private static System.Windows.Controls.Control? FindFirstInputAfter(
        System.Windows.DependencyObject parent,
        System.Windows.DependencyObject afterSubtree)
    {
        var passed = false;
        foreach (var child in System.Windows.LogicalTreeHelper.GetChildren(parent))
        {
            if (ReferenceEquals(child, afterSubtree)) { passed = true; continue; }
            if (!passed) continue;
            if (child is System.Windows.Controls.TextBox
                     or System.Windows.Controls.ComboBox
                     or System.Windows.Controls.CheckBox
                     or System.Windows.Controls.PasswordBox
                     or System.Windows.Controls.DatePicker
                     or System.Windows.Controls.RadioButton
                     or System.Windows.Controls.Slider)
                return (System.Windows.Controls.Control)child;
            if (child is System.Windows.DependencyObject dep)
            {
                var found = FindFirstInput(dep, afterSubtree);
                if (found is not null) return found;
            }
        }
        return null;
    }
}
