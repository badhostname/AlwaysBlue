// AlwaysBlue.Core: downloads for the Catalog's metadata (the winget index, the
// icon database, icons). Runs never use this: their downloads stay in the
// PowerShell stages. One HttpClient, honouring Proxy from alwaysblue.json.
using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using AlwaysBlue.Config;

namespace AlwaysBlue.Metadata;

public static class MetadataHttp
{
    /// <summary>An HttpClient for metadata: decompression on, a 60-second timeout, the configured proxy or the system one.</summary>
    public static HttpClient Create(ProxyConfig? proxy = null)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        };
        if (!string.IsNullOrWhiteSpace(proxy?.Url))
        {
            // NO_PROXY-style hosts ("*.corp.example", "intranet") become WebProxy's bypass patterns.
            var bypass = proxy.Bypass.Where(b => !string.IsNullOrWhiteSpace(b))
                .Select(b => "^" + Regex.Escape(b.Trim()).Replace(@"\*", ".*") + "$").ToArray();
            handler.Proxy = new WebProxy(proxy.Url.Trim(), true, bypass) { UseDefaultCredentials = true };
            handler.UseProxy = true;
        }
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("AlwaysBlue", "1.0"));
        return http;
    }
}

/// <summary>A file kept from a URL: where it is, whether this check downloaded it, and what went wrong (the old copy is still usable).</summary>
public sealed record CachedFile(string? Path, bool Downloaded, string? Error)
{
    public bool Available => Path is not null;
}

/// <summary>
/// Keeps one file from a URL on disk: checked again at most once per refresh interval, with the ETag and the file
/// date so an unchanged file is not downloaded again. Without network access the last copy is used. file:// URLs are
/// copied, for tests and mirrors on a share.
/// </summary>
public static class CachedDownload
{
    public static async Task<CachedFile> EnsureAsync(HttpClient http, string url, string path, TimeSpan refresh, bool force, CancellationToken ct)
    {
        var checkedFile = path + ".checked";
        var etagFile = path + ".etag";
        var urlFile = path + ".url";
        var exists = File.Exists(path);
        // A different URL (a mirror configured since) is a different file.
        if (exists && File.Exists(urlFile) && !string.Equals(File.ReadAllText(urlFile).Trim(), url, StringComparison.Ordinal))
            exists = false;
        if (exists && !force && File.Exists(checkedFile) && DateTime.UtcNow - File.GetLastWriteTimeUtc(checkedFile) < refresh)
            return new CachedFile(path, false, null);

        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        try
        {
            var uri = new Uri(url);
            if (uri.IsFile)
            {
                File.Copy(uri.LocalPath, tmp, true);
            }
            else
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                if (exists && File.Exists(etagFile) && EntityTagHeaderValue.TryParse(File.ReadAllText(etagFile).Trim(), out var etag))
                    request.Headers.IfNoneMatch.Add(etag);
                else if (exists)
                    request.Headers.IfModifiedSince = File.GetLastWriteTimeUtc(path);
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.NotModified && exists)
                {
                    Touch(checkedFile);
                    return new CachedFile(path, false, null);
                }
                response.EnsureSuccessStatusCode();
                await using (var target = File.Create(tmp))
                    await response.Content.CopyToAsync(target, ct).ConfigureAwait(false);
                if (response.Headers.ETag is { } newTag) File.WriteAllText(etagFile, newTag.ToString());
                else if (File.Exists(etagFile)) File.Delete(etagFile);
            }
            File.Move(tmp, path, true);
            File.WriteAllText(urlFile, url);
            Touch(checkedFile);
            return new CachedFile(path, true, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException or UriFormatException or UnauthorizedAccessException && !ct.IsCancellationRequested)
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { }
            // The old copy stays usable; the next check is after the interval, so an offline machine is not slowed down.
            if (exists) Touch(checkedFile);
            return new CachedFile(exists ? path : null, false, ex.Message);
        }
    }

    private static void Touch(string file)
    {
        File.WriteAllText(file, DateTime.UtcNow.ToString("O"));
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
    }
}
