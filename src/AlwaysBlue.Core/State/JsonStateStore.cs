// AlwaysBlue.Core: Phase 1 state store - one JSON file per app under
// State/apps, one per run under State/runs, a run lock, a quarantine folder.
// SQLite replaces the files in a later phase behind the same interface.
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AlwaysBlue.State;

public interface IStateStore
{
    AppState GetApp(string name);
    void SaveApp(AppState state);
    /// <summary>
    /// Reads the app's state, lets <paramref name="change"/> alter it and writes it back, with no other process
    /// reading or writing that app meanwhile. Every write from outside a run (an evaluation, undo-publish, forget)
    /// goes through here, so it never overwrites what a run saved a moment ago, or the other way round.
    /// </summary>
    AppState UpdateApp(string name, Func<AppState, AppState> change);
    /// <summary>Removes the app's state file (its versions, failures, schedule marks). Nothing on disk under Work is touched.</summary>
    bool DeleteApp(string name);
    IReadOnlyList<AppState> ListApps();
    void SaveRun(RunRecord run);
    IReadOnlyList<RunRecord> ListRuns(int take = 50);
    RunLock AcquireRunLock(TimeSpan staleAfter);
    string QuarantinePath { get; }
    string Root { get; }
}

public sealed class RunLock : IDisposable
{
    private readonly string _path;
    public bool Acquired { get; }
    public string? HeldBy { get; }

    internal RunLock(string path, bool acquired, string? heldBy)
    {
        _path = path;
        Acquired = acquired;
        HeldBy = heldBy;
    }

    public void Dispose()
    {
        if (!Acquired) return;
        try { File.Delete(_path); } catch (IOException) { }
    }
}

public sealed class JsonStateStore : IStateStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly object _gate = new();
    // One mutex per data root, shared by every process on the machine (the service, the CLI, the GUI): a
    // read-change-write of an app's file (UpdateApp) is never interleaved with another process's.
    private readonly string _mutexName;

    public string Root { get; }
    public string AppsPath => Path.Combine(Root, "apps");
    public string RunsPath => Path.Combine(Root, "runs");
    public string QuarantinePath => Path.Combine(Root, "quarantine");

    public JsonStateStore(string root)
    {
        Root = root;
        Directory.CreateDirectory(AppsPath);
        Directory.CreateDirectory(RunsPath);
        Directory.CreateDirectory(QuarantinePath);
        var id = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(root).ToUpperInvariant())))[..16];
        _mutexName = @"Global\AlwaysBlue.State." + id;
    }

    /// <summary>Runs <paramref name="body"/> while holding the machine-wide mutex of this data root (and this store's own gate).</summary>
    private T Exclusive<T>(Func<T> body)
    {
        lock (_gate)
        {
            using var mutex = new Mutex(false, _mutexName);
            var held = false;
            try
            {
                try { held = mutex.WaitOne(TimeSpan.FromSeconds(30)); }
                catch (AbandonedMutexException) { held = true; }
                return body();
            }
            finally { if (held) mutex.ReleaseMutex(); }
        }
    }

    private string PathOf(string name) => Path.Combine(AppsPath, SafeName(name) + ".json");

    private AppState Read(string name)
    {
        var path = PathOf(name);
        if (!File.Exists(path)) return new AppState { Name = name };
        try
        {
            var state = JsonSerializer.Deserialize<AppState>(File.ReadAllText(path), Json);
            if (state is not null) { state.Name = name; return state; }
        }
        catch (JsonException)
        {
            // A corrupt file is moved aside, never silently overwritten.
            File.Move(path, path + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss"), overwrite: true);
        }
        return new AppState { Name = name };
    }

    private void Write(AppState state) => AtomicFile.WriteAllText(PathOf(state.Name), JsonSerializer.Serialize(state, Json));

    public AppState GetApp(string name) => Exclusive(() => Read(name));

    public void SaveApp(AppState state) => Exclusive(() => { Write(state); return 0; });

    public AppState UpdateApp(string name, Func<AppState, AppState> change) => Exclusive(() =>
    {
        var state = change(Read(name));
        state.Name = name;
        Write(state);
        return state;
    });

    public bool DeleteApp(string name) => Exclusive(() =>
    {
        var path = PathOf(name);
        if (!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    });

    public IReadOnlyList<AppState> ListApps() => Exclusive(() =>
        Directory.EnumerateFiles(AppsPath, "*.json")
            .Select(f => Read(Path.GetFileNameWithoutExtension(f)))
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToList());

    public void SaveRun(RunRecord run)
    {
        var path = Path.Combine(RunsPath, SafeName(run.RunId) + ".json");
        lock (_gate) AtomicFile.WriteAllText(path, JsonSerializer.Serialize(run, Json));
    }

    public IReadOnlyList<RunRecord> ListRuns(int take = 50)
    {
        lock (_gate)
        {
            var list = new List<RunRecord>();
            foreach (var f in Directory.EnumerateFiles(RunsPath, "*.json").OrderByDescending(f => f, StringComparer.Ordinal).Take(take))
            {
                try
                {
                    var r = JsonSerializer.Deserialize<RunRecord>(File.ReadAllText(f), Json);
                    if (r is not null) list.Add(r);
                }
                catch (JsonException) { }
            }
            return list;
        }
    }

    public RunLock AcquireRunLock(TimeSpan staleAfter)
    {
        var path = Path.Combine(Root, "run.lock");
        lock (_gate)
        {
            if (File.Exists(path))
            {
                string? heldBy = null;
                var stale = false;
                try
                {
                    var text = File.ReadAllText(path).Trim();
                    heldBy = text;
                    var parts = text.Split('|');
                    if (parts.Length >= 3 && int.TryParse(parts[1], out var pid) && DateTimeOffset.TryParse(parts[2], out var started))
                    {
                        var alive = IsProcessAlive(pid);
                        stale = !alive || (DateTimeOffset.UtcNow - started) > staleAfter;
                    }
                    else stale = true;
                }
                catch (IOException) { stale = false; }

                if (!stale) return new RunLock(path, acquired: false, heldBy);
                try { File.Delete(path); } catch (IOException) { return new RunLock(path, false, heldBy); }
            }

            var content = $"{Environment.MachineName}|{Environment.ProcessId}|{DateTimeOffset.UtcNow:O}";
            try
            {
                using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                using var w = new StreamWriter(fs);
                w.Write(content);
            }
            catch (IOException)
            {
                return new RunLock(path, acquired: false, "another process won the lock");
            }
            return new RunLock(path, acquired: true, content);
        }
    }

    private static bool IsProcessAlive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    private static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        return new string(chars);
    }
}
