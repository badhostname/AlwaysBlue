// One STA thread for every GUI test: the App's resources (theme, styles,
// help strings) load once, and each test body runs on that thread through
// its dispatcher. Views are shown in an off-screen, non-activated window so
// templates, Loaded handlers and bindings run as in the app, without taking
// focus or input from the desktop.
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AlwaysBlue.Services;

[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]

namespace AlwaysBlue.GUI.Tests;

internal static class UiThread
{
    private static readonly Lazy<Dispatcher> _dispatcher = new(Start, LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly BindingErrorListener _bindingErrors = new();

    /// <summary>Where rendered views land: bin\...\renders\&lt;name&gt;.png.</summary>
    public static string RenderDir { get; } = Path.Combine(AppContext.BaseDirectory, "renders");

    private static Dispatcher Start()
    {
        // Before any AlwaysBlue type resolves its paths: keep test logs out of the user's log.
        var root = Path.Combine(Path.GetTempPath(), "AlwaysBlue.GUI.Tests");
        Directory.CreateDirectory(root);
        Environment.SetEnvironmentVariable("ALWAYSBLUE_LOG_PATH", Path.Combine(root, "app.log"));
        AppContext.SetSwitch("Switch.System.Windows.Input.Stylus.DisableStylusAndTouchSupport", true);
        Directory.CreateDirectory(RenderDir);

        Dispatcher? dispatcher = null;
        Exception? error = null;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            try
            {
                // App.OnStartup returns at once when the test host is the entry assembly: no splash, no dialogs.
                var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.InitializeComponent();
                ThemeService.Apply("Dark");

                PresentationTraceSources.Refresh();
                PresentationTraceSources.DataBindingSource.Listeners.Add(_bindingErrors);
                PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
                dispatcher = Dispatcher.CurrentDispatcher;
            }
            catch (Exception ex) { error = ex; }
            ready.Set();
            if (error is null) Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Name = "GUI tests";
        thread.Start();
        ready.Wait();
        if (error is not null) throw new InvalidOperationException("The GUI test thread could not load the App resources.", error);
        return dispatcher!;
    }

    public static void Run(Action body) => _dispatcher.Value.Invoke(body);

    public static T Run<T>(Func<T> body) => _dispatcher.Value.Invoke(body);

    /// <summary>On the UI thread: process queued work (posts, bindings, layout) until the condition holds or the time is up.</summary>
    public static bool PumpUntil(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) return false;
            Pump(TimeSpan.FromMilliseconds(50));
        }
        return true;
    }

    /// <summary>On the UI thread: let the dispatcher run for a while.</summary>
    public static void Pump(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = duration };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    /// <summary>
    /// The content of a test window, laid out at exactly this size whatever
    /// the window gets. Windows caps a window at the screen (WM_GETMINMAXINFO,
    /// which WPF re-reads on every resize), so on a CI runner's 1024x768
    /// desktop a 1440px window came out 1018px wide. A child with an explicit
    /// size keeps it when its window is smaller, and renders draw the child,
    /// not the window.
    /// </summary>
    public static Border Sized(UIElement? content, double width, double height) =>
        new SizedHost { Width = width, Height = height, Child = content, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };

    /// <summary>Not clipped to the window's smaller slot, so a render shows all of it.</summary>
    private sealed class SizedHost : Border
    {
        protected override Geometry? GetLayoutClip(Size layoutSlotSize) => null;
    }

    /// <summary>Binding errors raised since the last call.</summary>
    public static IReadOnlyList<string> TakeBindingErrors()
    {
        var list = new List<string>();
        while (_bindingErrors.Errors.TryDequeue(out var e)) list.Add(e);
        return list;
    }

    /// <summary>
    /// On the UI thread: shows the element in an off-screen window, lets it
    /// settle (optionally until a condition), renders it to renders\&lt;name&gt;.png
    /// and closes the window. Returns the binding errors raised meanwhile.
    /// </summary>
    public static IReadOnlyList<string> Render(FrameworkElement element, string name, double width = 1440, double height = 900,
        Func<bool>? until = null, TimeSpan? timeout = null, Action<FrameworkElement>? whileShown = null)
    {
        TakeBindingErrors();
        var window = new Window
        {
            Content = Sized(element, width, height),
            Width = width, Height = height,
            Left = -30000, Top = -30000,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            ShowActivated = false,
        };
        window.SetResourceReference(Window.BackgroundProperty, "AppBgBrush");
        window.Show();
        try
        {
            Pump(TimeSpan.FromMilliseconds(300));
            if (until is not null && !PumpUntil(until, timeout ?? TimeSpan.FromSeconds(20)))
                throw new TimeoutException($"{name}: the view did not reach its expected state in time.");
            whileShown?.Invoke(element);
            Pump(TimeSpan.FromMilliseconds(300));
            element.UpdateLayout();

            var w = (int)Math.Ceiling(element.ActualWidth);
            var h = (int)Math.Ceiling(element.ActualHeight);
            var bitmap = new RenderTargetBitmap(Math.Max(w, 1), Math.Max(h, 1), 96, 96, PixelFormats.Pbgra32);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle((Brush)window.Background ?? Brushes.Black, null, new Rect(0, 0, w, h));
                dc.DrawRectangle(new VisualBrush(element), null, new Rect(0, 0, w, h));
            }
            bitmap.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(RenderDir, name + ".png"));
            encoder.Save(file);
        }
        finally
        {
            ((Border)window.Content).Child = null;
            window.Content = null;
            window.Close();
        }
        return TakeBindingErrors();
    }

    /// <summary>Path errors (a property that does not exist) are bugs; source-lookup noise from control templates is not.</summary>
    public static IReadOnlyList<string> PathErrors(IEnumerable<string> errors)
        => errors.Where(e => e.Contains("BindingExpression path error", StringComparison.Ordinal)).ToList();

    private sealed class BindingErrorListener : TraceListener
    {
        public ConcurrentQueue<string> Errors { get; } = new();
        private readonly System.Text.StringBuilder _line = new();
        public override void Write(string? message) => _line.Append(message);
        public override void WriteLine(string? message)
        {
            _line.Append(message);
            Errors.Enqueue(_line.ToString());
            _line.Clear();
        }
    }
}
