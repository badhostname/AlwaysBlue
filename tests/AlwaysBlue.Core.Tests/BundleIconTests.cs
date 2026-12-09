// The icon a run gives the bundle (BundleIcon.Resolve): a file the technician chose under the catalog first, else what
// the Catalog cached for the app when it is a PNG or JPEG; never a download.
using System.Text.Json;
using AlwaysBlue.Catalog;
using AlwaysBlue.Config;
using AlwaysBlue.Metadata;
using Xunit;

namespace AlwaysBlue.Core.Tests;

public sealed class BundleIconTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ab-icon-" + Guid.NewGuid().ToString("N"));
    private readonly AlwaysBlueConfig _cfg;
    private static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3 };

    public BundleIconTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "catalog"));
        var cfgPath = Path.Combine(_root, "alwaysblue.json");
        File.WriteAllText(cfgPath, JsonSerializer.Serialize(new { Paths = new { DataRoot = _root, CatalogPath = Path.Combine(_root, "catalog"), EvergreenAppsPath = Path.Combine(_root, "evergreen") } }));
        _cfg = AlwaysBlueConfig.Load(cfgPath);
    }

    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch (IOException) { } }

    private static CatalogEntry Entry() => new() { Name = "AWSWickr", Source = new SourceSpec { Provider = ProviderKind.AlwaysBlue, App = "AWSWickr" } };

    [Fact]
    public void Nothing_without_a_chosen_file_or_a_cached_icon()
    {
        Assert.Null(BundleIcon.Resolve(_cfg, Entry()));
    }

    [Fact]
    public void A_file_the_technician_chose_under_the_catalog_wins_and_counts_as_chosen()
    {
        var media = Directory.CreateDirectory(Path.Combine(_root, "catalog", "_media")).FullName;
        var file = Path.Combine(media, "alwaysblue-awswickr.png");
        File.WriteAllBytes(file, Png);
        new DetailsStore(_cfg.Paths.ResolvedCatalogPath).Set("AlwaysBlue", "AWSWickr", new AppDetails(null, null, null, "_media/alwaysblue-awswickr.png", null, null));

        var icon = BundleIcon.Resolve(_cfg, Entry());
        Assert.NotNull(icon);
        Assert.True(icon.Chosen);
        Assert.Equal(file, icon.Path);
        Assert.Contains("_media/alwaysblue-awswickr.png", icon.Origin);

        // A file that is named but gone: nothing (the bundle keeps its template's icon).
        File.Delete(file);
        Assert.Null(BundleIcon.Resolve(_cfg, Entry()));
    }

    [Fact]
    public void The_catalogs_cached_icon_is_used_when_it_is_png_or_jpeg_and_is_chosen_only_when_a_key_or_address_was_picked()
    {
        var cached = IconCache.FilePathUnder(_cfg.Paths.MediaCachePath, "AlwaysBlue", "AWSWickr");
        Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
        File.WriteAllBytes(cached, Png);
        File.WriteAllText(cached + ".mime", "image/png");

        var icon = BundleIcon.Resolve(_cfg, Entry());
        Assert.NotNull(icon);
        Assert.False(icon.Chosen);
        Assert.Equal(cached, icon.Path);

        // The technician picked an icon-list key: the cache holds its download, and it replaces the template's icon.
        var store = new DetailsStore(_cfg.Paths.ResolvedCatalogPath);
        store.Set("AlwaysBlue", "AWSWickr", new AppDetails(null, null, null, null, "wickr", null));
        Assert.True(BundleIcon.Resolve(_cfg, Entry())!.Chosen);

        // Intune takes PNG and JPEG only: an .ico in the cache is left out.
        File.WriteAllText(cached + ".mime", "image/x-icon");
        Assert.Null(BundleIcon.Resolve(_cfg, Entry()));
        File.WriteAllText(cached + ".mime", "image/jpeg");
        Assert.NotNull(BundleIcon.Resolve(_cfg, Entry()));

        // Metadata off: the Catalog caches nothing, so only a chosen file counts.
        _cfg.Metadata.Enabled = false;
        Assert.Null(BundleIcon.Resolve(_cfg, Entry()));
    }
}
