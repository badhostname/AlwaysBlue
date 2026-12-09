// Ported from Unwrapped: src/Unwrapped.GUI/Foundation/Models/JobDetails.cs - keep near-verbatim; port fixes by diff.
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlwaysBlue.Models;

/// <summary>One labeled fact on a job's detail card ("Apps: 142", "From: \\share\…").</summary>
public sealed partial class JobFact : ObservableObject
{
    public string Label { get; init; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPathValue))]
    private string _value = string.Empty;

    /// <summary>True when the value looks like a filesystem path (rooted or
    /// UNC, single line) - the details card then offers the standard
    /// open-in-Explorer + copy-path icon buttons beside it.</summary>
    public bool IsPathValue
    {
        get
        {
            var v = Value;
            if (string.IsNullOrWhiteSpace(v) || v.Contains('\n')) return false;
            try
            {
                return v.StartsWith(@"\\", StringComparison.Ordinal)
                    || (v.Length > 3 && System.IO.Path.IsPathRooted(v) && v.Contains('\\'));
            }
            catch { return false; }
        }
    }
}

/// <summary>
/// General-purpose structured detail for a background job - the counterpart
/// to the run's <c>PackagingRunContext</c> tree for every OTHER kind of job.
/// Call sites attach facts as they learn them (counts, paths, statistics,
/// result summaries) via <see cref="JobHandle.SetDetail"/>, and error
/// payloads (code + raw response body) via <see cref="JobHandle.SetError"/>;
/// the jobs pop-up renders it all in the card's Details drop-down
/// (<c>JobDetailsRenderer</c>).
///
/// <para>Unwrapped fix (candidate back-port to Wrapp): fact ADDS marshal to
/// the dispatcher internally. Wrapp documented "adds belong on the
/// dispatcher" as a caller rule; AlwaysBlue's whole sync engine runs on
/// ConfigureAwait(false) continuations, where that rule guarantees the
/// NotSupportedException the moment the jobs popup has the card open. Value
/// updates stay on the caller's thread (plain INPC, thread-safe).</para>
/// </summary>
public sealed partial class JobDetails : ObservableObject
{
    public ObservableCollection<JobFact> Facts { get; } = new();

    /// <summary>Short machine-ish error identifier (HTTP status, exception type).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorCode;

    /// <summary>Raw error payload (response body, exception message) - shown
    /// verbatim in a scrollable monospace box.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorBody;

    public bool HasError => !string.IsNullOrEmpty(ErrorCode) || !string.IsNullOrEmpty(ErrorBody);

    /// <summary>Adds or updates a fact by label (upsert; ordered by first add).
    /// Safe from any thread: the value-update path is plain INPC; the ADD path
    /// (ObservableCollection mutation) marshals to the dispatcher.</summary>
    public void Set(string label, string value)
    {
        foreach (var fact in Facts)
        {
            if (string.Equals(fact.Label, label, StringComparison.Ordinal))
            {
                fact.Value = value;
                return;
            }
        }
        DispatcherHelper.RunOnUi(() =>
        {
            // Re-check under the dispatcher: a racing add for the same label
            // may have landed while this call was queued.
            foreach (var fact in Facts)
            {
                if (string.Equals(fact.Label, label, StringComparison.Ordinal))
                {
                    fact.Value = value;
                    return;
                }
            }
            Facts.Add(new JobFact { Label = label, Value = value });
        });
    }
}

/// <summary>
/// AlwaysBlue addition: marshals UI-bound mutations from engine threads.
/// Inline when already on the dispatcher or when no WPF Application exists
/// (unit tests, headless) - so tests exercise the same code path.
/// </summary>
internal static class DispatcherHelper
{
    public static void RunOnUi(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.Invoke(action);
    }

    public static T RunOnUi<T>(Func<T> func)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) return func();
        return dispatcher.Invoke(func);
    }
}
