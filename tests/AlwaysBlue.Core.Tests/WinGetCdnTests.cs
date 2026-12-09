using System.Security.Cryptography;
using System.Text;
using AlwaysBlue.Config;
using AlwaysBlue.Metadata;
using Xunit;

namespace AlwaysBlue.Tests;

/// <summary>
/// Descriptions from winget's CDN, offline: a folder laid out like cdn.winget.microsoft.com/cache (the index, then
/// packages/&lt;Id&gt;/&lt;hash8&gt;/versionData.mszyml and the merged manifest), with 7-Zip's real merged manifest.
/// </summary>
public sealed class WinGetCdnTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ab-cdn-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static string Manifest => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "WinGetCdn", "7zip.7zip.merged.yaml"));

    /// <summary>The CDN folder: returns the index's address and the hash its 7zip.7zip row carries.</summary>
    private (string IndexUrl, byte[] Hash) LayOut(string cdn, string manifest, string? manifestShaOverride = null)
    {
        var manifestBytes = Encoding.UTF8.GetBytes(manifest);
        var rel = "manifests/7/7zip/7zip/26.05/8249";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(cdn, rel))!);
        File.WriteAllBytes(Path.Combine(cdn, rel), manifestBytes);
        var sha = manifestShaOverride ?? Convert.ToHexString(SHA256.HashData(manifestBytes)).ToLowerInvariant();
        var versionData = $"sV: 1.0\nvD:\n- v: 26.05\n  rP: {rel}\n  s256H: {sha}\n- v: 26.04\n  rP: manifests/7/7zip/7zip/26.04/1a2b\n  s256H: 00\n";
        var packed = MsZip.Compress(Encoding.UTF8.GetBytes(versionData));
        var hash = SHA256.HashData(packed);
        var dir = Path.Combine(cdn, "packages", "7zip.7zip", Convert.ToHexString(hash)[..8].ToLowerInvariant());
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "versionData.mszyml"), packed);
        var msix = IndexFixture.Msix(cdn, new[] { new IndexFixture.Row("7zip.7zip", "7-Zip", "26.05", "7zip", Hash: hash) });
        return (new Uri(msix).AbsoluteUri, hash);
    }

    private MetadataService Service(string indexUrl, List<string> githubCalls)
        => new(new MetadataConfig { WinGetIndexUrl = indexUrl }, Path.Combine(_root, "meta"), Path.Combine(_root, "media"), Path.Combine(_root, "catalog"),
            MetadataHttp.Create(), (id, _, _) =>
            {
                githubCalls.Add(id);
                return Task.FromResult<WinGetPackageInfo?>(new WinGetPackageInfo(id, "26.05", "7-Zip", "from GitHub", "GitHub's description", null, null, null, null, null, null, null));
            });

    [Fact]
    public void MSZIP_round_trips_through_the_Windows_Compression_API()
    {
        var text = string.Concat(Enumerable.Repeat("vD:\n- v: 1.0\n  rP: manifests/a/b/1.0/abcd\n", 200));
        var packed = MsZip.Compress(Encoding.UTF8.GetBytes(text));
        Assert.True(packed.Length < text.Length / 4);
        Assert.Equal(text, Encoding.UTF8.GetString(MsZip.Decompress(packed)));
        Assert.Throws<InvalidDataException>(() => MsZip.Decompress(Encoding.UTF8.GetBytes("not packed at all")));
    }

    [Fact]
    public void The_merged_manifest_gives_the_default_locale_not_another_one()
    {
        var p = new WinGetPackage("7zip.7zip", "7-Zip", "7zip", "26.05", Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>());
        var info = WinGetCdn.ParseManifest(Manifest, p, "26.05");
        Assert.Equal("A file archiver with a high compression ratio.", info.Description);
        Assert.Equal("Igor Pavlov", info.Publisher);
        Assert.Equal("7-Zip", info.Name);
        Assert.Equal("https://7-zip.org/download.html", info.Homepage);
        Assert.Equal("LGPL-2.1", info.License);
        Assert.Equal("https://github.com/ip7z/7zip/releases/tag/26.05", info.ReleaseNotesUrl);
        Assert.StartsWith("https://cdn.winget.microsoft.com/icons/", info.IconUrl);
        Assert.Equal("649c3c8780a116e625ee8124338642c2088b5153b4280bdf7a42b544fecf0730", info.IconSha256);
        Assert.Equal("https://github.com/microsoft/winget-pkgs/tree/master/manifests/7/7zip/7zip/26.05", info.ManifestUrl);
    }

    [Fact]
    public void Folded_lines_and_escapes_read_as_one_text()
    {
        var p = new WinGetPackage("Google.Chrome", "Google Chrome", null, "1", Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>());
        var yaml = "Description: Chrome is the official web browser from Google, built to be fast, secure,\n  and customizable.\nCopyright: \"Copyright \\xA9 2026\"\nPackageName: 'It''s Chrome'\nPackageVersion: 1\n";
        var info = WinGetCdn.ParseManifest(yaml, p, "1");
        Assert.Equal("Chrome is the official web browser from Google, built to be fast, secure, and customizable.", info.Description);
        Assert.Equal("It's Chrome", info.Name);
        Assert.Null(info.IconUrl);
    }

    [Fact]
    public async Task A_description_comes_from_the_CDN_without_PowerShell_or_GitHub()
    {
        var (indexUrl, hash) = LayOut(Path.Combine(_root, "cdn"), Manifest);
        var calls = new List<string>();
        var svc = Service(indexUrl, calls);
        var index = await svc.Index.EnsureAsync();
        Assert.Equal(Convert.ToHexString(hash).ToLowerInvariant(), index!.Find("7zip.7zip")!.Hash);

        var m = await svc.GetAsync(new CatalogApp("WinGet", "7zip.7zip", "7-Zip"));
        Assert.Empty(calls);
        Assert.Equal("A file archiver with a high compression ratio.", m.Description);
        Assert.Equal(MetadataService.ManifestOrigin, m.IconOrigin);
        Assert.Null(m.Error);
    }

    [Fact]
    public async Task A_manifest_that_does_not_match_its_hash_is_not_used_and_GitHub_is_read_instead()
    {
        var (indexUrl, _) = LayOut(Path.Combine(_root, "cdn"), Manifest, manifestShaOverride: new string('0', 64));
        var calls = new List<string>();
        var m = await Service(indexUrl, calls).GetAsync(new CatalogApp("WinGet", "7zip.7zip", "7-Zip"));
        Assert.Equal(new[] { "7zip.7zip" }, calls);
        Assert.Equal("GitHub's description", m.Description);
    }

    [Fact]
    public void The_source_root_is_the_folder_of_the_index()
    {
        Assert.Equal("https://cdn.winget.microsoft.com/cache/", WinGetCdn.BaseFrom("https://cdn.winget.microsoft.com/cache/source2.msix"));
        Assert.Equal("https://mirror.corp.example/winget/", WinGetCdn.BaseFrom("https://mirror.corp.example/winget/source2.msix"));
        Assert.Null(WinGetCdn.BaseFrom("not a url"));
        var entries = WinGetCdn.ParseVersionData("sV: 1.0\nvD:\n- v: 2.0\n  rP: manifests/a/b/2.0/ab\n  s256H: AB\n- v: 1.0\n  rP: ../../etc/x\n");
        Assert.Equal(new[] { new WinGetCdn.VersionEntry("2.0", "manifests/a/b/2.0/ab", "ab") }, entries);
    }
}
