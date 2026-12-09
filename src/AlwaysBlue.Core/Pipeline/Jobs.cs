// AlwaysBlue.Core: the job contract the orchestrator reports through. The GUI
// implements it over its BackgroundJobTracker (Unwrapped's pattern: a card per
// job with status, elapsed, Stop); the host implements it over the log. Stage
// code never sees a UI type.
namespace AlwaysBlue.Pipeline;

public interface IJobSink
{
    IJobHandle Begin(string title, string? category = null);
}

public interface IJobHandle
{
    CancellationToken Token { get; }
    bool IsCompleted { get; }
    void SetStatus(string status);
    void SetProgress(int percent);
    void SetDetail(string label, string value);
    void Complete(string? finalStatus = null);
    void Fail(string error);
    void Stopped(string status);
}

/// <summary>Throws nothing, records nothing. For tests and for stages run outside a job.</summary>
public sealed class NullJobSink : IJobSink
{
    public static readonly NullJobSink Instance = new();
    public IJobHandle Begin(string title, string? category = null) => new Handle();

    private sealed class Handle : IJobHandle
    {
        public CancellationToken Token => CancellationToken.None;
        public bool IsCompleted { get; private set; }
        public void SetStatus(string status) { }
        public void SetProgress(int percent) { }
        public void SetDetail(string label, string value) { }
        public void Complete(string? finalStatus = null) => IsCompleted = true;
        public void Fail(string error) => IsCompleted = true;
        public void Stopped(string status) => IsCompleted = true;
    }
}

/// <summary>Writes every job transition to the log; links its token to an outer token (the host's shutdown).</summary>
public sealed class LoggingJobSink : IJobSink
{
    private readonly Logging.IAbLog _log;
    private readonly CancellationToken _outer;

    public LoggingJobSink(Logging.IAbLog log, CancellationToken outer = default)
    {
        _log = log;
        _outer = outer;
    }

    public IJobHandle Begin(string title, string? category = null)
    {
        _log.Info($"Job started: {title}", category ?? "Jobs");
        return new Handle(_log, title, category ?? "Jobs", _outer);
    }

    private sealed class Handle : IJobHandle
    {
        private readonly Logging.IAbLog _log;
        private readonly string _title;
        private readonly string _component;
        private readonly CancellationTokenSource _cts;
        private readonly System.Diagnostics.Stopwatch _sw = System.Diagnostics.Stopwatch.StartNew();

        public Handle(Logging.IAbLog log, string title, string component, CancellationToken outer)
        {
            _log = log;
            _title = title;
            _component = component;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(outer);
        }

        public CancellationToken Token => _cts.Token;
        public bool IsCompleted { get; private set; }

        public void SetStatus(string status) => _log.Info($"{_title}: {status}", _component);
        public void SetProgress(int percent) { }
        public void SetDetail(string label, string value) => _log.Info($"{_title}: {label} = {value}", _component);

        public void Complete(string? finalStatus = null)
        {
            if (IsCompleted) return;
            IsCompleted = true;
            _log.Info($"Job completed: {_title} ({_sw.Elapsed.TotalSeconds:F1}s){(finalStatus is null ? "" : " -- " + finalStatus)}", _component);
            _cts.Dispose();
        }

        public void Fail(string error)
        {
            if (IsCompleted) return;
            IsCompleted = true;
            _log.Error($"Job failed: {_title} -- {error} ({_sw.Elapsed.TotalSeconds:F1}s)", _component);
            _cts.Dispose();
        }

        public void Stopped(string status)
        {
            if (IsCompleted) return;
            IsCompleted = true;
            _log.Warn($"Job stopped: {_title} -- {status} ({_sw.Elapsed.TotalSeconds:F1}s)", _component);
            _cts.Dispose();
        }
    }
}
