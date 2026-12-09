// AlwaysBlue.Core: an icon list in UniGetUI's screenshot-database-v2.json
// format, an icon URL per package id. The organisation keeps its own in the
// catalog folder (_icons.json, started from UniGetUI's list and maintained by
// hand), or names one with Metadata.IconDatabaseUrl. AlwaysBlue reads it by the
// same keys UniGetUI does for winget packages, then by the app's own name. The
// images are cached, never bundled.
using System.Text.Json;
using AlwaysBlue.Logging;

namespace AlwaysBlue.Metadata;

public sealed class IconDatabase
{
    private readonly Dictionary<string, string> _icons;

    public IconDatabase(Dictionary<string, string> icons) => _icons = icons;

    public int Count => _icons.Count;

    public string? Find(string key) => _icons.TryGetValue(key, out var url) ? url : null;

    /// <summary>
    /// The entries whose key holds every word of <paramref name="query"/> (case does not matter), keys first that
    /// start with the first word, then alphabetically; at most <paramref name="max"/>. An empty query lists the start.
    /// </summary>
    public IReadOnlyList<(string Key, string Url)> Search(string? query, int max = 100)
    {
        var words = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var hits = _icons.Where(kv => words.All(w => kv.Key.Contains(w, StringComparison.OrdinalIgnoreCase)));
        if (words.Length > 0)
            hits = hits.OrderByDescending(kv => kv.Key.StartsWith(words[0], StringComparison.OrdinalIgnoreCase)).ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase);
        else hits = hits.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase);
        return hits.Take(Math.Max(1, max)).Select(kv => (kv.Key, kv.Value)).ToList();
    }

    /// <summary>The first key that has an icon, with the key that matched.</summary>
    public (string Url, string Key)? FindFirst(IEnumerable<string> keys)
    {
        foreach (var k in keys)
            if (Find(k) is { } url) return (url, k);
        return null;
    }

    /// <summary>
    /// UniGetUI's keys for a winget package, in its order: "Winget.&lt;Id&gt;", the Id, then the Id without its
    /// publisher part, normalised (Google.Chrome is "chrome", Notepad++.Notepad++ is "notepad++").
    /// </summary>
    public static IEnumerable<string> WinGetKeys(string id)
    {
        yield return "Winget." + id;
        yield return id;
        var dot = id.IndexOf('.');
        yield return Normalize(dot >= 0 && dot < id.Length - 1 ? id[(dot + 1)..] : id);
    }

    /// <summary>Keys for an app with no winget package: its app ID and its name, normalised ("googlechrome", "google-chrome").</summary>
    public static IEnumerable<string> AppKeys(string app, string? name)
    {
        yield return Normalize(app);
        if (!string.IsNullOrWhiteSpace(name)) yield return Normalize(name);
    }

    /// <summary>UniGetUI's normalisation: lower case, with _ . space / and , turned into -.</summary>
    public static string Normalize(string s)
        => s.Trim().ToLowerInvariant().Replace('_', '-').Replace('.', '-').Replace(' ', '-').Replace('/', '-').Replace(',', '-');

    /// <summary>
    /// Reads screenshot-database-v2.json: { "icons_and_screenshots": { "&lt;key&gt;": { "icon": "&lt;url&gt;" } } }.
    /// Only http(s) icon URLs are kept, so a downloaded list can never point AlwaysBlue at a file or a share;
    /// <paramref name="allowFileUrls"/> also keeps file URLs, for a list the administrator keeps on a share.
    /// </summary>
    public static IconDatabase Load(string path, bool allowFileUrls = false)
    {
        using var stream = File.OpenRead(path);
        using var doc = JsonDocument.Parse(stream);
        var icons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (doc.RootElement.TryGetProperty("icons_and_screenshots", out var all) && all.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in all.EnumerateObject())
            {
                if (p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("icon", out var icon)
                    && icon.ValueKind == JsonValueKind.String && icon.GetString() is { Length: > 0 } url
                    && Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp || (allowFileUrls && u.IsFile)))
                    icons.TryAdd(p.Name, url);
            }
        }
        return new IconDatabase(icons);
    }
}

/// <summary>Keeps the icon database under the metadata cache and in memory, checked again once per refresh interval.</summary>
public sealed class IconDatabaseStore
{
    private readonly HttpClient _http;
    private readonly string _url;
    private readonly TimeSpan _refresh;
    private readonly IAbLog? _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTime _loadedFrom;

    /// <summary>The organisation's own list in the catalog folder, read when Metadata.IconDatabaseUrl is empty.</summary>
    public const string CatalogFileName = "_icons.json";

    private bool _cleaned;

    /// <param name="path">Where a downloaded list is kept.</param>
    /// <param name="localPath">The catalog folder's own list (<see cref="CatalogFileName"/>), used when <paramref name="url"/> is empty.</param>
    public IconDatabaseStore(HttpClient http, string url, string path, TimeSpan refresh, IAbLog? log = null, string? localPath = null)
    {
        _http = http; _url = url; Path = path; _refresh = refresh; _log = log; LocalPath = localPath;
    }

    public string Path { get; }
    public string? LocalPath { get; }
    public IconDatabase? Current { get; private set; }
    public string? LastError { get; private set; }

    /// <summary>True when the list read is the catalog folder's own file (no address set, and the file is there).</summary>
    public bool UsesLocalFile => string.IsNullOrWhiteSpace(_url) && LocalPath is not null && File.Exists(LocalPath);

    /// <summary>False when no address is set and the catalog folder has no list: icons then come from winget manifests only.</summary>
    public bool Configured => !string.IsNullOrWhiteSpace(_url) || UsesLocalFile;

    public async Task<IconDatabase?> EnsureAsync(bool force = false, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (string.IsNullOrWhiteSpace(_url))
            {
                // A copy downloaded from an address configured before is not used, and goes.
                if (!_cleaned)
                {
                    foreach (var leftover in new[] { Path, Path + ".checked", Path + ".etag", Path + ".url" })
                        if (File.Exists(leftover)) File.Delete(leftover);
                    _cleaned = true;
                }
                if (!UsesLocalFile)
                {
                    Current = null;
                    LastError = null;
                    return null;
                }
                // The organisation's own file: read again whenever it is edited. Its icons may sit on a share.
                // A file that cannot be read is tried again once it is saved again, not on every row; the last
                // good copy stays in use meanwhile.
                var edited = File.GetLastWriteTimeUtc(LocalPath!);
                if (edited != _loadedFrom)
                {
                    _loadedFrom = edited;
                    LastError = null;
                    Current = await Task.Run(() => IconDatabase.Load(LocalPath!, allowFileUrls: true), ct).ConfigureAwait(false);
                    _log?.Info($"Icon list: {Current.Count:N0} icons in {LocalPath}", "Metadata");
                }
                return Current;
            }
            var file = await CachedDownload.EnsureAsync(_http, _url, Path, _refresh, force, ct).ConfigureAwait(false);
            LastError = file.Error;
            if (file.Error is not null) _log?.Warn($"Icon database: {file.Error}{(file.Available ? " (using the last copy)" : "")}", "Metadata");
            if (!file.Available) return Current;
            var stamp = File.GetLastWriteTimeUtc(Path);
            if (Current is null || stamp != _loadedFrom)
            {
                // A list on a share (a file URL the administrator configured) may point at icons on the share too.
                var local = Uri.TryCreate(_url, UriKind.Absolute, out var source) && source.IsFile;
                Current = await Task.Run(() => IconDatabase.Load(Path, local), ct).ConfigureAwait(false);
                _loadedFrom = stamp;
                _log?.Info($"Icon database: {Current.Count:N0} icons", "Metadata");
            }
            return Current;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            LastError = ex.Message;
            _log?.Warn($"Icon database: {ex.Message}", "Metadata");
            return Current;
        }
        finally { _gate.Release(); }
    }
}
