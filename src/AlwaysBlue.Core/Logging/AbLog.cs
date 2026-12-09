// AlwaysBlue.Core: logging. CMTrace lines on disk (the same format Wrapp's
// Write-Log produces, so one viewer reads both), a console sink for the CLI,
// and a redaction pass on every line (bearer tokens, client secrets, JWTs,
// plus the org's SensitivePatterns) before anything reaches disk or screen.
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace AlwaysBlue.Logging;

public enum LogLevel { Verbose = 0, Info = 1, Warn = 2, Error = 3 }

public interface IAbLog
{
    void Info(string message, string? component = null);
    void Warn(string message, string? component = null);
    void Error(string message, string? component = null);
    void Exception(string context, Exception ex, string? component = null);
}

public static class Redactor
{
    private static readonly Regex[] BuiltIn =
    {
        new(@"eyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}", RegexOptions.Compiled),
        new(@"(?i)\b(Bearer|Basic)\s+[A-Za-z0-9._~+/=-]{8,}", RegexOptions.Compiled),
        new(@"(?i)(client_?secret|clientsecret|password|pwd|token|apikey|api_key)\s*[=:]\s*[^\s;,""']{4,}", RegexOptions.Compiled),
        new(@"(?i)(access_token|refresh_token|id_token)=[^&\s]+", RegexOptions.Compiled),
    };

    private static volatile Regex[] _org = Array.Empty<Regex>();
    private static volatile string[] _values = Array.Empty<string>();

    public static void SetOrgPatterns(IEnumerable<string> patterns)
    {
        var list = new List<Regex>();
        foreach (var p in patterns)
        {
            if (string.IsNullOrWhiteSpace(p)) continue;
            try { list.Add(new Regex(p, RegexOptions.Compiled | RegexOptions.IgnoreCase)); }
            catch (ArgumentException) { }
        }
        _org = list.ToArray();
    }

    /// <summary>Literal secret values (resolved at run start) scrubbed wherever they appear.</summary>
    public static void SetSensitiveValues(IEnumerable<string> values)
        => _values = _values.Concat(values.Where(v => !string.IsNullOrEmpty(v) && v.Length >= 4)).Distinct(StringComparer.Ordinal).ToArray();

    public static string Redact(string message)
    {
        if (string.IsNullOrEmpty(message)) return message;
        var s = message;
        foreach (var v in _values) s = s.Replace(v, "***REDACTED***", StringComparison.Ordinal);
        foreach (var rx in BuiltIn) s = rx.Replace(s, m => RedactMatch(m.Value));
        foreach (var rx in _org) s = rx.Replace(s, "***ORG-REDACTED***");
        return s;
    }

    private static string RedactMatch(string value)
    {
        var eq = value.IndexOfAny(new[] { '=', ':' });
        if (eq > 0 && eq < value.Length - 1) return value[..(eq + 1)] + "***REDACTED***";
        var sp = value.IndexOf(' ');
        if (sp > 0) return value[..(sp + 1)] + "***REDACTED***";
        return "***REDACTED***";
    }
}

/// <summary>Writes CMTrace lines asynchronously; a bounded channel keeps callers off the disk path.</summary>
public sealed class CmTraceFileLog : IAbLog, IDisposable
{
    private readonly Channel<string> _queue = Channel.CreateBounded<string>(new BoundedChannelOptions(10_000) { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly Task _writer;
    private readonly LogLevel _min;
    private readonly string _path;

    public string Path => _path;

    /// <summary>The file rolls over (AlwaysBlue.1.log … AlwaysBlue.5.log, the oldest dropped) once it passes this; 0 = never (the per-run logs, trimmed by Retention).</summary>
    public long MaxBytes { get; }
    public const int KeepRolled = 5;

    public CmTraceFileLog(string path, LogLevel minLevel = LogLevel.Info, long maxBytes = 0)
    {
        _path = path;
        _min = minLevel;
        MaxBytes = maxBytes;
        var dir = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        _writer = Task.Run(WriteLoopAsync);
    }

    private async Task WriteLoopAsync()
    {
        var fs = Open();
        var w = new StreamWriter(fs, new UTF8Encoding(false)) { AutoFlush = true };
        try
        {
            await foreach (var line in _queue.Reader.ReadAllAsync())
            {
                if (MaxBytes > 0 && fs.Length > MaxBytes)
                {
                    // Rolled by this writer alone: the file is closed, shifted, and a new one opened.
                    await w.DisposeAsync();
                    try { Roll(_path); } catch (IOException) { }
                    fs = Open();
                    w = new StreamWriter(fs, new UTF8Encoding(false)) { AutoFlush = true };
                }
                await w.WriteLineAsync(line);
            }
        }
        finally { await w.DisposeAsync(); }
    }

    private FileStream Open() => new(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);

    /// <summary>AlwaysBlue.log becomes AlwaysBlue.1.log, .1 becomes .2 … and .5 is dropped.</summary>
    internal static void Roll(string path)
    {
        var dir = System.IO.Path.GetDirectoryName(path) ?? "";
        var stem = System.IO.Path.GetFileNameWithoutExtension(path);
        var ext = System.IO.Path.GetExtension(path);
        string Rolled(int n) => System.IO.Path.Combine(dir, $"{stem}.{n}{ext}");
        if (File.Exists(Rolled(KeepRolled))) File.Delete(Rolled(KeepRolled));
        for (var n = KeepRolled - 1; n >= 1; n--)
            if (File.Exists(Rolled(n))) File.Move(Rolled(n), Rolled(n + 1), overwrite: true);
        if (File.Exists(path)) File.Move(path, Rolled(1), overwrite: true);
    }

    public void Info(string message, string? component = null) => Write(LogLevel.Info, message, component);
    public void Warn(string message, string? component = null) => Write(LogLevel.Warn, message, component);
    public void Error(string message, string? component = null) => Write(LogLevel.Error, message, component);
    public void Exception(string context, Exception ex, string? component = null)
        => Write(LogLevel.Error, $"{context}: {ex.GetType().Name}: {ex.Message}{Environment.NewLine}{ex}", component);

    private void Write(LogLevel level, string message, string? component)
    {
        if (level < _min) return;
        var type = level switch { LogLevel.Warn => 2, LogLevel.Error => 3, _ => 1 };
        var now = DateTime.Now;
        var text = Redactor.Redact(message).Replace("\r", " ").Replace("\n", " | ");
        var line = $"<![LOG[{text}]LOG]!><time=\"{now:HH:mm:ss.fff}+000\" date=\"{now:MM-dd-yyyy}\" component=\"{component ?? "AlwaysBlue"}\" context=\"\" type=\"{type}\" thread=\"{Environment.CurrentManagedThreadId}\" file=\"\">";
        _queue.Writer.TryWrite(line);
    }

    public void Dispose()
    {
        _queue.Writer.TryComplete();
        try { _writer.Wait(TimeSpan.FromSeconds(5)); } catch (AggregateException) { }
    }
}

public sealed class ConsoleLog : IAbLog
{
    private readonly LogLevel _min;
    private readonly object _gate = new();
    public ConsoleLog(LogLevel minLevel = LogLevel.Info) => _min = minLevel;

    public void Info(string message, string? component = null) => Write(LogLevel.Info, message, component, null);
    public void Warn(string message, string? component = null) => Write(LogLevel.Warn, message, component, ConsoleColor.Yellow);
    public void Error(string message, string? component = null) => Write(LogLevel.Error, message, component, ConsoleColor.Red);
    public void Exception(string context, Exception ex, string? component = null)
        => Write(LogLevel.Error, $"{context}: {ex.GetType().Name}: {ex.Message}", component, ConsoleColor.Red);

    private void Write(LogLevel level, string message, string? component, ConsoleColor? color)
    {
        if (level < _min) return;
        var line = $"{DateTime.Now:HH:mm:ss} [{component ?? "AlwaysBlue"}] {Redactor.Redact(message)}";
        lock (_gate)
        {
            var prev = Console.ForegroundColor;
            if (color is not null) Console.ForegroundColor = color.Value;
            Console.WriteLine(line);
            if (color is not null) Console.ForegroundColor = prev;
        }
    }
}

public sealed class CompositeLog : IAbLog
{
    private readonly IAbLog[] _sinks;
    public CompositeLog(params IAbLog[] sinks) => _sinks = sinks;
    public void Info(string message, string? component = null) { foreach (var s in _sinks) s.Info(message, component); }
    public void Warn(string message, string? component = null) { foreach (var s in _sinks) s.Warn(message, component); }
    public void Error(string message, string? component = null) { foreach (var s in _sinks) s.Error(message, component); }
    public void Exception(string context, Exception ex, string? component = null) { foreach (var s in _sinks) s.Exception(context, ex, component); }
}

/// <summary>Keeps lines in memory; for tests and for the GUI's log view feed.</summary>
public sealed class MemoryLog : IAbLog
{
    public sealed record Entry(DateTimeOffset At, LogLevel Level, string Component, string Message);
    private readonly List<Entry> _entries = new();
    public event Action<Entry>? Logged;

    public IReadOnlyList<Entry> Entries { get { lock (_entries) return _entries.ToList(); } }

    private void Add(LogLevel level, string message, string? component)
    {
        var e = new Entry(DateTimeOffset.Now, level, component ?? "AlwaysBlue", Redactor.Redact(message));
        lock (_entries) _entries.Add(e);
        Logged?.Invoke(e);
    }

    public void Info(string message, string? component = null) => Add(LogLevel.Info, message, component);
    public void Warn(string message, string? component = null) => Add(LogLevel.Warn, message, component);
    public void Error(string message, string? component = null) => Add(LogLevel.Error, message, component);
    public void Exception(string context, Exception ex, string? component = null) => Add(LogLevel.Error, $"{context}: {ex}", component);
}
