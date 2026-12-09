// AlwaysBlue.Core: what the Catalog shows about an app beyond its manifest -
// description, publisher, homepage, licence, release notes and icon. In order:
// what a technician set by hand (the catalog folder's _metadata.json, DetailsStore;
// each field they set wins, the rest come from below), then
// the winget package's merged manifest from winget's CDN (WinGetCdn; through the
// crosswalk for an Evergreen or custom app), or, when the CDN cannot be read, its
// default-locale manifest from winget-pkgs on GitHub (Get-AlwaysBlueWinGetPackageInfo,
// through PowerShell), then the icon list for the icon (the catalog
// folder's _icons.json, or the one Metadata.IconDatabaseUrl names), then the
// app's own manifest link as its homepage. The icon list is looked up whenever
// a record is read, so an edit to it shows at once. One record per app is kept in
// <DataRoot>\CachedMetadata\<source>\<app>.json and read again after
// Metadata.MetadataDays or when winget publishes a newer version.
using System.Text.Json;
using System.Text.Json.Serialization;
using AlwaysBlue.Config;
using AlwaysBlue.Logging;

namespace AlwaysBlue.Metadata;

/// <summary>An app the Catalog lists: where it comes from (Evergreen, AlwaysBlue, WinGet), its app or Package ID, its name and link.</summary>
public sealed record CatalogApp(string Source, string App, string? Name = null, string? Link = null);

/// <summary>What Get-AlwaysBlueWinGetPackageInfo returned, mapped.</summary>
public sealed record WinGetPackageInfo(
    string Id, string? Version, string? Name, string? Publisher, string? Description, string? Homepage,
    string? License, string? LicenseUrl, string? ReleaseNotesUrl, string? IconUrl, string? IconSha256, string? ManifestUrl);

/// <summary>Reads a winget package's default-locale manifest (Get-AlwaysBlueWinGetPackageInfo in the host); used when winget's CDN cannot be read.</summary>
public delegate Task<WinGetPackageInfo?> WinGetInfoReader(string id, string? version, CancellationToken ct);

/// <summary>One app's metadata as last read. Every field may be missing.</summary>
public sealed class AppMetadata
{
    public string Source { get; init; } = "";
    public string App { get; init; } = "";
    public string? WinGetId { get; init; }
    public string? WinGetVersion { get; init; }
    public CrosswalkState Crosswalk { get; init; }
    public string? Name { get; init; }
    public string? Publisher { get; init; }
    public string? Description { get; init; }
    public string? Homepage { get; init; }
    public string? License { get; init; }
    public string? LicenseUrl { get; init; }
    public string? ReleaseNotesUrl { get; init; }
    public string? ManifestUrl { get; init; }
    public string? IconUrl { get; init; }
    public string? IconSha256 { get; init; }
    /// <summary>Where the icon URL came from: "winget manifest" or "icon database (&lt;key&gt;)".</summary>
    public string? IconOrigin { get; init; }
    public DateTimeOffset FetchedUtc { get; init; }
    /// <summary>Why the winget manifest could not be read, when it could not (the rest still shows).</summary>
    public string? Error { get; init; }

    [JsonIgnore] public bool HasDescription => !string.IsNullOrWhiteSpace(Description);
    [JsonIgnore] public bool HasIcon => !string.IsNullOrWhiteSpace(IconUrl);

    /// <summary>What a technician set for this app in _metadata.json (already applied to the fields above); null when nothing.</summary>
    [JsonIgnore] public AppDetails? Details { get; init; }

    /// <summary>The same record with a technician's details laid over it: each text they set replaces winget's, and their icon replaces any other.</summary>
    public AppMetadata WithDetails(AppDetails details, ChosenIcon? icon) => new()
    {
        Source = Source, App = App, WinGetId = WinGetId, WinGetVersion = WinGetVersion, Crosswalk = Crosswalk, Name = Name,
        Publisher = details.Publisher ?? Publisher, Description = details.Description ?? Description, Homepage = details.Homepage ?? Homepage,
        License = License, LicenseUrl = LicenseUrl, ReleaseNotesUrl = ReleaseNotesUrl, ManifestUrl = ManifestUrl, FetchedUtc = FetchedUtc, Error = Error,
        IconUrl = icon?.Url ?? IconUrl, IconSha256 = icon is null ? IconSha256 : icon.Sha256, IconOrigin = icon?.Origin ?? IconOrigin,
        Details = details,
    };

    /// <summary>The same record with another icon (or none).</summary>
    public AppMetadata WithIcon(string? url, string? sha256, string? origin) => new()
    {
        Source = Source, App = App, WinGetId = WinGetId, WinGetVersion = WinGetVersion, Crosswalk = Crosswalk, Name = Name,
        Publisher = Publisher, Description = Description, Homepage = Homepage, License = License, LicenseUrl = LicenseUrl,
        ReleaseNotesUrl = ReleaseNotesUrl, ManifestUrl = ManifestUrl, FetchedUtc = FetchedUtc, Error = Error,
        IconUrl = url, IconSha256 = sha256, IconOrigin = origin,
    };
}

public sealed class MetadataService
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly MetadataConfig _config;
    private readonly string _recordRoot;
    private readonly WinGetInfoReader _reader;
    private readonly WinGetCdn? _cdn;
    private readonly IAbLog? _log;
    private CrosswalkSuggester? _suggester;
    private WinGetIndex? _suggesterIndex;

    public MetadataService(MetadataConfig config, string metadataCachePath, string mediaCachePath, string catalogPath,
        HttpClient http, WinGetInfoReader reader, IAbLog? log = null, Func<byte[], byte[]?>? downsize = null)
    {
        _config = config;
        _reader = reader;
        _log = log;
        _recordRoot = Path.Combine(metadataCachePath, "Apps");
        var refresh = TimeSpan.FromHours(Math.Max(1, config.RefreshHours));
        Index = new WinGetIndexStore(http, config.WinGetIndexUrl, Path.Combine(metadataCachePath, "WinGet"), refresh, log);
        // The package files sit beside the index on the same source (a mirror of it works the same).
        _cdn = WinGetCdn.BaseFrom(config.WinGetIndexUrl) is { } cdnBase ? new WinGetCdn(http, cdnBase, log) : null;
        IconDb = new IconDatabaseStore(http, config.IconDatabaseUrl, Path.Combine(metadataCachePath, "icon-database.json"), refresh, log,
            Path.Combine(catalogPath, IconDatabaseStore.CatalogFileName));
        Icons = new IconCache(http, mediaCachePath, downsize);
        Crosswalk = new CrosswalkStore(catalogPath);
        Details = new DetailsStore(catalogPath);
    }

    /// <summary>Built from alwaysblue.json's Metadata, Paths and Proxy.</summary>
    public static MetadataService FromConfig(AlwaysBlueConfig cfg, WinGetInfoReader reader, IAbLog? log = null, Func<byte[], byte[]?>? downsize = null)
        => new(cfg.Metadata, cfg.Paths.MetadataCachePath, cfg.Paths.MediaCachePath, cfg.Paths.ResolvedCatalogPath,
            MetadataHttp.Create(cfg.Proxy), reader, log, downsize);

    public bool Enabled => _config.Enabled;
    public WinGetIndexStore Index { get; }
    public IconDatabaseStore IconDb { get; }
    public IconCache Icons { get; }
    public CrosswalkStore Crosswalk { get; }

    /// <summary>The details technicians gave apps by hand (_metadata.json), laid over every record that is read.</summary>
    public DetailsStore Details { get; }

    /// <summary>The name matcher over the current index (rebuilt when the index changes); null without an index.</summary>
    public CrosswalkSuggester? Suggester
    {
        get
        {
            var index = Index.Current;
            if (index is null) return null;
            if (!ReferenceEquals(index, _suggesterIndex))
            {
                _suggester = new CrosswalkSuggester(index);
                _suggesterIndex = index;
            }
            return _suggester;
        }
    }

    /// <summary>The app's winget package: itself, confirmed, a clear suggestion, or none. Needs the index for suggestions.</summary>
    public CrosswalkMatch Match(CatalogApp app, IReadOnlyDictionary<string, CrosswalkEntry>? confirmed = null)
    {
        confirmed ??= Crosswalk.Read();
        var suggester = Suggester;
        if (suggester is not null) return suggester.Match(app.Source, app.App, app.Name, confirmed);
        if (string.Equals(app.Source, "WinGet", StringComparison.OrdinalIgnoreCase)) return new CrosswalkMatch(app.App, CrosswalkState.Self, Array.Empty<CrosswalkSuggestion>());
        return confirmed.TryGetValue(CrosswalkStore.Key(app.Source, app.App), out var e)
            ? new CrosswalkMatch(e.WinGet, e.WinGet is null ? CrosswalkState.ConfirmedNone : CrosswalkState.Confirmed, Array.Empty<CrosswalkSuggestion>())
            : new CrosswalkMatch(null, CrosswalkState.Unknown, Array.Empty<CrosswalkSuggestion>());
    }

    /// <summary>The last record kept for an app, without any network access; null when there is none.</summary>
    public AppMetadata? ReadCached(CatalogApp app)
    {
        var file = RecordPath(app);
        AppMetadata? record;
        try { record = File.Exists(file) ? JsonSerializer.Deserialize<AppMetadata>(File.ReadAllText(file), Json) : null; }
        catch (Exception ex) when (ex is JsonException or IOException) { return null; }
        return record is null ? null : ApplyDetails(ApplyIconList(record, app), app);
    }

    /// <summary>
    /// A technician's details come last and win: the text they set, and their icon (a file under the catalog, an
    /// icon-list key, an address). Read from _metadata.json as it is now, so an edit shows at once.
    /// </summary>
    private AppMetadata ApplyDetails(AppMetadata r, CatalogApp app)
    {
        var d = Details.Get(app.Source, app.App);
        if (d.IsEmpty) return r;
        var icon = d.HasIcon ? Details.ResolveIcon(d, IconDb.Current) : null;
        return r.WithDetails(d, icon);
    }

    /// <summary>How <see cref="AppMetadata.IconOrigin"/> starts for an icon from the icon list.</summary>
    public const string IconDatabaseOrigin = "icon database";

    /// <summary><see cref="AppMetadata.IconOrigin"/> for the winget manifest's own icon.</summary>
    public const string ManifestOrigin = "winget manifest";

    /// <summary>The icon list's keys for an app: its winget package's, then (not for a winget row) its own ID and name.</summary>
    private static List<string> ListKeys(CatalogApp app, string? winGetId)
    {
        var keys = new List<string>();
        if (winGetId is not null) keys.AddRange(IconDatabase.WinGetKeys(winGetId));
        if (!string.Equals(app.Source, "WinGet", StringComparison.OrdinalIgnoreCase)) keys.AddRange(IconDatabase.AppKeys(app.App, app.Name));
        return keys;
    }

    /// <summary>
    /// A kept record's icon, unless the manifest gave it, follows the icon list as it is now: an entry added, changed
    /// or removed shows at once instead of after MetadataDays. Before the list is loaded, the kept icon stands.
    /// </summary>
    private AppMetadata ApplyIconList(AppMetadata r, CatalogApp app)
    {
        if (string.Equals(r.IconOrigin, ManifestOrigin, StringComparison.Ordinal)) return r;
        var db = IconDb.Current;
        if (db is null) return IconDb.Configured || !r.HasIcon ? r : r.WithIcon(null, null, null);
        var hit = db.FindFirst(ListKeys(app, r.WinGetId));
        if (hit is null) return r.HasIcon ? r.WithIcon(null, null, null) : r;
        var origin = $"{IconDatabaseOrigin} ({hit.Value.Key})";
        return hit.Value.Url == r.IconUrl && origin == r.IconOrigin ? r : r.WithIcon(hit.Value.Url, null, origin);
    }

    /// <summary>
    /// The app's metadata: the kept record while it is fresh (same winget package and version, younger than
    /// MetadataDays), else read again. <paramref name="refresh"/> reads again regardless.
    /// </summary>
    public async Task<AppMetadata> GetAsync(CatalogApp app, bool refresh = false, IReadOnlyDictionary<string, CrosswalkEntry>? confirmed = null, CancellationToken ct = default)
    {
        if (!Enabled) return ApplyDetails(Fallback(app, null), app);
        var index = await Index.EnsureAsync(false, ct).ConfigureAwait(false);
        var db = await IconDb.EnsureAsync(false, ct).ConfigureAwait(false);
        var match = Match(app, confirmed);
        var package = index?.Find(match.WinGetId);
        var winGetId = package?.Id ?? match.WinGetId;

        var cached = ReadCached(app);
        if (!refresh && cached is not null
            && string.Equals(cached.WinGetId, winGetId, StringComparison.Ordinal)
            && (package is null || string.Equals(cached.WinGetVersion, package.LatestVersion, StringComparison.Ordinal))
            && cached.Crosswalk == match.State
            && DateTimeOffset.UtcNow - cached.FetchedUtc < TimeSpan.FromDays(Math.Max(1, _config.MetadataDays)))
            return cached;

        WinGetPackageInfo? info = null;
        string? error = null;
        if (winGetId is not null)
        {
            // winget's CDN first: two small requests, no PowerShell and no GitHub rate limit.
            if (package is not null && _cdn is not null)
            {
                try { info = await _cdn.ReadAsync(package, package.LatestVersion, ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log?.Warn($"Metadata: {winGetId}: winget's CDN could not be read ({ex.Message}); reading winget-pkgs on GitHub instead", "Metadata");
                }
            }
            if (info is null)
            {
                try { info = await _reader(winGetId, package?.LatestVersion, ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    error = ex is Pipeline.AlwaysBlueException ab ? $"[{ab.Code}] {ab.Message}" : ex.Message;
                    _log?.Warn($"Metadata: {winGetId}: {ex.Message}", "Metadata");
                }
            }
        }

        string? iconUrl = info?.IconUrl, iconSha = info?.IconSha256, iconOrigin = iconUrl is null ? null : ManifestOrigin;
        if (iconUrl is null && db?.FindFirst(ListKeys(app, winGetId)) is { } hit) { iconUrl = hit.Url; iconOrigin = $"{IconDatabaseOrigin} ({hit.Key})"; }

        var record = new AppMetadata
        {
            Source = app.Source,
            App = app.App,
            WinGetId = winGetId,
            WinGetVersion = package?.LatestVersion ?? info?.Version,
            Crosswalk = match.State,
            Name = info?.Name ?? package?.Name ?? app.Name,
            Publisher = info?.Publisher,
            Description = info?.Description,
            Homepage = info?.Homepage ?? NullIfEmpty(app.Link),
            License = info?.License,
            LicenseUrl = info?.LicenseUrl,
            ReleaseNotesUrl = info?.ReleaseNotesUrl,
            ManifestUrl = info?.ManifestUrl ?? package?.ManifestUrl,
            IconUrl = iconUrl,
            IconSha256 = iconSha,
            IconOrigin = iconOrigin,
            FetchedUtc = DateTimeOffset.UtcNow,
            Error = error,
        };
        Save(record);
        return ApplyDetails(record, app);
    }

    /// <summary>
    /// A list row's icon, cheaply: the kept record's icon when there is one, else the icon database by the app's
    /// winget package (from the index already loaded) and its own name. No manifest is read, so scrolling a long list
    /// costs no GitHub request; the details view reads the manifest (<see cref="GetAsync"/>).
    /// </summary>
    public async Task<string?> GetRowIconAsync(CatalogApp app, IReadOnlyDictionary<string, CrosswalkEntry>? confirmed = null, CancellationToken ct = default)
    {
        if (!Enabled) return null;
        var db = await IconDb.EnsureAsync(false, ct).ConfigureAwait(false);
        string? url = null, sha = null;
        // A technician's icon first; then a kept record (it already follows the icon list, ReadCached); without one,
        // the list by the app's winget match.
        var details = Details.Get(app.Source, app.App);
        if (details.HasIcon && Details.ResolveIcon(details, db) is { } chosen) { url = chosen.Url; sha = chosen.Sha256; }
        else if (ReadCached(app) is { } record) { url = record.IconUrl; sha = record.IconSha256; }
        else if (db is not null) url = db.FindFirst(ListKeys(app, Match(app, confirmed).WinGetId))?.Url;
        return url is null ? null : await Icons.GetAsync(app.Source, app.App, url, sha, ct).ConfigureAwait(false);
    }

    /// <summary>The app's icon on disk, downloading it when needed; null when it has none or it cannot be had.</summary>
    public Task<string?> GetIconAsync(AppMetadata m, CancellationToken ct = default)
        => m.IconUrl is null || !Enabled ? Task.FromResult<string?>(null) : Icons.GetAsync(m.Source, m.App, m.IconUrl, m.IconSha256, ct);

    /// <summary>The icon already on disk for a record, without any network access.</summary>
    public string? PeekIcon(AppMetadata m) => Icons.Peek(m.Source, m.App, m.IconUrl);

    private static AppMetadata Fallback(CatalogApp app, string? error) => new()
    {
        Source = app.Source, App = app.App, Name = app.Name, Homepage = NullIfEmpty(app.Link),
        Crosswalk = string.Equals(app.Source, "WinGet", StringComparison.OrdinalIgnoreCase) ? CrosswalkState.Self : CrosswalkState.Unknown,
        WinGetId = string.Equals(app.Source, "WinGet", StringComparison.OrdinalIgnoreCase) ? app.App : null,
        FetchedUtc = DateTimeOffset.UtcNow, Error = error,
    };

    private string RecordPath(CatalogApp app) => Path.Combine(_recordRoot, IconCache.Safe(app.Source), IconCache.Safe(app.App) + ".json");

    private void Save(AppMetadata record)
    {
        try
        {
            var file = RecordPath(new CatalogApp(record.Source, record.App));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var tmp = file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(record, Json));
            File.Move(tmp, file, true);
        }
        catch (IOException ex) { _log?.Warn($"Metadata: could not keep {record.Source}/{record.App} ({ex.Message})", "Metadata"); }
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
