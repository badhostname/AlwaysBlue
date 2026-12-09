// Ported from Unwrapped: src/Unwrapped.GUI/Foundation/ViewModels/SplashViewModel.cs - keep near-verbatim; port fixes by diff.
// AlwaysBlue: the update-mode machinery (step list, honest progress,
// UpdateStepTracker projection) is removed with the Velopack updater; what
// stays is the continue-to-main-window result and the status line.
namespace AlwaysBlue.ViewModels;

public partial class SplashViewModel : StatusViewModelBase
{
    /// <summary>True when the splash finished normally and the main window should open.</summary>
    public bool DialogResult { get; private set; }

    /// <summary>Raised when the splash should close (result already set).</summary>
    public event Action? CloseRequested;

    /// <summary>Normal launch path: the startup work finished - open the main window.</summary>
    public void Continue()
    {
        if (DialogResult) return;
        DialogResult = true;
        CloseRequested?.Invoke();
    }
}
