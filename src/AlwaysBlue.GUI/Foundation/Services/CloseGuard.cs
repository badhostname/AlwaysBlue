// Ported from Unwrapped: src/Unwrapped.GUI/Foundation/Services/CloseGuard.cs - keep near-verbatim; port fixes by diff.
// AlwaysBlue: simplified - no dirty scopes (no bundle save prompt yet) and no
// transfer barrier; the one gate is the running background jobs, with
// confirmation. The Scope/SaveChoice surface comes back with the bundle editor.
namespace AlwaysBlue.Services;

/// <summary>Why a close is being attempted - selects the context line shown
/// above the standard prompts. Same gates, same choices, every reason.</summary>
public enum CloseReason
{
    /// <summary>The user closed the window (X, Alt-F4, system menu).</summary>
    UserClose,
    /// <summary>Another AlwaysBlue instance asked this one to close.
    /// Requests only - Cancel works here like anywhere.</summary>
    SiblingCloseRequest,
}

/// <summary>
/// THE close pipeline - the single method every close entry point runs.
/// One gate in this phase, shown at most once per attempt and able to
/// abandon the close: active background jobs (confirm cancel-all). Staying
/// open - Cancel - is always a legal outcome.
///
/// <para>UI is injected via <see cref="IInteraction"/> so the decision table
/// is unit-testable without WPF.</para>
/// </summary>
public sealed class CloseGuard
{
    /// <summary>UI surface - MainWindow implements this over FluentDialog.</summary>
    public interface IInteraction
    {
        /// <summary>"N operations running - cancel all and close?" True = proceed.</summary>
        Task<bool> ConfirmCancelJobsAsync(int activeCount, string context);
    }

    /// <summary>Background-job control handles (MainViewModel.JobTracker).</summary>
    public sealed record Jobs(
        Func<bool> HasActive,
        Func<int> ActiveCount,
        Action MarkShuttingDown,
        Action RevertShutdown,
        Func<TimeSpan, Task> CancelAllAndWaitAsync);

    /// <summary><see cref="Proceed"/>: close may go ahead.</summary>
    public readonly record struct Outcome(bool Proceed)
    {
        public static Outcome Abandoned => new(false);
    }

    private static readonly TimeSpan JobCancelWait = TimeSpan.FromSeconds(10);

    private readonly IInteraction _ui;
    private readonly Jobs _jobs;

    public CloseGuard(IInteraction ui, Jobs jobs)
    {
        _ui = ui;
        _jobs = jobs;
    }

    /// <summary>Context line prepended to every prompt for non-user closes.</summary>
    internal static string ContextLine(CloseReason reason) => reason switch
    {
        CloseReason.SiblingCloseRequest => "Another AlwaysBlue window asked this one to close.\n\n",
        _                               => string.Empty,
    };

    /// <summary>Runs every gate in order. True = the window may close.</summary>
    public async Task<Outcome> RunAsync(CloseReason reason)
    {
        var context = ContextLine(reason);

        // 1. Active background jobs - confirm cancel-all or abandon the close.
        if (_jobs.HasActive())
        {
            _jobs.MarkShuttingDown();   // red bar + reverse animation while the dialog is up
            var cancelAll = await _ui.ConfirmCancelJobsAsync(_jobs.ActiveCount(), context);
            if (!cancelAll)
            {
                _jobs.RevertShutdown();
                return Outcome.Abandoned;
            }
            await _jobs.CancelAllAndWaitAsync(JobCancelWait);
        }

        return new Outcome(true);
    }
}
