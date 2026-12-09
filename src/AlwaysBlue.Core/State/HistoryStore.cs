// AlwaysBlue.Core: the operation history - one line per app run that did
// something (a new version taken, a failure, a stop), across runs, hosts and
// sessions: <DataRoot>\State\History\history.jsonl. Runs with nothing new are
// not written (every tick would add one). Capped at MaxEntries; the oldest go.
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AlwaysBlue.State;

public sealed class HistoryEntry
{
    public DateTimeOffset Utc { get; set; }
    public string RunId { get; set; } = "";
    public string App { get; set; } = "";
    /// <summary>The version before the run (the current one) and the one it worked on.</summary>
    public string? FromVersion { get; set; }
    public string? Version { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AppOutcome Outcome { get; set; }
    /// <summary>The last stage that ran (the failed one for a failure).</summary>
    public string? Stage { get; set; }
    public string? ErrorCode { get; set; }
    /// <summary>One line: the failure, or what the run did.</summary>
    public string? Summary { get; set; }
    public double Seconds { get; set; }
    /// <summary>The verified download's hash and size, when the run acquired one: the history then proves what was taken.</summary>
    public string? Sha256 { get; set; }
    public long? Size { get; set; }
    /// <summary>A forced run (Run now, --force) rather than a scheduled one.</summary>
    public bool Forced { get; set; }
    public bool Elevated { get; set; }
    public string Host { get; set; } = Environment.MachineName;
    public string User { get; set; } = Environment.UserName;
}

public sealed class HistoryStore
{
    public const int MaxEntries = 5000;
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public HistoryStore(string statePath, int maxEntries = MaxEntries)
    {
        Path = System.IO.Path.Combine(statePath, "History", "history.jsonl");
        _max = Math.Max(10, maxEntries);
    }

    private readonly int _max;
    public string Path { get; }

    /// <summary>Whether an outcome is worth a line (Nothing new is not).</summary>
    public static bool Records(AppOutcome outcome) => outcome is AppOutcome.Succeeded or AppOutcome.Failed or AppOutcome.Stopped;

    public void Append(HistoryEntry entry)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            File.AppendAllText(Path, JsonSerializer.Serialize(entry, Json) + "\n");
            // Trim now and then, not on every line: when a tenth over the cap.
            if (new FileInfo(Path).Length > 0 && CountLines() > _max + _max / 10)
            {
                var keep = File.ReadAllLines(Path).Where(l => l.Length > 0).TakeLast(_max).ToList();
                AtomicFile.WriteAllText(Path, string.Join("\n", keep) + "\n");
            }
        }
    }

    /// <summary>The newest entries first, of one app when <paramref name="app"/> is set. Unreadable lines are skipped.</summary>
    public IReadOnlyList<HistoryEntry> Read(int take = 200, string? app = null)
    {
        lock (Gate)
        {
            if (!File.Exists(Path)) return Array.Empty<HistoryEntry>();
            var list = new List<HistoryEntry>();
            foreach (var line in File.ReadLines(Path).Reverse())
            {
                if (line.Length == 0) continue;
                HistoryEntry? e;
                try { e = JsonSerializer.Deserialize<HistoryEntry>(line, Json); }
                catch (JsonException) { continue; }
                if (e is null || (app is not null && !string.Equals(e.App, app, StringComparison.OrdinalIgnoreCase))) continue;
                list.Add(e);
                if (list.Count >= take) break;
            }
            return list;
        }
    }

    /// <summary>Removes the history: every line, or one app's lines. Returns how many went.</summary>
    public int Clear(string? app = null)
    {
        lock (Gate)
        {
            if (!File.Exists(Path)) return 0;
            var lines = File.ReadAllLines(Path).Where(l => l.Length > 0).ToList();
            if (app is null)
            {
                File.Delete(Path);
                return lines.Count;
            }
            var keep = lines.Where(l =>
            {
                try { return !string.Equals(JsonSerializer.Deserialize<HistoryEntry>(l, Json)?.App, app, StringComparison.OrdinalIgnoreCase); }
                catch (JsonException) { return true; }
            }).ToList();
            AtomicFile.WriteAllText(Path, keep.Count == 0 ? "" : string.Join("\n", keep) + "\n");
            return lines.Count - keep.Count;
        }
    }

    private int CountLines()
    {
        var n = 0;
        foreach (var l in File.ReadLines(Path)) if (l.Length > 0) n++;
        return n;
    }
}
