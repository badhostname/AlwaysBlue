// AlwaysBlue.Core: winget's own package index, for the Catalog's winget list,
// search and the Evergreen-to-winget crosswalk. winget publishes it as
// source2.msix (a zip) holding Public/index.db, a SQLite database with one row
// per package (id, name, moniker, latest version) and tables of normalised
// names, publishers and tags. It is read once into memory. Each row's hash
// leads to the package's merged manifest on winget's CDN (WinGetCdn), where the
// Catalog reads descriptions; runs still take versions and installers from the
// winget-pkgs manifests (Get-AlwaysBlueWinGetVersion).
using System.IO.Compression;
using AlwaysBlue.Logging;
using Microsoft.Data.Sqlite;

namespace AlwaysBlue.Metadata;

/// <summary>
/// One winget package as the index lists it. <paramref name="Hash"/> is the SHA-256 (lower-case hex) of its
/// versionData file on winget's CDN, which names that file's address too (<see cref="WinGetCdn"/>).
/// </summary>
public sealed record WinGetPackage(
    string Id, string Name, string? Moniker, string LatestVersion,
    IReadOnlyList<string> Publishers, IReadOnlyList<string> NormalizedNames, IReadOnlyList<string> Tags, string? Hash = null)
{
    /// <summary>The package folder in winget-pkgs: manifests/7/7zip/7zip.</summary>
    public string ManifestPath => "manifests/" + char.ToLowerInvariant(Id[0]) + "/" + Id.Replace('.', '/');

    /// <summary>The package folder on GitHub, where a technician can read its manifests.</summary>
    public string ManifestUrl => "https://github.com/microsoft/winget-pkgs/tree/master/" + ManifestPath;
}

public sealed class WinGetIndex
{
    private readonly Dictionary<string, WinGetPackage> _byId;

    public WinGetIndex(IReadOnlyList<WinGetPackage> packages, DateTimeOffset? builtUtc = null)
    {
        Packages = packages;
        BuiltUtc = builtUtc;
        _byId = new Dictionary<string, WinGetPackage>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in packages) _byId.TryAdd(p.Id, p);
    }

    public IReadOnlyList<WinGetPackage> Packages { get; }

    /// <summary>When winget built the index (its lastwritetime), when it says.</summary>
    public DateTimeOffset? BuiltUtc { get; }

    /// <summary>The package with this ID, ignoring case (winget-pkgs folders are case-sensitive; the returned Id has the right case).</summary>
    public WinGetPackage? Find(string? id) => id is not null && _byId.TryGetValue(id.Trim(), out var p) ? p : null;

    /// <summary>
    /// Packages where every word of the query is in the ID, name, moniker or a tag, best first: the exact ID, moniker
    /// or name, then IDs and names that start with the query, then the rest; shorter names first within each.
    /// </summary>
    public IReadOnlyList<WinGetPackage> Search(string query, int limit = 50)
    {
        var q = query.Trim();
        if (q.Length == 0) return Array.Empty<WinGetPackage>();
        var terms = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return Packages
            .Where(p => terms.All(t => Matches(p, t)))
            .Select(p => (p, rank: Rank(p, q)))
            .OrderBy(x => x.rank).ThenBy(x => x.p.Name.Length).ThenBy(x => x.p.Id, StringComparer.OrdinalIgnoreCase)
            .Take(limit).Select(x => x.p).ToList();

        static bool Matches(WinGetPackage p, string t)
            => p.Id.Contains(t, StringComparison.OrdinalIgnoreCase)
               || p.Name.Contains(t, StringComparison.OrdinalIgnoreCase)
               || (p.Moniker?.Contains(t, StringComparison.OrdinalIgnoreCase) ?? false)
               || p.Tags.Any(tag => tag.Equals(t, StringComparison.OrdinalIgnoreCase));

        static int Rank(WinGetPackage p, string q)
            => p.Id.Equals(q, StringComparison.OrdinalIgnoreCase) ? 0
             : string.Equals(p.Moniker, q, StringComparison.OrdinalIgnoreCase) ? 1
             : p.Name.Equals(q, StringComparison.OrdinalIgnoreCase) ? 2
             : p.Id.StartsWith(q, StringComparison.OrdinalIgnoreCase) ? 3
             : p.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase) ? 4
             : 5;
    }

    /// <summary>Reads a V2 index database (Public/index.db of source2.msix) into memory.</summary>
    public static WinGetIndex Load(string databasePath)
    {
        // Pooling off: a pooled connection keeps the file open, and the next refresh replaces it.
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false,
        }.ToString());
        connection.Open();

        var major = Scalar(connection, "SELECT value FROM metadata WHERE name = 'majorVersion'");
        if (major != "2") throw new InvalidDataException($"The winget index is schema {major ?? "unknown"}, not 2 (source2.msix)");
        DateTimeOffset? built = long.TryParse(Scalar(connection, "SELECT value FROM metadata WHERE name = 'lastwritetime'"), out var unix)
            ? DateTimeOffset.FromUnixTimeSeconds(unix) : null;

        var publishers = Lookup(connection, "SELECT package, norm_publisher FROM norm_publishers2");
        var names = Lookup(connection, "SELECT package, norm_name FROM norm_names2");
        var tags = Lookup(connection, "SELECT m.package, t.tag FROM tags2_map m JOIN tags2 t ON t.rowid = m.tag");

        // The hash column leads to the package's files on winget's CDN; an index without it still lists packages.
        var hasHash = Scalar(connection, "SELECT COUNT(*) FROM pragma_table_info('packages') WHERE name = 'hash'") != "0";
        var packages = new List<WinGetPackage>(20000);
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT rowid, id, name, moniker, latest_version" + (hasHash ? ", hash" : "") + " FROM packages";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var row = r.GetInt64(0);
                var id = r.GetString(1);
                if (id.Length == 0) continue;
                string? hash = null;
                if (hasHash && !r.IsDBNull(5) && r.GetValue(5) is byte[] { Length: 32 } bytes) hash = Convert.ToHexString(bytes).ToLowerInvariant();
                packages.Add(new WinGetPackage(id, r.GetString(2), r.IsDBNull(3) ? null : NullIfEmpty(r.GetString(3)), r.GetString(4),
                    publishers.GetValueOrDefault(row) ?? (IReadOnlyList<string>)Array.Empty<string>(),
                    names.GetValueOrDefault(row) ?? (IReadOnlyList<string>)Array.Empty<string>(),
                    tags.GetValueOrDefault(row) ?? (IReadOnlyList<string>)Array.Empty<string>(), hash));
            }
        }
        return new WinGetIndex(packages, built);
    }

    private static string? Scalar(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar()?.ToString();
    }

    private static Dictionary<long, List<string>> Lookup(SqliteConnection c, string sql)
    {
        var map = new Dictionary<long, List<string>>();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var key = r.GetInt64(0);
            if (!map.TryGetValue(key, out var list)) map[key] = list = new List<string>(2);
            list.Add(r.GetString(1));
        }
        return map;
    }

    private static string? NullIfEmpty(string s) => s.Length == 0 ? null : s;
}

/// <summary>
/// Keeps winget's index under the metadata cache (source2.msix and its extracted index.db) and in memory, checked
/// again once per refresh interval. Without network access the last copy is used.
/// </summary>
public sealed class WinGetIndexStore
{
    private readonly HttpClient _http;
    private readonly string _url;
    private readonly string _folder;
    private readonly TimeSpan _refresh;
    private readonly IAbLog? _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTime _loadedFrom;

    public WinGetIndexStore(HttpClient http, string url, string folder, TimeSpan refresh, IAbLog? log = null)
    {
        _http = http; _url = url; _folder = folder; _refresh = refresh; _log = log;
    }

    public string MsixPath => Path.Combine(_folder, "source2.msix");
    public string DatabasePath => Path.Combine(_folder, "index.db");

    /// <summary>The index as last loaded, or null before the first load.</summary>
    public WinGetIndex? Current { get; private set; }

    /// <summary>What went wrong on the last check, when something did (the last copy may still be in use).</summary>
    public string? LastError { get; private set; }

    /// <summary>The index, downloading it when it is missing or due. Null when there has never been a copy.</summary>
    public async Task<WinGetIndex?> EnsureAsync(bool force = false, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var file = await CachedDownload.EnsureAsync(_http, _url, MsixPath, _refresh, force, ct).ConfigureAwait(false);
            LastError = file.Error;
            if (file.Error is not null) _log?.Warn($"winget index: {file.Error}{(file.Available ? " (using the last copy)" : "")}", "Metadata");
            if (!file.Available) return Current;

            var msixTime = File.GetLastWriteTimeUtc(MsixPath);
            if (file.Downloaded || !File.Exists(DatabasePath) || File.GetLastWriteTimeUtc(DatabasePath) < msixTime)
                await Task.Run(Extract, ct).ConfigureAwait(false);
            if (Current is null || _loadedFrom != File.GetLastWriteTimeUtc(DatabasePath))
            {
                var stamp = File.GetLastWriteTimeUtc(DatabasePath);
                Current = await Task.Run(() => WinGetIndex.Load(DatabasePath), ct).ConfigureAwait(false);
                _loadedFrom = stamp;
                _log?.Info($"winget index: {Current.Packages.Count:N0} packages (built {Current.BuiltUtc:yyyy-MM-dd HH:mm} UTC)", "Metadata");
            }
            return Current;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or SqliteException or UnauthorizedAccessException)
        {
            LastError = ex.Message;
            _log?.Warn($"winget index: {ex.Message}", "Metadata");
            return Current;
        }
        finally { _gate.Release(); }
    }

    private void Extract()
    {
        using var zip = ZipFile.OpenRead(MsixPath);
        var entry = zip.GetEntry("Public/index.db") ?? throw new InvalidDataException($"{MsixPath} has no Public/index.db");
        var tmp = DatabasePath + ".tmp";
        entry.ExtractToFile(tmp, true);
        File.Move(tmp, DatabasePath, true);
        // ExtractToFile stamps the entry's own date; the extraction time is what tells a newer msix apart.
        File.SetLastWriteTimeUtc(DatabasePath, DateTime.UtcNow);
    }
}
