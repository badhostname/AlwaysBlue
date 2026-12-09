// AlwaysBlue: the app functions' manifests, read from disk: Evergreen's (one
// JSON per application) and AlwaysBlue.Apps' own, in the same shape, plus the
// winget packages of winget's index (no manifest file; CatalogMetadata keeps
// the index). These are what CAN be enabled; the catalog policies
// (catalog\<Name>.json, AlwaysBlue.Core) are what IS enabled.
// CatalogViewModel marks each manifest with the policy that points at it.
using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using AlwaysBlue.Metadata;

namespace AlwaysBlue.Services;

/// <summary>One app function's manifest.</summary>
public sealed partial class ManifestEntry : ObservableObject
{
    /// <param name="name">The manifest's <c>Name</c> ("Google Chrome Enterprise").</param>
    /// <param name="application">The manifest's file name without the extension - the key Get-EvergreenApp / Get-AlwaysBlueApp takes ("GoogleChrome").</param>
    /// <param name="source">Where the manifest comes from: "Evergreen", "AlwaysBlue" or "WinGet".</param>
    /// <param name="link">The manifest's <c>Source</c> URL - the vendor's page.</param>
    /// <param name="fragile">The manifest's <c>Fragile</c> flag: the vendor's feed breaks often.</param>
    /// <param name="enabled">The manifest's <c>Enabled</c> flag (unused by AlwaysBlue; policies live in the catalog).</param>
    /// <param name="path">The manifest file.</param>
    /// <param name="json">The manifest as written.</param>
    public ManifestEntry(string name, string application, string source, string link, bool fragile, bool enabled, string path, string json)
    {
        Name = name; Application = application; Source = source; Link = link; Fragile = fragile; Enabled = enabled; Path = path; Json = json;
    }

    public string Name { get; }
    public string Application { get; }
    public string Source { get; }
    public string Link { get; }
    public bool Fragile { get; }
    public bool Enabled { get; }
    public string Path { get; }
    public string Json { get; }

    /// <summary>The newest version winget's index lists (winget packages only).</summary>
    public string? LatestVersion { get; init; }

    public bool IsWinGet => Source == CatalogSource.WinGetSource;

    /// <summary>The source as the badge says it: Evergreen, Custom or winget.</summary>
    public string SourceLabel => Source switch
    {
        CatalogSource.AlwaysBlueSource => "Custom",
        CatalogSource.WinGetSource => "winget",
        _ => Source,
    };

    /// <summary>A Segoe MDL2 glyph per source (library, tools, download).</summary>
    public string SourceGlyph => Source switch
    {
        CatalogSource.AlwaysBlueSource => "",
        CatalogSource.WinGetSource => "",
        _ => "",
    };

    /// <summary>A manifest file to show (Evergreen and custom apps; a winget package has none of its own).</summary>
    public bool HasManifest => Json.Length > 0;

    /// <summary>What the key is called: "Package ID" for winget, "App ID" otherwise.</summary>
    public string IdLabel => IsWinGet ? "Package ID" : "App ID";

    /// <summary>The app as the metadata service names it.</summary>
    public CatalogApp AsCatalogApp() => new(Source, Application, Name, Link);

    /// <summary>The row's icon and description (null when metadata is off).</summary>
    [ObservableProperty] private AppVisual? _visual;

    /// <summary>The catalog policy that uses this app function, or null when none does yet.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InCatalog))]
    [NotifyPropertyChangedFor(nameof(PolicyText))]
    private string? _policyName;

    public bool InCatalog => PolicyName is not null;
    public string PolicyText => PolicyName ?? string.Empty;
}

public sealed class CatalogSource
{
    public const string EvergreenSource = "Evergreen";
    public const string AlwaysBlueSource = "AlwaysBlue";
    public const string WinGetSource = "WinGet";

    /// <summary>One row per winget package in the index, sorted by name. Cheap: no files are read.</summary>
    public static IReadOnlyList<ManifestEntry> WinGetEntries(WinGetIndex index)
        => index.Packages
            .Select(p => new ManifestEntry(p.Name, p.Id, WinGetSource, p.ManifestUrl, false, false, string.Empty, string.Empty) { LatestVersion = p.LatestVersion })
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// Evergreen's apps folder: <c>EVERGREEN_APPS_PATH</c> when set, else
    /// <c>%LOCALAPPDATA%\Evergreen</c> when it holds a Manifests folder, else
    /// the repository's <c>reference\evergreen-apps</c> (the dev fallback).
    /// </summary>
    public string EvergreenAppsPath { get; }

    /// <summary>
    /// AlwaysBlue's apps module: <c>ALWAYSBLUE_APPS_PATH</c> when set, else
    /// the repository's <c>modules\AlwaysBlue.Apps</c>.
    /// </summary>
    public string AlwaysBlueAppsPath { get; }

    /// <summary>The repository root (the folder holding AlwaysBlue.slnx), found by walking up from the exe; null when not run from the repo.</summary>
    public string? RepoRoot { get; }

    public CatalogSource()
    {
        RepoRoot = FindRepoRoot(AppContext.BaseDirectory);

        var evergreenEnv = Environment.GetEnvironmentVariable("EVERGREEN_APPS_PATH");
        if (!string.IsNullOrWhiteSpace(evergreenEnv))
            EvergreenAppsPath = Environment.ExpandEnvironmentVariables(evergreenEnv);
        else
        {
            var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Evergreen");
            EvergreenAppsPath = Directory.Exists(Path.Combine(local, "Manifests")) || RepoRoot is null
                ? local
                : Path.Combine(RepoRoot, "reference", "evergreen-apps");
        }

        var alwaysBlueEnv = Environment.GetEnvironmentVariable("ALWAYSBLUE_APPS_PATH");
        AlwaysBlueAppsPath = !string.IsNullOrWhiteSpace(alwaysBlueEnv)
            ? Environment.ExpandEnvironmentVariables(alwaysBlueEnv)
            : Path.Combine(RepoRoot ?? AppContext.BaseDirectory, "modules", "AlwaysBlue.Apps");
    }

    /// <summary>
    /// Reads every manifest, Evergreen's then AlwaysBlue's, sorted by name.
    /// A manifest that does not parse is logged and left out, never fatal.
    /// Call off the UI thread.
    /// </summary>
    public IReadOnlyList<ManifestEntry> Load(IProgress<int>? progress = null, CancellationToken token = default)
    {
        var files = new List<(string Path, string Source)>();
        files.AddRange(ManifestFiles(Path.Combine(EvergreenAppsPath, "Manifests")).Select(p => (p, EvergreenSource)));
        files.AddRange(ManifestFiles(Path.Combine(AlwaysBlueAppsPath, "Manifests")).Select(p => (p, AlwaysBlueSource)));

        var entries = new List<ManifestEntry>(files.Count);
        var skipped = 0;
        for (var i = 0; i < files.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var (path, source) = files[i];
            var entry = TryRead(path, source);
            if (entry is null) skipped++;
            else entries.Add(entry);
            if (progress is not null && (i % 25 == 0 || i == files.Count - 1))
                progress.Report((int)((i + 1) * 100L / Math.Max(1, files.Count)));
        }

        entries.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        AppLogger.Info($"Catalog: {entries.Count} manifests read " +
                       $"({entries.Count(e => e.Source == EvergreenSource)} Evergreen, " +
                       $"{entries.Count(e => e.Source == AlwaysBlueSource)} AlwaysBlue" +
                       $"{(skipped > 0 ? $", {skipped} unreadable" : "")})");
        return entries;
    }

    private static IEnumerable<string> ManifestFiles(string dir)
    {
        if (!Directory.Exists(dir))
        {
            AppLogger.Warn($"Catalog: no Manifests folder at {dir}");
            return Enumerable.Empty<string>();
        }
        return Directory.EnumerateFiles(dir, "*.json", SearchOption.TopDirectoryOnly)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase);
    }

    private static ManifestEntry? TryRead(string path, string source)
    {
        try
        {
            var json = File.ReadAllText(path);
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new JsonException("the root is not an object");

            var application = Path.GetFileNameWithoutExtension(path);
            var name = StringOf(root, "Name") ?? application;
            var link = StringOf(root, "Source") ?? string.Empty;
            return new ManifestEntry(name, application, source, link, BoolOf(root, "Fragile"), BoolOf(root, "Enabled"), path, json);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Catalog: skipping {Path.GetFileName(path)} - {ex.Message}");
            return null;
        }
    }

    private static string? StringOf(JsonElement obj, string property)
        => obj.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool BoolOf(JsonElement obj, string property)
        => obj.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.True;

    /// <summary>Walks up from <paramref name="start"/> to the folder that holds AlwaysBlue.slnx.</summary>
    internal static string? FindRepoRoot(string start)
    {
        try
        {
            var dir = new DirectoryInfo(start);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "AlwaysBlue.slnx"))) return dir.FullName;
                dir = dir.Parent;
            }
        }
        catch { /* an odd base directory - no repo */ }
        return null;
    }
}
