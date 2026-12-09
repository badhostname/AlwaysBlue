// The download and the state are two sources of truth: before Acquire fetches anything, the file on disk is checked
// against the state, and whichever side survived repairs the other.
using System.Text.Json;
using AlwaysBlue.Catalog;
using AlwaysBlue.Logging;
using AlwaysBlue.Pipeline;
using AlwaysBlue.State;
using Xunit;

namespace AlwaysBlue.Tests;

public sealed class DownloadRecordTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ab-dl-" + Guid.NewGuid().ToString("N"));
    private readonly string _quarantine;
    private readonly MemoryLog _log = new();

    public DownloadRecordTests()
    {
        Directory.CreateDirectory(_root);
        _quarantine = Path.Combine(_root, "quarantine");
    }

    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch (IOException) { } }

    private string Installer(string content = "installer bytes")
    {
        var path = Path.Combine(_root, "setup.msi");
        File.WriteAllText(path, content);
        return path;
    }

    private static string Hash(string path) => DownloadChecker.Sha256Async(path, CancellationToken.None).GetAwaiter().GetResult();

    private static void WriteRecord(string installer, string sha256, DateTimeOffset verified)
        => File.WriteAllText(DownloadRecord.PathFor(installer), JsonSerializer.Serialize(new
        {
            App = "App", Version = "1.0", DotVersion = "1.0", Source = "WinGet", SourceApp = "X.Y", Uri = "https://x/setup.msi", Filename = "setup.msi",
            Sha256 = sha256, Size = 15, Signer = "CN=Vendor", SignerThumbprint = "ABC", ProductCode = "{GUID}", VerifiedUtc = verified, RunId = "r1", Host = "PKG01",
        }));

    private Task<DownloadCheck> Check(VersionState vs, string expected, bool allDone = true)
        => DownloadChecker.CheckAsync(vs, expected, _quarantine, allDone, _log, "App", CancellationToken.None);

    [Fact]
    public async Task File_and_state_agree_the_file_is_kept()
    {
        var file = Installer();
        var vs = new VersionState { Version = "1.0", DownloadPath = file, Sha256 = Hash(file).ToUpperInvariant() };
        var c = await Check(vs, file);
        Assert.Equal(("Reused", file), (c.How, c.Existing));
        Assert.Equal(Hash(file), c.RecordedSha256);
        Assert.Equal("Reverified", (await Check(vs, file, allDone: false)).How);
    }

    [Fact]
    public async Task A_missing_file_is_fetched_again_against_the_recorded_hash()
    {
        var vs = new VersionState { Version = "1.0", DownloadPath = Path.Combine(_root, "setup.msi"), Sha256 = "abc" };
        var c = await Check(vs, vs.DownloadPath);
        Assert.Equal(("Repaired", null, "abc"), (c.How, c.Existing, c.RecordedSha256));
        Assert.Contains("is gone", c.Note);
        Assert.Contains(_log.Entries, l => l.Level == LogLevel.Warn && l.Message.Contains("fetching it again"));
    }

    [Fact]
    public async Task A_version_never_acquired_is_a_first_download_even_with_the_feeds_hash_in_the_state()
    {
        // Discover copies the feed's hash into the state before anything was downloaded: no download path yet,
        // so this is a plain first download, not "the verified download is gone" (seen on Zoom.Zoom, 2026-11-10).
        var vs = new VersionState { Version = "7.2.51704", Sha256 = "abc" };
        var c = await Check(vs, Path.Combine(_root, "ZoomInstallerFull.msi"));
        Assert.Equal(("Downloaded", null, null), (c.How, c.Existing, c.RecordedSha256));
        Assert.DoesNotContain(_log.Entries, l => l.Message.Contains("is gone"));
    }

    [Fact]
    public async Task A_changed_file_is_quarantined_with_its_record_and_fetched_again()
    {
        var file = Installer("tampered bytes");
        WriteRecord(file, "orig", DateTimeOffset.UtcNow);
        var vs = new VersionState { Version = "1.0", DownloadPath = file, Sha256 = "0123456789abcdef" };
        var c = await Check(vs, file);
        Assert.Equal(("Repaired", null, "0123456789abcdef"), (c.How, c.Existing, c.RecordedSha256));
        Assert.False(File.Exists(file));
        Assert.True(File.Exists(Path.Combine(_quarantine, "setup.msi")));
        Assert.True(File.Exists(DownloadRecord.PathFor(Path.Combine(_quarantine, "setup.msi"))));
        Assert.Contains("no longer matches", c.Note);
    }

    [Fact]
    public async Task A_lost_state_is_rebuilt_from_the_record_beside_the_file()
    {
        var file = Installer();
        var verified = new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.Zero);
        WriteRecord(file, Hash(file), verified);
        // The state knows nothing: a fresh version record from a fresh Discover.
        var vs = new VersionState { Version = "1.0", DiscoveredUtc = DateTimeOffset.UtcNow };
        var c = await Check(vs, file);
        Assert.Equal(("Rebuilt", file), (c.How, c.Existing));
        Assert.Equal(Hash(file), vs.Sha256);
        Assert.Equal(("CN=Vendor", "ABC", "{GUID}", 15L, "https://x/setup.msi"), (vs.Signer, vs.SignerThumbprint, vs.ProductCode, vs.Size, vs.Uri));
        Assert.Equal(verified, vs.DiscoveredUtc);
        Assert.NotNull(c.Record);
    }

    [Fact]
    public async Task A_file_whose_record_disagrees_or_has_none_is_downloaded_plainly()
    {
        var file = Installer();
        var vs = new VersionState { Version = "1.0" };
        Assert.Equal(("Downloaded", null, null), (await Check(vs, file)) is var c1 ? (c1.How, c1.Existing, c1.RecordedSha256) : default);
        WriteRecord(file, "not the hash", DateTimeOffset.UtcNow);
        var c2 = await Check(vs, file);
        Assert.Equal("Downloaded", c2.How);
        Assert.Null(c2.Existing);
        Assert.Contains("does not match the file", c2.Note);
        Assert.Null(vs.Sha256);
    }

    [Fact]
    public async Task A_file_at_the_expected_path_counts_when_the_state_names_none()
    {
        var file = Installer();
        var vs = new VersionState { Version = "1.0", Sha256 = Hash(file) };
        var c = await Check(vs, file);
        Assert.Equal(("Reused", file), (c.How, c.Existing));
    }

    [Fact]
    public void A_current_version_whose_download_is_gone_is_unfinished_at_acquire()
    {
        var e = new CatalogEntry { Name = "App", Source = new SourceSpec { App = "App" }, Packaging = new PackagingSpec { Enabled = false } };
        var vs = new VersionState { Version = "1.0", DownloadPath = Path.Combine(_root, "gone.msi") };
        vs.Stages[StageNames.Acquire] = new StageRecord { Status = StageStatus.Succeeded };
        Assert.True(DiscoverStage.DownloadGone(e, vs));
        Assert.Equal(StageNames.Acquire, DiscoverStage.UnfinishedStage(e, vs, new Config.AlwaysBlueConfig()));
        vs.DownloadPath = Installer();
        Assert.False(DiscoverStage.DownloadGone(e, vs));
        Assert.Null(DiscoverStage.UnfinishedStage(e, vs, new Config.AlwaysBlueConfig()));
    }

    [Fact]
    public void The_previous_bundle_is_found_from_the_markers_when_the_state_names_none()
    {
        var bundles = Path.Combine(_root, "Bundles", "App");
        void Bundle(string folder, string version, string prepared)
        {
            var script = Directory.CreateDirectory(Path.Combine(bundles, folder, "Script")).FullName;
            File.WriteAllText(Path.Combine(script, "Config.json"), "{}");
            File.WriteAllText(Path.Combine(script, "AlwaysBlue.json"), JsonSerializer.Serialize(new { App = "App", Version = version, PreparedUtc = prepared }));
        }
        Bundle("1_0", "1.0", "2026-09-01T00:00:00Z");
        Bundle("1_1", "1.1", "2026-10-01T00:00:00Z");
        Bundle("1_2", "1.2", "2026-11-01T00:00:00Z");
        var state = new AppState { Name = "App" };
        Assert.Equal(Path.Combine(bundles, "1_1"), PrepareStage.FindPreviousBundle(state, "1.2", bundles));
        Assert.Equal(Path.Combine(bundles, "1_2"), PrepareStage.FindPreviousBundle(state, "1.3", bundles));
        // The state's own answer wins when it has one.
        state.GetOrAddVersion("1.0").BundlePath = Path.Combine(bundles, "1_0");
        Assert.Equal(Path.Combine(bundles, "1_0"), PrepareStage.FindPreviousBundle(state, "1.3", bundles));
        Assert.Null(PrepareStage.FindPreviousBundle(new AppState { Name = "App" }, "1.3", Path.Combine(_root, "nope")));
    }

    [Fact]
    public void Verifications_keep_the_newest_fifty()
    {
        var vs = new VersionState { Version = "1.0" };
        for (var i = 0; i < 60; i++) vs.AddVerification(new VerificationRecord { Sha256 = i.ToString(), How = "Reverified" });
        Assert.Equal(VersionState.MaxVerifications, vs.Verifications.Count);
        Assert.Equal("10", vs.Verifications[0].Sha256);
        Assert.Equal("59", vs.Verifications[^1].Sha256);
    }
}
