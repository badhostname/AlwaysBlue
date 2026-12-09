// AlwaysBlue.Core: the details a technician gives an app by hand - publisher,
// description, homepage and icon - when its winget package and the icon list
// have none, or the wrong ones (a custom app such as AWS Wickr has no winget
// package to lean on). They live in <catalog>\_metadata.json, beside the app
// policies and the crosswalk, keyed "<Source>/<App>", so every technician and
// the service share them and git keeps their history. An icon is one of: a
// file (copied by the GUI into <catalog>\_media\<source>-<app>.png, kept as a
// path relative to the catalog folder), a key of the icon list (_icons.json),
// or an http(s) address. These come before the winget manifest and the icon
// list; a field left empty keeps what those give.
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AlwaysBlue.Metadata;

/// <summary>What a technician set for one app. Every field may be null (keep what winget or the icon list gives).</summary>
public sealed record AppDetails(string? Publisher, string? Description, string? Homepage, string? Icon, string? IconKey, DateTimeOffset? Updated)
{
    public static readonly AppDetails Empty = new(null, null, null, null, null, null);

    public bool HasText => !string.IsNullOrWhiteSpace(Publisher) || !string.IsNullOrWhiteSpace(Description) || !string.IsNullOrWhiteSpace(Homepage);
    public bool HasIcon => !string.IsNullOrWhiteSpace(Icon) || !string.IsNullOrWhiteSpace(IconKey);
    public bool IsEmpty => !HasText && !HasIcon;

    /// <summary>True when <see cref="Icon"/> is an http(s) address rather than a file.</summary>
    public bool IconIsUrl => Icon is not null && Uri.TryCreate(Icon, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps);
}

/// <summary>An icon a technician chose, resolved to what the icon cache downloads: an address, its hash for a file, and where it came from.</summary>
public sealed record ChosenIcon(string Url, string? Sha256, string Origin, string? LocalPath);

public sealed class DetailsStore
{
    public const string FileName = "_metadata.json";

    /// <summary>The folder under the catalog that holds icon files technicians picked.</summary>
    public const string MediaFolderName = "_media";

    private const string Comment = "Details technicians gave apps in the Catalog view (publisher, description, homepage, icon), used before what winget's manifests and the icon list say. Icon: a file under _media (relative to this folder) or an http(s) address; IconKey: a key of _icons.json. Runs copy a chosen icon into the bundle and download nothing.";

    private readonly object _gate = new();
    private DateTime _readAt = DateTime.MinValue;
    private long _readLength = -1;
    private IReadOnlyDictionary<string, AppDetails> _current = new Dictionary<string, AppDetails>();

    public DetailsStore(string catalogPath)
    {
        CatalogPath = catalogPath;
        Path = System.IO.Path.Combine(catalogPath, FileName);
    }

    public string CatalogPath { get; }
    public string Path { get; }
    public string MediaPath => System.IO.Path.Combine(CatalogPath, MediaFolderName);

    /// <summary>"Evergreen/GoogleChrome": the key of an app (its source and app ID), the crosswalk's.</summary>
    public static string Key(string source, string app) => CrosswalkStore.Key(source, app);

    /// <summary>
    /// Every app's details by key. Read again only when the file changed (its write time or size), so a list of a
    /// thousand rows costs one stat each; an unreadable file keeps the last good copy.
    /// </summary>
    public IReadOnlyDictionary<string, AppDetails> Read()
    {
        lock (_gate)
        {
            var info = new FileInfo(Path);
            if (!info.Exists)
            {
                _current = new Dictionary<string, AppDetails>();
                _readAt = DateTime.MinValue; _readLength = -1;
                return _current;
            }
            if (info.LastWriteTimeUtc == _readAt && info.Length == _readLength) return _current;
            try
            {
                _current = Parse(File.ReadAllText(Path));
                _readAt = info.LastWriteTimeUtc; _readLength = info.Length;
            }
            catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException) { LastError = ex.Message; }
            return _current;
        }
    }

    /// <summary>The app's details, or <see cref="AppDetails.Empty"/>.</summary>
    public AppDetails Get(string source, string app) => Read().TryGetValue(Key(source, app), out var d) ? d : AppDetails.Empty;

    /// <summary>Why the file could not be read the last time it changed, when it could not.</summary>
    public string? LastError { get; private set; }

    internal static IReadOnlyDictionary<string, AppDetails> Parse(string json)
    {
        var map = new Dictionary<string, AppDetails>(StringComparer.OrdinalIgnoreCase);
        var root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        if (root?["Apps"] is not JsonObject apps) return map;
        foreach (var (key, value) in apps)
        {
            if (value is not JsonObject o) continue;
            DateTimeOffset? at = DateTimeOffset.TryParse(Text(o, "Updated"), out var t) ? t : null;
            var d = new AppDetails(Text(o, "Publisher"), Text(o, "Description"), Text(o, "Homepage"), Text(o, "Icon"), Text(o, "IconKey"), at);
            if (!d.IsEmpty) map[key] = d;
        }
        return map;

        static string? Text(JsonObject o, string name)
        {
            var v = o[name]?.GetValue<string>();
            return string.IsNullOrWhiteSpace(v) ? null : v.Trim();
        }
    }

    /// <summary>Records an app's details (empty ones remove the entry). Other apps' entries are kept; the file stays sorted.</summary>
    public void Set(string source, string app, AppDetails details)
    {
        JsonObject? value = details.IsEmpty ? null : new JsonObject
        {
            ["Publisher"] = details.Publisher,
            ["Description"] = details.Description,
            ["Homepage"] = details.Homepage,
            ["Icon"] = details.Icon,
            ["IconKey"] = details.IconKey,
            ["Updated"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
        };
        if (value is not null)
            foreach (var k in value.Where(kv => kv.Value is null).Select(kv => kv.Key).ToList()) value.Remove(k);
        CatalogAnswers.Update(Path, Comment, Key(source, app), value);
    }

    /// <summary>Removes an app's details, so winget and the icon list decide again.</summary>
    public void Forget(string source, string app) => CatalogAnswers.Update(Path, Comment, Key(source, app), null);

    /// <summary>The file name a picked icon is kept under: _media\&lt;source&gt;-&lt;app&gt;.&lt;ext&gt;, relative to the catalog folder with forward slashes.</summary>
    public static string MediaRelativePath(string source, string app, string extension)
        => MediaFolderName + "/" + IconCache.Safe(source + "-" + app).ToLowerInvariant() + (extension.StartsWith('.') ? extension : "." + extension);

    /// <summary>A details Icon that names a file, as a full path (relative paths are under the catalog folder); null for an address or none.</summary>
    public string? IconFilePath(AppDetails details)
    {
        if (string.IsNullOrWhiteSpace(details.Icon) || details.IconIsUrl) return null;
        var text = Environment.ExpandEnvironmentVariables(details.Icon.Replace('/', System.IO.Path.DirectorySeparatorChar));
        return System.IO.Path.GetFullPath(System.IO.Path.IsPathRooted(text) ? text : System.IO.Path.Combine(CatalogPath, text));
    }

    /// <summary>
    /// The icon the details name, as the icon cache fetches it: a file becomes a file: address with its SHA-256 (so a
    /// replaced file is fetched again), an icon-list key becomes that entry's address (null when the list lacks it),
    /// an http(s) address stays. Null when the details name no icon, or name a file that is not there.
    /// </summary>
    public ChosenIcon? ResolveIcon(AppDetails details, IconDatabase? icons)
    {
        if (!string.IsNullOrWhiteSpace(details.Icon))
        {
            if (details.IconIsUrl) return new ChosenIcon(details.Icon, null, ChosenOrigin, null);
            var file = IconFilePath(details);
            if (file is null || !File.Exists(file)) return null;
            string? sha = null;
            try { using var s = File.OpenRead(file); sha = Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant(); }
            catch (IOException) { }
            return new ChosenIcon(new Uri(file).AbsoluteUri, sha, ChosenOrigin, file);
        }
        if (!string.IsNullOrWhiteSpace(details.IconKey) && icons?.Find(details.IconKey) is { } url)
            return new ChosenIcon(url, null, $"{ChosenOrigin}: icon list ({details.IconKey})", null);
        return null;
    }

    /// <summary>How <see cref="AppMetadata.IconOrigin"/> starts for an icon a technician chose.</summary>
    public const string ChosenOrigin = "chosen in the Catalog";
}

/// <summary>
/// The files of technicians' answers in the catalog folder (_crosswalk.json, _metadata.json): one JSON object "Apps"
/// keyed by app, kept sorted with LF line endings so it diffs cleanly in git, written whole under one lock.
/// </summary>
internal static class CatalogAnswers
{
    private static readonly object WriteLock = new();

    public static void Update(string path, string comment, string key, JsonObject? value)
    {
        lock (WriteLock)
        {
            JsonObject root;
            if (File.Exists(path))
                root = JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) as JsonObject ?? new JsonObject();
            else
                root = new JsonObject { ["_comment"] = comment };
            if (root["Apps"] is not JsonObject apps) root["Apps"] = apps = new JsonObject();
            var existing = apps.Select(kv => kv.Key).FirstOrDefault(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
            if (existing is not null) apps.Remove(existing);
            if (value is not null) apps[key] = value;

            var sorted = new JsonObject();
            foreach (var k in apps.Select(kv => kv.Key).OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList())
            {
                var v = apps[k];
                apps.Remove(k);
                sorted[k] = v;
            }
            root["Apps"] = sorted;

            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            var json = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).Replace("\r\n", "\n") + "\n";
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, path, true);
        }
    }
}
