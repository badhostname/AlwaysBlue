// Ported from Unwrapped: src/Unwrapped.GUI/Views/SplashWindow.xaml.cs - keep near-verbatim; port fixes by diff.
// AlwaysBlue: the update-mode handlers (offer, cancel, failure, handoff) are
// removed with the Velopack updater; TaskbarIconGuard is attached as in Wrapp.
using System.Threading.Tasks;
using AlwaysBlue.ViewModels;

namespace AlwaysBlue.Views;

public partial class SplashWindow
{
    public SplashViewModel Vm { get; }

    private readonly TaskCompletionSource<bool> _done = new();

    /// <summary>
    /// Awaitable result that completes when the splash is ready to continue or
    /// was closed. True = open the main window, False = shut down.
    /// </summary>
    public Task<bool> ResultTask => _done.Task;

    public SplashWindow()
    {
        InitializeComponent();
        Helpers.TaskbarIconGuard.Attach(this);
        Vm = new SplashViewModel();
        DataContext = Vm;

        Vm.CloseRequested += () => _done.TrySetResult(Vm.DialogResult);

        Closed += (_, _) => _done.TrySetResult(false);
    }
}
