// AlwaysBlue: the notification-area icon. Its tooltip is the overall status
// (Home's StatusSummary); once a minute it reads the newest run records - the
// service's runs as well as this window's - and shows a notification for apps
// that failed or took a new version (RunToastPlanner, muted sources left out).
// Clicking the notification opens AlwaysBlue at the app's row in Apps (or at
// Runs for a summary); the icon's menu opens the window or Apps. Created by
// App.OnStartup only, so the test host never shows one.
using System.IO;
using System.Windows;
using System.Windows.Threading;
using AlwaysBlue.Catalog;
using AlwaysBlue.Models;
using AlwaysBlue.ViewModels;
using Forms = System.Windows.Forms;

namespace AlwaysBlue.Services;

public sealed class TrayService : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly CorePipelineService _core;
    private readonly HomeViewModel _home;
    private readonly DispatcherTimer _timer;
    private DateTimeOffset _seenUntil = DateTimeOffset.UtcNow;
    private string? _clickApp;

    public TrayService(CorePipelineService core, HomeViewModel home)
    {
        _core = core;
        _home = home;
        _icon = new Forms.NotifyIcon { Text = "AlwaysBlue", Visible = true };
        try
        {
            var stream = Application.GetResourceStream(new Uri("pack://application:,,,/AlwaysBlue;component/Assets/alwaysblue.ico"))?.Stream;
            if (stream is not null) using (stream) _icon.Icon = new System.Drawing.Icon(stream);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException) { AppLogger.Warn($"Tray: no icon ({ex.Message})"); }

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open AlwaysBlue", null, (_, _) => Open(null, NavigationSection.Home));
        menu.Items.Add("Open Apps", null, (_, _) => Open(null, NavigationSection.Apps));
        menu.Items.Add("Open Runs", null, (_, _) => Open(null, NavigationSection.Runs));
        _icon.ContextMenuStrip = menu;
        _icon.DoubleClick += (_, _) => Open(null, NavigationSection.Home);
        _icon.BalloonTipClicked += (_, _) => Open(_clickApp, _clickApp is null ? NavigationSection.Runs : NavigationSection.Apps);

        home.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(HomeViewModel.Overall)) SetStatus(home.Overall); };
        SetStatus(home.Overall);

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _timer.Tick += (_, _) => CheckRuns();
        _timer.Start();
        AppLogger.Info("Tray: notification-area icon shown");
    }

    /// <summary>The icon's tooltip: the overall status (Windows keeps 127 characters).</summary>
    public void SetStatus(StatusSummary summary)
    {
        var text = $"AlwaysBlue: {summary.Title}";
        _icon.Text = text.Length > 127 ? text[..124] + "..." : text;
    }

    /// <summary>Shows the notifications of runs that ended since the last look, and refreshes Home (and so the tooltip).</summary>
    public void CheckRuns()
    {
        IReadOnlyList<State.RunRecord> runs;
        try { runs = _core.ReadOnlyState.ListRuns(10); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            AppLogger.Warn($"Tray: the run records could not be read ({ex.Message})");
            return;
        }
        var fresh = runs.Where(r => r.EndedUtc is { } end && end > _seenUntil).OrderBy(r => r.EndedUtc).ToList();
        if (fresh.Count == 0) return;
        _seenUntil = fresh.Max(r => r.EndedUtc!.Value);
        _home.Refresh();

        Dictionary<string, CatalogEntry> policies;
        try { policies = _core.CatalogStore.LoadAll().Entries.ToDictionary(e => e.Name, StringComparer.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { policies = new(StringComparer.OrdinalIgnoreCase); }
        var toasts = fresh.SelectMany(r => RunToastPlanner.For(r, policies, ToastPrefs.Muted, ToastPrefs.Enabled)).ToList();
        if (toasts.Count == 0) return;
        Show(toasts);
    }

    /// <summary>One balloon at a time (a new one replaces the last): several become one with a line each.</summary>
    public void Show(IReadOnlyList<RunToast> toasts)
    {
        var failure = toasts.Any(t => t.IsFailure);
        var apps = toasts.Select(t => t.App).Distinct().ToList();
        _clickApp = apps.Count == 1 ? apps[0] : null;
        var title = toasts.Count == 1 ? toasts[0].Title : $"AlwaysBlue: {toasts.Count} updates";
        var text = toasts.Count == 1 ? toasts[0].Text : string.Join("\n", toasts.Select(t => t.Title));
        _icon.ShowBalloonTip(10000, Trim(title, 63), Trim(string.IsNullOrWhiteSpace(text) ? title : text, 255), failure ? Forms.ToolTipIcon.Error : Forms.ToolTipIcon.Info);
        AppLogger.Info($"Tray: notified {title}");
    }

    private static string Trim(string s, int max) => s.Length > max ? s[..(max - 3)] + "..." : s;

    private static void Open(string? app, NavigationSection section)
    {
        var window = Application.Current?.MainWindow;
        if (window is null) return;
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Show();
        window.Activate();
        if (app is not null) global::AlwaysBlue.App.GetService<AppsViewModel>().SelectByName(app);
        NavigationRequests.Open(section);
    }

    public void Dispose()
    {
        _timer.Stop();
        _icon.Visible = false;
        _icon.Dispose();
    }
}
