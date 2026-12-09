// AlwaysBlue.Core: app icons on disk, under <DataRoot>\CachedMedia\<source>\.
// One icon per app: <id>.icon with side files .uri (where it came from), .mime
// and .sha256 (of the file as downloaded). A cached icon is used while its
// source URL is unchanged and, when the manifest publishes a hash, while the
// hash still matches; anything else downloads it again. A failed URL is not
// tried again for five minutes. Only raster formats WPF can draw are kept.
using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace AlwaysBlue.Metadata;

public sealed class IconCache
{
    /// <summary>Icons larger than this are refused (an icon is a few kilobytes; a large file is a wrong URL).</summary>
    public const int MaxBytes = 4 * 1024 * 1024;

    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(5);

    private readonly HttpClient _http;
    private readonly Func<byte[], byte[]?>? _downsize;
    private readonly SemaphoreSlim _parallel = new(4, 4);
    private readonly ConcurrentDictionary<string, DateTime> _failed = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Task<string?>> _inFlight = new(StringComparer.Ordinal);

    /// <param name="root">The media cache folder (CachedMedia).</param>
    /// <param name="downsize">Makes a large image smaller (the GUI scales to 192 px); null keeps the file as downloaded. Returns null to keep it.</param>
    public IconCache(HttpClient http, string root, Func<byte[], byte[]?>? downsize = null)
    {
        _http = http; Root = root; _downsize = downsize;
    }

    public string Root { get; }

    /// <summary>The cached icon's path for an app, when there is one, without any network access.</summary>
    public string? Peek(string source, string id, string? url)
    {
        var file = FilePath(source, id);
        return url is not null && File.Exists(file) && SideText(file, ".uri") == url ? file : null;
    }

    /// <summary>The icon file for an app, downloading it when it is missing or its URL or hash changed. Null when it cannot be had.</summary>
    public Task<string?> GetAsync(string source, string id, string url, string? sha256, CancellationToken ct = default)
    {
        var file = FilePath(source, id);
        if (IsValid(file, url, sha256)) return Task.FromResult<string?>(file);
        if (_failed.TryGetValue(url, out var at) && DateTime.UtcNow - at < RetryAfter) return Task.FromResult<string?>(null);
        while (true)
        {
            if (_inFlight.TryGetValue(file, out var running)) return running;
            // The entry is stored before the fetch starts and removed before its result is given,
            // so a finished fetch never lingers to answer a later call for the same app.
            var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_inFlight.TryAdd(file, done.Task)) continue;
            _ = RunAsync(done, file, url, sha256, ct);
            return done.Task;
        }
    }

    private async Task RunAsync(TaskCompletionSource<string?> done, string file, string url, string? sha256, CancellationToken ct)
    {
        await Task.Yield();   // the caller (often the UI thread) gets its task back before any file or network work
        try
        {
            var result = await FetchAsync(file, url, sha256, ct).ConfigureAwait(false);
            _inFlight.TryRemove(new KeyValuePair<string, Task<string?>>(file, done.Task));
            done.SetResult(result);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _inFlight.TryRemove(new KeyValuePair<string, Task<string?>>(file, done.Task));
            done.SetCanceled(ct);
        }
        catch (Exception ex)
        {
            _inFlight.TryRemove(new KeyValuePair<string, Task<string?>>(file, done.Task));
            done.SetException(ex);
        }
    }

    private async Task<string?> FetchAsync(string file, string url, string? sha256, CancellationToken ct)
    {
        await _parallel.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsValid(file, url, sha256)) return file;
            byte[] bytes;
            var uri = new Uri(url);
            if (uri.IsFile) bytes = await File.ReadAllBytesAsync(uri.LocalPath, ct).ConfigureAwait(false);
            else
            {
                using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength > MaxBytes) throw new InvalidDataException($"{url} is larger than {MaxBytes / 1024 / 1024} MB");
                bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            }
            if (bytes.Length > MaxBytes) throw new InvalidDataException($"{url} is larger than {MaxBytes / 1024 / 1024} MB");
            var mime = Sniff(bytes) ?? throw new InvalidDataException($"{url} is not a PNG, JPEG, ICO, GIF, BMP or WebP image");
            var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            if (sha256 is not null && !string.Equals(hash, sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"{url} does not match the SHA-256 its manifest gives");

            var stored = bytes;
            if (_downsize is not null)
            {
                try { stored = _downsize(bytes) ?? bytes; }
                catch (Exception ex) when (ex is not OutOfMemoryException) { throw new InvalidDataException($"{url} could not be read as an image ({ex.Message})"); }
            }

            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var tmp = file + ".tmp";
            await File.WriteAllBytesAsync(tmp, stored, ct).ConfigureAwait(false);
            File.Move(tmp, file, true);
            File.WriteAllText(file + ".uri", url);
            File.WriteAllText(file + ".mime", stored == bytes ? mime : Sniff(stored) ?? mime);
            File.WriteAllText(file + ".sha256", hash);
            _failed.TryRemove(url, out _);
            return file;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or TaskCanceledException or UriFormatException or UnauthorizedAccessException && !ct.IsCancellationRequested)
        {
            _failed[url] = DateTime.UtcNow;
            LastError = $"{url}: {ex.Message}";
            return null;
        }
        finally
        {
            _parallel.Release();
        }
    }

    /// <summary>The last icon that could not be had, and why (for the log and the health check).</summary>
    public string? LastError { get; private set; }

    private static bool IsValid(string file, string url, string? sha256)
        => File.Exists(file)
           && SideText(file, ".uri") == url
           && (sha256 is null || string.Equals(SideText(file, ".sha256"), sha256, StringComparison.OrdinalIgnoreCase));

    private static string? SideText(string file, string extension)
    {
        try { return File.Exists(file + extension) ? File.ReadAllText(file + extension).Trim() : null; }
        catch (IOException) { return null; }
    }

    /// <summary>&lt;root&gt;\&lt;source&gt;\&lt;id&gt;.icon, with characters a file name cannot hold replaced.</summary>
    public string FilePath(string source, string id) => FilePathUnder(Root, source, id);

    /// <summary>The same path for a cache rooted at <paramref name="root"/>, for code that has no HttpClient (a run reading what the Catalog cached).</summary>
    public static string FilePathUnder(string root, string source, string id)
        => Path.Combine(root, Safe(source), Safe(id) + ".icon");

    /// <summary>The image type of a cached icon, from its side file or its first bytes; null when there is no such icon.</summary>
    public static string? MimeOf(string file)
    {
        if (!File.Exists(file)) return null;
        var side = SideText(file, ".mime");
        if (!string.IsNullOrWhiteSpace(side)) return side;
        try
        {
            var head = new byte[16];
            using var s = File.OpenRead(file);
            var n = s.Read(head, 0, head.Length);
            return Sniff(head.AsSpan(0, n));
        }
        catch (IOException) { return null; }
    }

    internal static string Safe(string s)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = s.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        var name = new string(chars);
        return name.Length == 0 ? "_" : name;
    }

    /// <summary>The image type from the file's first bytes, or null for anything else (SVG, HTML error pages).</summary>
    public static string? Sniff(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return "image/png";
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "image/jpeg";
        if (b.Length >= 4 && b[0] == 0 && b[1] == 0 && b[2] == 1 && b[3] == 0) return "image/x-icon";
        if (b.Length >= 4 && b[0] == (byte)'G' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'8') return "image/gif";
        if (b.Length >= 2 && b[0] == (byte)'B' && b[1] == (byte)'M') return "image/bmp";
        if (b.Length >= 12 && b[0] == (byte)'R' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'F'
            && b[8] == (byte)'W' && b[9] == (byte)'E' && b[10] == (byte)'B' && b[11] == (byte)'P') return "image/webp";
        return null;
    }
}
