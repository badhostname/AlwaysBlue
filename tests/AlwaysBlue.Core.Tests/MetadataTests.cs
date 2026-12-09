using System.IO.Compression;
using AlwaysBlue.Catalog;
using AlwaysBlue.Config;
using AlwaysBlue.Metadata;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AlwaysBlue.Tests;

/// <summary>Builds small winget indexes (the V2 schema winget publishes in source2.msix) for the tests.</summary>
internal static class IndexFixture
{
    public sealed record Row(string Id, string Name, string Latest, string? Moniker = null, string[]? Publishers = null, string[]? NormNames = null, string[]? Tags = null, byte[]? Hash = null);

    public static readonly Row[] Default =
    {
        new("Google.Chrome", "Google Chrome", "156.0.8078.48", "chrome", new[] { "google" }, new[] { "googlechrome" }, new[] { "browser" }),
        new("Google.Chrome.Beta", "Google Chrome Beta", "157.0.1", null, new[] { "google" }, new[] { "googlechromebeta" }),
        new("Google.Chrome.EXE", "Google Chrome", "156.0.8078.48", null, new[] { "google" }, new[] { "googlechrome" }),
        new("7zip.7zip", "7-Zip", "26.05", "7zip", new[] { "igorpavlov" }, new[] { "7zip", "7zip(X64)" }, new[] { "zip", "archiver" }),
        new("Mozilla.Thunderbird", "Mozilla Thunderbird", "140.1", "thunderbird", new[] { "mozilla" }, new[] { "mozillathunderbird" }),
        new("Mozilla.Thunderbird.de", "Mozilla Thunderbird", "140.1", null, new[] { "mozilla" }, new[] { "mozillathunderbird" }),
        new("zyedidia.micro", "micro", "2.0.14", "micro", new[] { "zyedidia" }, new[] { "micro" }),
        new("Microsoft.PowerToys", "PowerToys", "0.95.1", "powertoys", new[] { "microsoft" }, new[] { "microsoftpowertoys" }),
        new("KDE.KDiff3", "KDiff3", "1.12.3", null, new[] { "kde" }, new[] { "kdiff3" }),
        new("JoachimEibl.KDiff3", "KDiff3", "0.9.98", null, new[] { "joachimeibl" }, new[] { "kdiff3" }),
        new("EclipseAdoptium.Temurin.17.JDK", "Eclipse Temurin JDK with Hotspot 17", "17.0.17.10", null, new[] { "eclipseadoptium" }),
        new("EclipseAdoptium.Temurin.21.JDK", "Eclipse Temurin JDK with Hotspot 21", "21.0.9.10", null, new[] { "eclipseadoptium" }),
    };

    /// <summary>A V2 index.db with these packages.</summary>
    public static string Database(string folder, IEnumerable<Row>? rows = null, string major = "2")
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "index-" + Guid.NewGuid().ToString("N") + ".db");
        using (var c = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            c.Open();
            Exec(c, "CREATE TABLE metadata(name TEXT PRIMARY KEY NOT NULL, value TEXT NOT NULL)");
            Exec(c, "CREATE TABLE packages(rowid INTEGER PRIMARY KEY, id TEXT NOT NULL, name TEXT NOT NULL, moniker TEXT, latest_version TEXT NOT NULL, arp_min_version TEXT, arp_max_version TEXT, hash BLOB)");
            Exec(c, "CREATE TABLE tags2(rowid INTEGER PRIMARY KEY, tag TEXT NOT NULL)");
            Exec(c, "CREATE TABLE tags2_map(tag INT64 NOT NULL, package INT64 NOT NULL, PRIMARY KEY(tag, package))");
            Exec(c, "CREATE TABLE norm_names2(norm_name TEXT NOT NULL, package INT64 NOT NULL, PRIMARY KEY(norm_name, package))");
            Exec(c, "CREATE TABLE norm_publishers2(norm_publisher TEXT NOT NULL, package INT64 NOT NULL, PRIMARY KEY(norm_publisher, package))");
            Exec(c, $"INSERT INTO metadata VALUES('majorVersion', '{major}'), ('lastwritetime', '1793128799')");
            var tagIds = new Dictionary<string, long>();
            long row = 0;
            foreach (var r in rows ?? Default)
            {
                row++;
                Exec(c, "INSERT INTO packages(rowid, id, name, moniker, latest_version, hash) VALUES($r, $id, $n, $m, $v, $h)",
                    ("$r", row), ("$id", r.Id), ("$n", r.Name), ("$m", (object?)r.Moniker ?? DBNull.Value), ("$v", r.Latest), ("$h", (object?)r.Hash ?? DBNull.Value));
                foreach (var p in r.Publishers ?? Array.Empty<string>()) Exec(c, "INSERT INTO norm_publishers2 VALUES($p, $r)", ("$p", p), ("$r", row));
                foreach (var n in r.NormNames ?? Array.Empty<string>()) Exec(c, "INSERT INTO norm_names2 VALUES($n, $r)", ("$n", n), ("$r", row));
                foreach (var t in r.Tags ?? Array.Empty<string>())
                {
                    if (!tagIds.TryGetValue(t, out var tid)) { tid = tagIds.Count + 1; tagIds[t] = tid; Exec(c, "INSERT INTO tags2 VALUES($i, $t)", ("$i", tid), ("$t", t)); }
                    Exec(c, "INSERT INTO tags2_map VALUES($t, $r)", ("$t", tid), ("$r", row));
                }
            }
        }
        return path;
    }

    /// <summary>A source2.msix-shaped zip holding Public/index.db.</summary>
    public static string Msix(string folder, IEnumerable<Row>? rows = null)
    {
        var db = Database(folder, rows);
        var msix = Path.Combine(folder, "source2-" + Guid.NewGuid().ToString("N") + ".msix");
        using (var zip = ZipFile.Open(msix, ZipArchiveMode.Create))
            zip.CreateEntryFromFile(db, "Public/index.db");
        return msix;
    }

    private static void Exec(SqliteConnection c, string sql, params (string Name, object Value)[] args)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
        cmd.ExecuteNonQuery();
    }
}

public sealed class MetadataTests : IDisposable
{
    /// <summary>A 1x1 PNG.</summary>
    internal static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ab-metadata-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private WinGetIndex Index(IEnumerable<IndexFixture.Row>? rows = null) => WinGetIndex.Load(IndexFixture.Database(_root, rows));

    // ---------------- winget index ----------------

    [Fact]
    public void The_index_reads_packages_with_their_publishers_names_and_tags_and_finds_ids_ignoring_case()
    {
        var index = Index();
        Assert.Equal(IndexFixture.Default.Length, index.Packages.Count);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1793128799), index.BuiltUtc);
        var zip = index.Find("7ZIP.7zip")!;
        Assert.Equal("7zip.7zip", zip.Id);
        Assert.Equal("26.05", zip.LatestVersion);
        Assert.Equal("7zip", zip.Moniker);
        Assert.Contains("igorpavlov", zip.Publishers);
        Assert.Contains("7zip(X64)", zip.NormalizedNames);
        Assert.Contains("archiver", zip.Tags);
        Assert.Equal("manifests/7/7zip/7zip", zip.ManifestPath);
        Assert.Equal("https://github.com/microsoft/winget-pkgs/tree/master/manifests/g/Google/Chrome", index.Find("Google.Chrome")!.ManifestUrl);
        Assert.Null(index.Find("Nope.Nope"));
        Assert.Null(index.Find(null));
    }

    [Fact]
    public void Search_puts_the_exact_id_moniker_and_name_first_and_needs_every_word()
    {
        var index = Index();
        Assert.Equal("Google.Chrome", index.Search("chrome")[0].Id);
        Assert.Equal("7zip.7zip", index.Search("7-zip")[0].Id);
        Assert.Equal(new[] { "Google.Chrome.Beta" }, index.Search("chrome beta").Select(p => p.Id));
        Assert.Equal("7zip.7zip", index.Search("archiver")[0].Id); // a tag
        Assert.Empty(index.Search("  "));
        Assert.Equal(2, index.Search("google", 2).Count);
    }

    [Fact]
    public void An_index_of_another_schema_is_refused()
    {
        var path = IndexFixture.Database(_root, major: "1");
        var ex = Assert.Throws<InvalidDataException>(() => WinGetIndex.Load(path));
        Assert.Contains("schema 1", ex.Message);
    }

    [Fact]
    public async Task The_index_store_downloads_once_extracts_and_keeps_the_last_copy_when_the_source_is_gone()
    {
        var msix = IndexFixture.Msix(Path.Combine(_root, "src"));
        using var http = MetadataHttp.Create();
        var store = new WinGetIndexStore(http, new Uri(msix).AbsoluteUri, Path.Combine(_root, "cache"), TimeSpan.FromHours(24));
        var first = await store.EnsureAsync();
        Assert.NotNull(first);
        Assert.True(File.Exists(store.DatabasePath));
        Assert.Same(first, await store.EnsureAsync());

        File.Delete(msix);
        var offline = await store.EnsureAsync(force: true);
        Assert.Same(first, offline);
        Assert.NotNull(store.LastError);
    }

    // ---------------- cached downloads ----------------

    [Fact]
    public async Task A_cached_download_is_checked_again_only_after_the_interval_or_when_the_url_changes()
    {
        var a = Path.Combine(_root, "a.json"); File.WriteAllText(Path.Combine(Directory.CreateDirectory(_root).FullName, "a.json"), "one");
        var b = Path.Combine(_root, "b.json"); File.WriteAllText(b, "two");
        var target = Path.Combine(_root, "cache", "file.json");
        using var http = MetadataHttp.Create();

        var r1 = await CachedDownload.EnsureAsync(http, new Uri(a).AbsoluteUri, target, TimeSpan.FromHours(1), false, default);
        Assert.True(r1.Downloaded);
        File.WriteAllText(a, "one, edited");
        var r2 = await CachedDownload.EnsureAsync(http, new Uri(a).AbsoluteUri, target, TimeSpan.FromHours(1), false, default);
        Assert.False(r2.Downloaded);
        Assert.Equal("one", File.ReadAllText(target));

        var r3 = await CachedDownload.EnsureAsync(http, new Uri(b).AbsoluteUri, target, TimeSpan.FromHours(1), false, default);
        Assert.True(r3.Downloaded);
        Assert.Equal("two", File.ReadAllText(target));

        var missing = await CachedDownload.EnsureAsync(http, new Uri(Path.Combine(_root, "gone.json")).AbsoluteUri, Path.Combine(_root, "cache", "none.json"), TimeSpan.FromHours(1), false, default);
        Assert.False(missing.Available);
        Assert.NotNull(missing.Error);
    }

    // ---------------- crosswalk ----------------

    [Fact]
    public void The_suggester_finds_the_main_package_over_its_variants_and_locales()
    {
        var s = new CrosswalkSuggester(Index());
        var chrome = s.Suggest("GoogleChrome", "Google Chrome Enterprise");
        Assert.Equal("Google.Chrome", CrosswalkSuggester.Clear(chrome)!.Package.Id);
        Assert.Equal(100, chrome[0].Score);

        Assert.Equal("7zip.7zip", CrosswalkSuggester.Clear(s.Suggest("7zip", "7-Zip"))!.Package.Id);
        Assert.Equal("Mozilla.Thunderbird", CrosswalkSuggester.Clear(s.Suggest("MozillaThunderbird", "Mozilla Thunderbird"))!.Package.Id);
        Assert.Equal("Microsoft.PowerToys", CrosswalkSuggester.Clear(s.Suggest("MicrosoftPowerToys", "Microsoft PowerToys"))!.Package.Id);
        // "micro" is not a prefix match for every Microsoft app.
        Assert.DoesNotContain(s.Suggest("MicrosoftPowerToys", "Microsoft PowerToys"), x => x.Package.Id == "zyedidia.micro");
    }

    [Fact]
    public void Two_equally_good_packages_are_offered_but_neither_is_used_until_confirmed()
    {
        var s = new CrosswalkSuggester(Index());
        var kdiff = s.Suggest("KDiff3", "KDiff3");
        Assert.Equal(2, kdiff.Count(x => x.Score >= CrosswalkSuggester.ClearScore));
        Assert.Null(CrosswalkSuggester.Clear(kdiff));

        // Shared words with matching digits: offered below the clear score.
        var temurin = s.Suggest("AdoptiumTemurin17", "Adoptium Temurin 17");
        Assert.Equal("EclipseAdoptium.Temurin.17.JDK", temurin[0].Package.Id);
        Assert.True(temurin[0].Score < CrosswalkSuggester.ClearScore);
        Assert.Null(CrosswalkSuggester.Clear(temurin));
    }

    [Fact]
    public void A_confirmed_answer_wins_over_suggestions_and_none_is_an_answer_too()
    {
        var s = new CrosswalkSuggester(Index());
        var none = new Dictionary<string, CrosswalkEntry>(StringComparer.OrdinalIgnoreCase);
        Assert.Equal(CrosswalkState.Suggested, s.Match("Evergreen", "GoogleChrome", "Google Chrome", none).State);
        Assert.Equal(CrosswalkState.Unknown, s.Match("Evergreen", "KDiff3", "KDiff3", none).State);
        Assert.Equal(CrosswalkState.Self, s.Match("WinGet", "7zip.7zip", null, none).State);

        var confirmed = new Dictionary<string, CrosswalkEntry>(StringComparer.OrdinalIgnoreCase)
        {
            ["Evergreen/KDiff3"] = new("KDE.KDiff3", DateTimeOffset.UtcNow),
            ["Evergreen/GoogleChrome"] = new(null, DateTimeOffset.UtcNow),
        };
        var kdiff = s.Match("Evergreen", "KDiff3", "KDiff3", confirmed);
        Assert.Equal(CrosswalkState.Confirmed, kdiff.State);
        Assert.Equal("KDE.KDiff3", kdiff.WinGetId);
        var chrome = s.Match("Evergreen", "GoogleChrome", "Google Chrome", confirmed);
        Assert.Equal(CrosswalkState.ConfirmedNone, chrome.State);
        Assert.Null(chrome.WinGetId);
        Assert.NotEmpty(chrome.Suggestions);
    }

    [Fact]
    public void The_crosswalk_file_keeps_other_answers_sorts_its_keys_and_is_not_read_as_a_policy()
    {
        var catalog = Directory.CreateDirectory(Path.Combine(_root, "catalog")).FullName;
        var store = new CrosswalkStore(catalog);
        Assert.Empty(store.Read());
        store.Confirm("Evergreen", "NotepadPlusPlus", "Notepad++.Notepad++");
        store.Confirm("Evergreen", "GoogleChrome", "Google.Chrome");
        store.Confirm("AlwaysBlue", "AlwaysBlueSample", null);

        var read = store.Read();
        Assert.Equal("Google.Chrome", read["evergreen/googlechrome"].WinGet);
        Assert.Null(read["AlwaysBlue/AlwaysBlueSample"].WinGet);
        Assert.NotNull(read["AlwaysBlue/AlwaysBlueSample"].Confirmed);

        var text = File.ReadAllText(store.Path);
        Assert.DoesNotContain("\r", text);
        Assert.True(text.IndexOf("AlwaysBlue/AlwaysBlueSample", StringComparison.Ordinal) < text.IndexOf("Evergreen/GoogleChrome", StringComparison.Ordinal));
        Assert.True(text.IndexOf("Evergreen/GoogleChrome", StringComparison.Ordinal) < text.IndexOf("Evergreen/NotepadPlusPlus", StringComparison.Ordinal));

        store.Confirm("Evergreen", "googlechrome", "Google.Chrome.EXE");
        store.Forget("Evergreen", "NotepadPlusPlus");
        read = store.Read();
        Assert.Equal(2, read.Count);
        Assert.Equal("Google.Chrome.EXE", read["Evergreen/GoogleChrome"].WinGet);

        Assert.Equal("_crosswalk.json", Path.GetFileName(store.Path));
        Assert.Empty(new CatalogStore(catalog).ReadAll());
    }

    // ---------------- icon database ----------------

    [Fact]
    public void The_icon_database_is_read_by_UniGetUI_keys()
    {
        Assert.Equal(new[] { "Winget.Google.Chrome", "Google.Chrome", "chrome" }, IconDatabase.WinGetKeys("Google.Chrome"));
        Assert.Equal("notepad++", IconDatabase.WinGetKeys("Notepad++.Notepad++").Last());
        Assert.Equal("acrobat-reader-64-bit", IconDatabase.WinGetKeys("Adobe.Acrobat.Reader.64-bit").Last());
        Assert.Equal(new[] { "googlechrome", "google-chrome-enterprise" }, IconDatabase.AppKeys("GoogleChrome", "Google Chrome Enterprise"));

        var path = Path.Combine(Directory.CreateDirectory(_root).FullName, "db.json");
        File.WriteAllText(path, """
            { "package_count": { "total": 3 },
              "icons_and_screenshots": {
                "chrome": { "icon": "https://icons.example/chrome.png", "images": [] },
                "empty": { "icon": "", "images": [] },
                "notaurl": { "icon": "javascript:alert(1)", "images": [] } } }
            """);
        var db = IconDatabase.Load(path);
        Assert.Equal(1, db.Count);
        var hit = db.FindFirst(IconDatabase.WinGetKeys("Google.Chrome"))!.Value;
        Assert.Equal(("https://icons.example/chrome.png", "chrome"), (hit.Url, hit.Key));
        Assert.Null(db.FindFirst(new[] { "empty", "notaurl" }));

        // A file URL is kept only from a list the administrator keeps locally.
        File.WriteAllText(path, """{ "icons_and_screenshots": { "share": { "icon": "file://fileserver/icons/app.png" } } }""");
        Assert.Null(IconDatabase.Load(path).Find("share"));
        Assert.Equal("file://fileserver/icons/app.png", IconDatabase.Load(path, allowFileUrls: true).Find("share"));
    }

    // ---------------- icon cache ----------------

    [Fact]
    public async Task The_icon_cache_keeps_an_icon_until_its_url_or_hash_changes()
    {
        var src = Directory.CreateDirectory(Path.Combine(_root, "src")).FullName;
        var a = Path.Combine(src, "a.png"); File.WriteAllBytes(a, Png);
        using var http = MetadataHttp.Create();
        var cache = new IconCache(http, Path.Combine(_root, "media"));

        var path = await cache.GetAsync("Evergreen", "GoogleChrome", new Uri(a).AbsoluteUri, null);
        Assert.NotNull(path);
        Assert.Equal(Png, File.ReadAllBytes(path!));
        Assert.Equal("image/png", File.ReadAllText(path + ".mime"));
        Assert.Equal(new Uri(a).AbsoluteUri, File.ReadAllText(path + ".uri"));
        Assert.Equal(path, cache.Peek("Evergreen", "GoogleChrome", new Uri(a).AbsoluteUri));

        // Same URL: the cached file is used, the source is not read again.
        File.Delete(a);
        Assert.Equal(path, await cache.GetAsync("Evergreen", "GoogleChrome", new Uri(a).AbsoluteUri, null));

        // A new URL is fetched; a wrong hash is refused and not retried for five minutes.
        var b = Path.Combine(src, "b.png"); File.WriteAllBytes(b, Png);
        Assert.Null(await cache.GetAsync("Evergreen", "GoogleChrome", new Uri(b).AbsoluteUri, new string('0', 64)));
        Assert.Contains("SHA-256", cache.LastError);
        var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Png)).ToLowerInvariant();
        Assert.Null(await cache.GetAsync("Evergreen", "GoogleChrome", new Uri(b).AbsoluteUri, sha));
        var c = Path.Combine(src, "c.png"); File.WriteAllBytes(c, Png);
        Assert.NotNull(await cache.GetAsync("Evergreen", "GoogleChrome", new Uri(c).AbsoluteUri, sha));
        Assert.Null(cache.Peek("Evergreen", "GoogleChrome", new Uri(a).AbsoluteUri));
    }

    [Fact]
    public async Task A_finished_icon_fetch_never_answers_the_next_call_for_the_same_app()
    {
        // The in-flight entry used to be stored after the fetch started; a fetch that finished first
        // left it behind, and the next call for the app got the old (failed) answer.
        var src = Directory.CreateDirectory(Path.Combine(_root, "race")).FullName;
        var png = Path.Combine(src, "i.png"); File.WriteAllBytes(png, Png);
        using var http = MetadataHttp.Create();
        var cache = new IconCache(http, Path.Combine(_root, "race-media"));
        for (var i = 0; i < 100; i++)
        {
            var svg = Path.Combine(src, $"i{i}.svg"); File.WriteAllText(svg, "<svg xmlns='http://www.w3.org/2000/svg'/>");
            Assert.Null(await cache.GetAsync("WinGet", $"App{i}", new Uri(svg).AbsoluteUri, null));
            Assert.NotNull(await cache.GetAsync("WinGet", $"App{i}", new Uri(png).AbsoluteUri, null));
        }
    }

    [Fact]
    public async Task The_icon_cache_refuses_what_is_not_a_raster_image_and_applies_the_downsizer()
    {
        var src = Directory.CreateDirectory(Path.Combine(_root, "src")).FullName;
        var svg = Path.Combine(src, "i.svg"); File.WriteAllText(svg, "<svg xmlns='http://www.w3.org/2000/svg'/>");
        var png = Path.Combine(src, "i.png"); File.WriteAllBytes(png, Png);
        using var http = MetadataHttp.Create();
        var calls = 0;
        var cache = new IconCache(http, Path.Combine(_root, "media"), bytes => { calls++; return null; });
        Assert.Null(await cache.GetAsync("WinGet", "A.B", new Uri(svg).AbsoluteUri, null));
        Assert.Contains("not a PNG", cache.LastError);
        Assert.NotNull(await cache.GetAsync("WinGet", "A.B", new Uri(png).AbsoluteUri, null));
        Assert.Equal(1, calls);

        Assert.Equal("image/jpeg", IconCache.Sniff(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }));
        Assert.Equal("image/x-icon", IconCache.Sniff(new byte[] { 0, 0, 1, 0, 1, 0 }));
        Assert.Null(IconCache.Sniff("<html>"u8));
        Assert.EndsWith(Path.Combine("WinGet", "Notepad++.Notepad++.icon"), cache.FilePath("WinGet", "Notepad++.Notepad++"));
        Assert.EndsWith("a_b.icon", cache.FilePath("WinGet", "a/b"));
    }

    // ---------------- metadata service ----------------

    private (MetadataService Service, List<(string Id, string? Version)> Calls) Service(Func<string, WinGetPackageInfo?>? info = null, IEnumerable<IndexFixture.Row>? rows = null, string? iconDb = null)
    {
        var src = Directory.CreateDirectory(Path.Combine(_root, "src")).FullName;
        var msix = IndexFixture.Msix(src, rows);
        var db = Path.Combine(src, "icons.json");
        File.WriteAllText(db, iconDb ?? """{ "icons_and_screenshots": { "googlechromeheadlessshell": { "icon": "https://icons.example/headless.png" }, "chrome": { "icon": "https://icons.example/chrome-db.png" } } }""");
        var cfg = new MetadataConfig { WinGetIndexUrl = new Uri(msix).AbsoluteUri, IconDatabaseUrl = new Uri(db).AbsoluteUri };
        var calls = new List<(string, string?)>();
        var svc = new MetadataService(cfg, Path.Combine(_root, "meta"), Path.Combine(_root, "media"), Path.Combine(_root, "catalog"), MetadataHttp.Create(),
            (id, version, ct) =>
            {
                calls.Add((id, version));
                return Task.FromResult(info is null ? null : info(id));
            });
        return (svc, calls);
    }

    private static WinGetPackageInfo ChromeInfo(string id) => new(id, "156.0.8078.48", "Google Chrome", "Google LLC",
        "Chrome is the official web browser from Google.", "https://www.google.com/chrome/", "Freeware", null, null,
        "https://icons.example/chrome-manifest.png", null, "https://github.com/microsoft/winget-pkgs/tree/master/manifests/g/Google/Chrome/156.0.8078.48");

    [Fact]
    public async Task An_Evergreen_app_gets_its_description_and_icon_through_its_winget_package_and_keeps_them()
    {
        var (svc, calls) = Service(ChromeInfo);
        var app = new CatalogApp("Evergreen", "GoogleChrome", "Google Chrome Enterprise", "https://cloud.google.com/chrome-enterprise/");
        var m = await svc.GetAsync(app);
        Assert.Equal("Google.Chrome", m.WinGetId);
        Assert.Equal(CrosswalkState.Suggested, m.Crosswalk);
        Assert.Equal("156.0.8078.48", m.WinGetVersion);
        Assert.Equal("Chrome is the official web browser from Google.", m.Description);
        Assert.Equal("Google LLC", m.Publisher);
        Assert.Equal("https://www.google.com/chrome/", m.Homepage);
        Assert.Equal("https://icons.example/chrome-manifest.png", m.IconUrl);
        Assert.Equal("winget manifest", m.IconOrigin);
        Assert.Equal(new[] { ("Google.Chrome", (string?)"156.0.8078.48") }, calls);

        // Kept: the next read uses the record.
        var again = await svc.GetAsync(app);
        Assert.Single(calls);
        Assert.Equal(m.Description, again.Description);
        Assert.Equal(m.Description, svc.ReadCached(app)!.Description);

        // Read again on request, and when the crosswalk answer changes.
        await svc.GetAsync(app, refresh: true);
        Assert.Equal(2, calls.Count);
        svc.Crosswalk.Confirm("Evergreen", "GoogleChrome", "Google.Chrome.EXE");
        var confirmed = await svc.GetAsync(app);
        Assert.Equal("Google.Chrome.EXE", confirmed.WinGetId);
        Assert.Equal(CrosswalkState.Confirmed, confirmed.Crosswalk);
    }

    [Fact]
    public async Task Without_a_winget_package_the_icon_comes_from_the_icon_database_and_the_homepage_from_the_manifest()
    {
        var (svc, calls) = Service(ChromeInfo);
        var app = new CatalogApp("Evergreen", "GoogleChromeHeadlessShell", "Google Chrome Headless Shell", "https://googlechromelabs.github.io/");
        var m = await svc.GetAsync(app);
        Assert.Null(m.WinGetId);
        Assert.Empty(calls);
        Assert.Null(m.Description);
        Assert.Equal("https://googlechromelabs.github.io/", m.Homepage);
        Assert.Equal("https://icons.example/headless.png", m.IconUrl);
        Assert.Equal("icon database (googlechromeheadlessshell)", m.IconOrigin);
    }

    [Fact]
    public async Task A_winget_manifest_that_cannot_be_read_still_leaves_the_name_and_an_icon_from_the_database()
    {
        var (svc, _) = Service(_ => throw new InvalidOperationException("[AB2002] rate limit"));
        var m = await svc.GetAsync(new CatalogApp("WinGet", "Google.Chrome", "Google Chrome"));
        Assert.Equal(CrosswalkState.Self, m.Crosswalk);
        Assert.Contains("AB2002", m.Error);
        Assert.Equal("Google Chrome", m.Name);
        Assert.Equal("https://icons.example/chrome-db.png", m.IconUrl);
        Assert.Equal("https://github.com/microsoft/winget-pkgs/tree/master/manifests/g/Google/Chrome", m.ManifestUrl);
    }

    [Fact]
    public async Task A_row_icon_comes_from_the_icon_database_without_reading_a_manifest()
    {
        var src = Directory.CreateDirectory(Path.Combine(_root, "icons")).FullName;
        var png = Path.Combine(src, "chrome.png");
        File.WriteAllBytes(png, Png);
        var (svc, calls) = Service(ChromeInfo, iconDb: $$"""{ "icons_and_screenshots": { "chrome": { "icon": "{{new Uri(png).AbsoluteUri}}" } } }""");
        await svc.Index.EnsureAsync();
        var path = await svc.GetRowIconAsync(new CatalogApp("Evergreen", "GoogleChrome", "Google Chrome Enterprise"));
        Assert.NotNull(path);
        Assert.Empty(calls);
        Assert.Null(await svc.GetRowIconAsync(new CatalogApp("Evergreen", "NoSuchApp", "No Such App")));
    }

    // ---------------- details a technician sets by hand (_metadata.json) ----------------

    [Fact]
    public void The_details_store_keeps_one_sorted_file_of_answers_and_reads_it_again_only_when_it_changed()
    {
        var catalog = Directory.CreateDirectory(Path.Combine(_root, "catalog")).FullName;
        var store = new DetailsStore(catalog);
        Assert.Empty(store.Read());
        Assert.Equal(AppDetails.Empty, store.Get("AlwaysBlue", "AWSWickr"));

        store.Set("AlwaysBlue", "AWSWickr", new AppDetails("Amazon Web Services", "Encrypted messaging.", "https://aws.amazon.com/wickr/", "_media/alwaysblue-awswickr.png", null, null));
        store.Set("Evergreen", "7zip", new AppDetails(null, null, null, null, "7zip", null));
        var text = File.ReadAllText(store.Path);
        Assert.DoesNotContain("\r\n", text);
        Assert.True(text.IndexOf("\"AlwaysBlue/AWSWickr\"", StringComparison.Ordinal) < text.IndexOf("\"Evergreen/7zip\"", StringComparison.Ordinal));
        Assert.DoesNotContain("\"IconKey\": null", text);
        var all = store.Read();
        Assert.Equal(2, all.Count);
        var wickr = store.Get("alwaysblue", "awswickr");
        Assert.Equal("Amazon Web Services", wickr.Publisher);
        Assert.Equal("_media/alwaysblue-awswickr.png", wickr.Icon);
        Assert.False(wickr.IconIsUrl);
        Assert.NotNull(wickr.Updated);
        Assert.Equal(Path.Combine(catalog, "_media", "alwaysblue-awswickr.png"), store.IconFilePath(wickr));
        Assert.Equal("_media/alwaysblue-awswickr.png", DetailsStore.MediaRelativePath("AlwaysBlue", "AWSWickr", "png"));

        // Empty details remove the entry; forgetting too.
        store.Set("Evergreen", "7zip", AppDetails.Empty);
        Assert.Single(store.Read());
        store.Forget("AlwaysBlue", "AWSWickr");
        Assert.Empty(store.Read());

        // A file that cannot be parsed keeps the last good copy, with the error.
        store.Set("Evergreen", "7zip", new AppDetails("Igor Pavlov", null, null, null, null, null));
        Assert.Single(store.Read());
        File.WriteAllText(store.Path, "{ not json");
        File.SetLastWriteTimeUtc(store.Path, DateTime.UtcNow.AddMinutes(1));
        Assert.Single(store.Read());
        Assert.NotNull(store.LastError);
    }

    [Fact]
    public async Task Details_set_by_hand_come_before_winget_and_the_icon_list_and_show_at_once()
    {
        var (svc, calls) = Service(ChromeInfo);
        var app = new CatalogApp("Evergreen", "GoogleChrome", "Google Chrome Enterprise", "https://cloud.google.com/chrome-enterprise/");
        var before = await svc.GetAsync(app);
        Assert.Equal("Google LLC", before.Publisher);
        Assert.Null(before.Details);

        // The text they set wins field by field; the rest stays winget's. No manifest is read again.
        svc.Details.Set("Evergreen", "GoogleChrome", new AppDetails("Google", null, null, null, null, null));
        var m = await svc.GetAsync(app);
        Assert.Single(calls);
        Assert.Equal("Google", m.Publisher);
        Assert.Equal(before.Description, m.Description);
        Assert.Equal("https://icons.example/chrome-manifest.png", m.IconUrl);
        Assert.NotNull(m.Details);
        Assert.Equal("Google", svc.ReadCached(app)!.Publisher);

        // An icon list key replaces the manifest's icon; a file does too, with its hash so a changed file is fetched again.
        svc.Details.Set("Evergreen", "GoogleChrome", new AppDetails("Google", null, null, null, "googlechromeheadlessshell", null));
        m = await svc.GetAsync(app);
        Assert.Equal("https://icons.example/headless.png", m.IconUrl);
        Assert.StartsWith(DetailsStore.ChosenOrigin, m.IconOrigin);
        var media = Directory.CreateDirectory(Path.Combine(_root, "catalog", "_media")).FullName;
        var png = Path.Combine(media, "evergreen-googlechrome.png");
        File.WriteAllBytes(png, Png);
        svc.Details.Set("Evergreen", "GoogleChrome", new AppDetails(null, "Set here.", null, "_media/evergreen-googlechrome.png", null, null));
        m = await svc.GetAsync(app);
        Assert.Equal("Set here.", m.Description);
        Assert.Equal("Google LLC", m.Publisher);
        Assert.Equal(new Uri(png).AbsoluteUri, m.IconUrl);
        Assert.NotNull(m.IconSha256);
        Assert.NotNull(await svc.GetIconAsync(m));
        Assert.NotNull(await svc.GetRowIconAsync(app));

        // A file named but missing: the default icon stands.
        File.Delete(png);
        m = await svc.GetAsync(app);
        Assert.Equal("https://icons.example/chrome-manifest.png", m.IconUrl);

        // Forgotten: winget's again.
        svc.Details.Forget("Evergreen", "GoogleChrome");
        Assert.Null((await svc.GetAsync(app)).Details);
        Assert.Single(calls);
    }

    [Fact]
    public void The_icon_list_is_searched_by_key_words()
    {
        var db = new IconDatabase(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["wickr"] = "https://icons.example/wickr.png", ["aws-cli"] = "https://icons.example/aws.png", ["Winget.AWS.Wickr"] = "https://icons.example/w.png", ["chrome"] = "https://icons.example/c.png",
        });
        Assert.Equal(new[] { "wickr", "Winget.AWS.Wickr" }, db.Search("wickr").Select(h => h.Key));
        Assert.Equal(new[] { "Winget.AWS.Wickr" }, db.Search("aws wickr").Select(h => h.Key));
        Assert.Equal(4, db.Search("").Count);
        Assert.Equal(2, db.Search("", 2).Count);
        Assert.Empty(db.Search("nothing"));
    }

    [Fact]
    public async Task Metadata_turned_off_downloads_nothing()
    {
        var cfg = new MetadataConfig { Enabled = false, WinGetIndexUrl = "file:///nowhere/source2.msix" };
        var called = false;
        var svc = new MetadataService(cfg, Path.Combine(_root, "meta"), Path.Combine(_root, "media"), _root, MetadataHttp.Create(),
            (_, _, _) => { called = true; return Task.FromResult<WinGetPackageInfo?>(null); });
        var m = await svc.GetAsync(new CatalogApp("Evergreen", "7zip", "7-Zip", "https://7-zip.org"));
        Assert.False(called);
        Assert.Equal("https://7-zip.org", m.Homepage);
        Assert.Null(svc.Index.Current);
    }

    [Fact]
    public async Task By_default_no_icon_list_is_downloaded_and_icons_kept_from_one_are_dropped()
    {
        // The default names no list: nothing third-party (UniGetUI's list on Devolutions' GitHub) is fetched.
        Assert.Equal("", new MetadataConfig().IconDatabaseUrl);
        Assert.DoesNotContain(new AlwaysBlueConfig().Validate(), i => i.Contains("IconDatabaseUrl"));

        // An icon taken from a list configured before.
        var (withList, _) = Service(ChromeInfo);
        var app = new CatalogApp("Evergreen", "GoogleChromeHeadlessShell", "Google Chrome Headless Shell", "https://googlechromelabs.github.io/");
        Assert.StartsWith(MetadataService.IconDatabaseOrigin, (await withList.GetAsync(app)).IconOrigin);
        await withList.IconDb.EnsureAsync();
        Assert.True(File.Exists(withList.IconDb.Path));

        var cfg = new MetadataConfig { WinGetIndexUrl = new Uri(IndexFixture.Msix(Path.Combine(_root, "src"))).AbsoluteUri };
        var calls = 0;
        var svc = new MetadataService(cfg, Path.Combine(_root, "meta"), Path.Combine(_root, "media"), Path.Combine(_root, "catalog"), MetadataHttp.Create(),
            (id, _, _) => { calls++; return Task.FromResult<WinGetPackageInfo?>(ChromeInfo(id)); });
        Assert.False(svc.IconDb.Configured);
        Assert.Null(await svc.IconDb.EnsureAsync());
        Assert.False(File.Exists(svc.IconDb.Path), "the kept copy of the old list is removed");

        var kept = svc.ReadCached(app)!;
        Assert.Null(kept.IconUrl);
        Assert.Null(kept.IconOrigin);
        Assert.Equal("https://googlechromelabs.github.io/", kept.Homepage);
        Assert.Null(await svc.GetRowIconAsync(app));

        // A winget manifest's own icon stays.
        var chrome = await svc.GetAsync(new CatalogApp("WinGet", "Google.Chrome", "Google Chrome"));
        Assert.Equal("winget manifest", chrome.IconOrigin);
        Assert.Equal("winget manifest", svc.ReadCached(new CatalogApp("WinGet", "Google.Chrome", "Google Chrome"))!.IconOrigin);
    }

    [Fact]
    public async Task The_catalog_folders_own_icon_list_is_read_without_a_download_and_edits_show_at_once()
    {
        var catalog = Directory.CreateDirectory(Path.Combine(_root, "catalog")).FullName;
        var list = Path.Combine(catalog, IconDatabaseStore.CatalogFileName);
        void Write(string json, int minutesLater)
        {
            File.WriteAllText(list, json);
            File.SetLastWriteTimeUtc(list, DateTime.UtcNow.AddMinutes(minutesLater));
        }
        Write("""{ "_about": "ours", "icons_and_screenshots": { "googlechromeheadlessshell": { "icon": "https://icons.example/v1.png" } } }""", 0);

        var cfg = new MetadataConfig { WinGetIndexUrl = new Uri(IndexFixture.Msix(Path.Combine(_root, "src"))).AbsoluteUri };
        var svc = new MetadataService(cfg, Path.Combine(_root, "meta"), Path.Combine(_root, "media"), catalog, MetadataHttp.Create(),
            (id, _, _) => Task.FromResult<WinGetPackageInfo?>(null));
        Assert.True(svc.IconDb.UsesLocalFile);
        Assert.True(svc.IconDb.Configured);
        var app = new CatalogApp("Evergreen", "GoogleChromeHeadlessShell", "Google Chrome Headless Shell");
        var m = await svc.GetAsync(app);
        Assert.Equal("https://icons.example/v1.png", m.IconUrl);
        Assert.Equal("icon database (googlechromeheadlessshell)", m.IconOrigin);
        Assert.False(File.Exists(svc.IconDb.Path), "nothing is downloaded");

        // Edited: the kept record follows the list at once, not after MetadataDays.
        Write("""{ "icons_and_screenshots": { "googlechromeheadlessshell": { "icon": "file://fileserver/icons/headless.png" } } }""", 1);
        Assert.Equal("file://fileserver/icons/headless.png", (await svc.GetAsync(app)).IconUrl);

        // A typo keeps the last good copy, and the health check names the file.
        Write("""{ "icons_and_screenshots": { "googlechromeheadlessshell": """, 2);
        Assert.Equal("file://fileserver/icons/headless.png", (await svc.GetAsync(app)).IconUrl);
        Assert.NotNull(svc.IconDb.LastError);

        // Removed from the list: the icon goes.
        Write("""{ "icons_and_screenshots": { } }""", 3);
        Assert.Null((await svc.GetAsync(app)).IconUrl);
        Assert.Null(svc.ReadCached(app)!.IconUrl);
    }

    [Fact]
    public void Config_refuses_metadata_urls_that_are_not_urls()
    {
        var cfg = new AlwaysBlueConfig();
        cfg.Metadata.IconDatabaseUrl = "not a url";
        cfg.Metadata.RefreshHours = 0;
        var issues = cfg.Validate();
        Assert.Contains(issues, i => i.Contains("Metadata.IconDatabaseUrl"));
        Assert.Contains(issues, i => i.Contains("Metadata.RefreshHours"));
    }
}
