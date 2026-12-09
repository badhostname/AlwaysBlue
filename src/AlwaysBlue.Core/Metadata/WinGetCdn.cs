// AlwaysBlue.Core: a winget package's description, homepage, licence and icon from
// winget's own CDN - how winget (and UniGetUI through it) reads them. The index
// row's hash names packages/<Id>/<hash[0..8]>/versionData.mszyml (MSZIP YAML: each
// version's manifest path and SHA-256); that manifest is the merged one, every
// locale in one YAML file with the default locale at the root. Two small requests
// to Microsoft's CDN, both checked against their hashes: no GitHub, no rate limit,
// no PowerShell. Runs never use this.
using System.Security.Cryptography;
using System.Text;
using AlwaysBlue.Logging;
using YamlDotNet.RepresentationModel;

namespace AlwaysBlue.Metadata;

public sealed class WinGetCdn
{
    /// <summary>Largest file accepted from the CDN (a merged manifest is a few KB).</summary>
    public const int MaxBytes = 4 * 1024 * 1024;

    private readonly HttpClient _http;
    private readonly IAbLog? _log;

    /// <param name="baseUrl">The source's root, ending in a slash: https://cdn.winget.microsoft.com/cache/.</param>
    public WinGetCdn(HttpClient http, string baseUrl, IAbLog? log = null)
    {
        _http = http;
        BaseUrl = baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/";
        _log = log;
    }

    public string BaseUrl { get; }

    /// <summary>The source root an index address lives in (the folder of source2.msix), or null when it has none.</summary>
    public static string? BaseFrom(string indexUrl)
    {
        if (!Uri.TryCreate(indexUrl, UriKind.Absolute, out var u)) return null;
        if (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp && !u.IsFile) return null;
        var root = new Uri(u, ".").AbsoluteUri;
        return root.EndsWith('/') ? root : root + "/";
    }

    /// <summary>The address of a package's versionData file, from its index hash.</summary>
    public string VersionDataUrl(WinGetPackage p)
        => $"{BaseUrl}packages/{Uri.EscapeDataString(p.Id)}/{p.Hash![..8]}/versionData.mszyml";

    /// <summary>
    /// The package's metadata for <paramref name="version"/> (the index's latest when null), or null when the index
    /// row has no hash. Throws when a file cannot be had or does not match its hash; the caller falls back.
    /// </summary>
    public async Task<WinGetPackageInfo?> ReadAsync(WinGetPackage package, string? version, CancellationToken ct)
    {
        if (package.Hash is not { Length: 64 }) return null;
        var started = System.Diagnostics.Stopwatch.StartNew();

        var versionData = await GetAsync(VersionDataUrl(package), ct).ConfigureAwait(false);
        Verify(versionData, package.Hash, "versionData of " + package.Id);
        var versions = ParseVersionData(Encoding.UTF8.GetString(MsZip.Decompress(versionData)));
        var want = version ?? package.LatestVersion;
        var entry = versions.FirstOrDefault(v => string.Equals(v.Version, want, StringComparison.OrdinalIgnoreCase))
                    ?? versions.FirstOrDefault()
                    ?? throw new InvalidDataException($"versionData of {package.Id} lists no versions");

        var manifest = await GetAsync(BaseUrl + entry.RelativePath, ct).ConfigureAwait(false);
        if (entry.Sha256 is not null) Verify(manifest, entry.Sha256, $"manifest of {package.Id} {entry.Version}");
        var info = ParseManifest(Encoding.UTF8.GetString(manifest).TrimStart('﻿'), package, entry.Version);
        _log?.Info($"winget CDN: {package.Id} {entry.Version} read in {started.ElapsedMilliseconds} ms", "Metadata");
        return info;
    }

    public sealed record VersionEntry(string Version, string RelativePath, string? Sha256);

    /// <summary>versionData: { sV: 1.0, vD: [ { v: version, rP: manifest path, s256H: its SHA-256 } ] }.</summary>
    public static IReadOnlyList<VersionEntry> ParseVersionData(string yaml)
    {
        var root = Load(yaml);
        var list = new List<VersionEntry>();
        if (root.Children.TryGetValue(new YamlScalarNode("vD"), out var vd) && vd is YamlSequenceNode seq)
            foreach (var item in seq.OfType<YamlMappingNode>())
                if (Str(item, "v") is { } v && Str(item, "rP") is { } rp && !rp.Contains("..", StringComparison.Ordinal) && !rp.StartsWith('/'))
                    list.Add(new VersionEntry(v, rp, Str(item, "s256H")?.ToLowerInvariant()));
        return list;
    }

    /// <summary>The merged manifest's root (its default locale) mapped as Get-AlwaysBlueWinGetPackageInfo maps a locale file.</summary>
    public static WinGetPackageInfo ParseManifest(string yaml, WinGetPackage package, string version)
    {
        var root = Load(yaml);
        var description = Str(root, "Description") ?? Str(root, "ShortDescription");
        var icon = PickIcon(root);
        var shownVersion = Str(root, "PackageVersion") ?? version;
        return new WinGetPackageInfo(
            Str(root, "PackageIdentifier") ?? package.Id, shownVersion, Str(root, "PackageName") ?? package.Name, Str(root, "Publisher"),
            description, Str(root, "PackageUrl"), Str(root, "License"), Str(root, "LicenseUrl"), Str(root, "ReleaseNotesUrl"),
            icon?.Url, icon?.Sha256, package.ManifestUrl + "/" + Uri.EscapeDataString(shownVersion));
    }

    /// <summary>The manifest's own icon: default theme first, then PNG, then the largest size (as the PowerShell reader picks).</summary>
    private static (string Url, string? Sha256)? PickIcon(YamlMappingNode root)
    {
        if (!root.Children.TryGetValue(new YamlScalarNode("Icons"), out var node) || node is not YamlSequenceNode icons) return null;
        var best = icons.OfType<YamlMappingNode>()
            .Select(i => (Url: Str(i, "IconUrl"), Theme: Str(i, "IconTheme"), Type: Str(i, "IconFileType"), Res: Str(i, "IconResolution"), Sha: Str(i, "IconSha256")))
            .Where(i => i.Url is not null && Uri.TryCreate(i.Url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp))
            .OrderBy(i => i.Theme is null or "default" ? 0 : i.Theme == "light" ? 1 : 2)
            .ThenBy(i => i.Type switch { "png" => 0, "jpeg" => 1, "ico" => 2, _ => 3 })
            .ThenByDescending(i => int.TryParse(i.Res?.Split('x')[0], out var px) ? px : 0)
            .FirstOrDefault();
        return best.Url is null ? null : (best.Url, best.Sha?.ToLowerInvariant());
    }

    private static YamlMappingNode Load(string yaml)
    {
        var stream = new YamlStream();
        using (var reader = new StringReader(yaml)) stream.Load(reader);
        return stream.Documents.FirstOrDefault()?.RootNode as YamlMappingNode
               ?? throw new InvalidDataException("the YAML has no mapping at its root");
    }

    private static string? Str(YamlMappingNode map, string key)
        => map.Children.TryGetValue(new YamlScalarNode(key), out var n) && n is YamlScalarNode s && !string.IsNullOrWhiteSpace(s.Value) ? s.Value.Trim() : null;

    private static void Verify(byte[] data, string sha256, string what)
    {
        var actual = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        if (!string.Equals(actual, sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"{what} does not match its hash (the index may be newer than the CDN copy)");
    }

    private async Task<byte[]> GetAsync(string url, CancellationToken ct)
    {
        var uri = new Uri(url);
        if (uri.IsFile)
        {
            var info = new FileInfo(uri.LocalPath);
            if (!info.Exists) throw new FileNotFoundException($"{uri.LocalPath} is not there");
            if (info.Length > MaxBytes) throw new InvalidDataException($"{url} is larger than {MaxBytes} bytes");
            return await File.ReadAllBytesAsync(uri.LocalPath, ct).ConfigureAwait(false);
        }
        using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"GET {url} returned {(int)response.StatusCode}", null, response.StatusCode);
        if (response.Content.Headers.ContentLength > MaxBytes) throw new InvalidDataException($"{url} is larger than {MaxBytes} bytes");
        var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        if (bytes.Length > MaxBytes) throw new InvalidDataException($"{url} is larger than {MaxBytes} bytes");
        return bytes;
    }
}
