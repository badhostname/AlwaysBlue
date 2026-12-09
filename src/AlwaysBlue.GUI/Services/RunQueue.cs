// AlwaysBlue: the GUI's line of runs. Only one run goes at a time (the
// orchestrator's lock), so a run asked for while another goes waits its turn,
// first come first served: Run now on a second app, Run selected, the Runs
// view's buttons. An identical request (the same apps, the same stages) is not
// queued twice. Pure, so RunQueueTests can drive it; CorePipelineService owns
// the one instance and the semaphore that hands out the turns.
using AlwaysBlue.Pipeline;

namespace AlwaysBlue.Services;

/// <summary>One run asked for from the GUI: its options and a title for the Runs header and the log.</summary>
public sealed record RunRequest(RunOptions Options, string Title)
{
    public static RunRequest For(RunOptions options) => new(options, Describe(options));

    /// <summary>"Run IZArc.IZArc", "Run 3 apps (1Password, Zoom, Zotero) (download only)", "Run scheduled apps".</summary>
    public static string Describe(RunOptions o)
    {
        var names = o.Names ?? Array.Empty<string>();
        var what = names.Length switch
        {
            0 => o.Force ? "Run every app" : "Run scheduled apps",
            1 => $"Run {names[0]}",
            _ => $"Run {names.Length} apps ({string.Join(", ", names.Take(5))}{(names.Length > 5 ? ", …" : "")})",
        };
        if (o.Version is not null) what += $" {o.Version}";
        if (o.StartAt is not null) what += $" from {o.StartAt}";
        what += o.StopAfter switch
        {
            null => "",
            StageNames.Acquire => " (download only)",
            StageNames.Package => " (to package, no publish)",
            var s => $" (to {s})",
        };
        return what;
    }

    /// <summary>Whether this request names the app (a run of every app names none: its apps are only known once it starts).</summary>
    public bool Names(string app) => Options.Names?.Any(n => string.Equals(n, app, StringComparison.OrdinalIgnoreCase)) == true;

    /// <summary>The same apps and the same stages: running it twice would do the same work twice.</summary>
    public static bool Same(RunOptions a, RunOptions b)
    {
        static HashSet<string> Set(string[]? names) => new(names ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        return Set(a.Names).SetEquals(Set(b.Names)) && a.Force == b.Force && a.DryRun == b.DryRun
            && string.Equals(a.StopAfter, b.StopAfter, StringComparison.OrdinalIgnoreCase)
            && string.Equals(a.StartAt, b.StartAt, StringComparison.OrdinalIgnoreCase)
            && string.Equals(a.Version, b.Version, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>The run that goes and the ones waiting their turn, in order.</summary>
public sealed class RunQueue
{
    private readonly object _gate = new();
    private readonly List<RunRequest> _waiting = new();
    private RunRequest? _current;

    /// <summary>The run going now, or null.</summary>
    public RunRequest? Current { get { lock (_gate) return _current; } }

    /// <summary>The runs waiting, first to start first.</summary>
    public IReadOnlyList<RunRequest> Waiting { get { lock (_gate) return _waiting.ToList(); } }

    public int WaitingCount { get { lock (_gate) return _waiting.Count; } }

    /// <summary>Puts the request in line; false when the same run is going or waiting already.</summary>
    public bool TryAdd(RunRequest request)
    {
        lock (_gate)
        {
            if (_current is not null && RunRequest.Same(_current.Options, request.Options)) return false;
            if (_waiting.Any(w => RunRequest.Same(w.Options, request.Options))) return false;
            _waiting.Add(request);
            return true;
        }
    }

    /// <summary>The request got its turn.</summary>
    public void Start(RunRequest request)
    {
        lock (_gate) { _waiting.Remove(request); _current = request; }
    }

    /// <summary>The request gave up waiting (cancelled).</summary>
    public void Remove(RunRequest request)
    {
        lock (_gate) _waiting.Remove(request);
    }

    /// <summary>The run that was going ended.</summary>
    public void Finish()
    {
        lock (_gate) _current = null;
    }

    /// <summary>Whether a run naming this app goes now or waits its turn.</summary>
    public bool IsActive(string app) => WhereIs(app) is not null;

    /// <summary>"running", "waiting (next in line)", "waiting (3rd in line)", or null when no run names the app.</summary>
    public string? WhereIs(string app)
    {
        lock (_gate)
        {
            if (_current?.Names(app) == true) return "running";
            var at = _waiting.FindIndex(w => w.Names(app));
            if (at < 0) return null;
            return at == 0 ? "waiting (next in line)" : $"waiting ({Ordinal(at + 1)} in line)";
        }
    }

    /// <summary>"1 waiting" / "2 waiting", or "" when the line is empty.</summary>
    public string WaitingText => WaitingCount is var n && n > 0 ? $"{n} waiting" : "";

    private static string Ordinal(int n) => n switch { 1 => "1st", 2 => "2nd", 3 => "3rd", _ => $"{n}th" };
}
