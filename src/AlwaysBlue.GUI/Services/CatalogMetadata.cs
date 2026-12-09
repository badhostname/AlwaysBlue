// AlwaysBlue: the GUI side of the Catalog's metadata (AlwaysBlue.Core's
// MetadataService): the winget list, icons for the rows that are on screen,
// and the details of the selected app. Every download and PowerShell call
// runs off the UI thread; results land through the dispatcher. Images are
// decoded once, frozen, and scaled down to what is drawn.
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using AlwaysBlue.Metadata;

namespace AlwaysBlue.Services;

/// <summary>
/// An app's picture and one-line description for a list row. The icon is asked for the first time a row binds to
/// it, so only the rows on screen cost anything; until it arrives (or when there is none) the view draws a glyph.
/// </summary>
public sealed partial class AppVisual : ObservableObject
{
    private readonly CatalogMetadata? _loader;
    private int _requested;
    private ImageSource? _icon;

    public AppVisual(CatalogApp app, CatalogMetadata? loader, bool withDetails)
    {
        App = app;
        _loader = loader;
        WithDetails = withDetails;
    }

    public CatalogApp App { get; }

    /// <summary>Also read the description (an Apps row: few rows, worth a manifest read each).</summary>
    public bool WithDetails { get; }

    /// <summary>The icon; reading it the first time starts the load.</summary>
    public ImageSource? Icon
    {
        get
        {
            if (_loader is not null && Interlocked.Exchange(ref _requested, 1) == 0) _loader.Request(this);
            return _icon;
        }
        set
        {
            if (SetProperty(ref _icon, value)) OnPropertyChanged(nameof(HasIcon));
        }
    }

    public bool HasIcon => _icon is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDescription))]
    private string? _description;

    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);

    /// <summary>Load again on the next binding (after the crosswalk answer changed).</summary>
    public void Reset() => Interlocked.Exchange(ref _requested, 0);

    /// <summary>Load again now: the bound icon and description are cleared, so the view asks for them afresh (after the details were edited).</summary>
    public void Reload()
    {
        Reset();
        Description = null;
        Icon = null;
    }
}

/// <summary>What the Catalog's details pane shows for one app, ready to bind.</summary>
public sealed class CatalogDetails
{
    public CatalogDetails(CatalogApp app, AppMetadata metadata, CrosswalkMatch match, ImageSource? icon, WinGetPackage? package)
    {
        App = app; Metadata = metadata; Match = match; Icon = icon; Package = package;
    }

    public CatalogApp App { get; }
    public AppMetadata Metadata { get; }
    public CrosswalkMatch Match { get; }
    public ImageSource? Icon { get; }
    public WinGetPackage? Package { get; }

    public bool HasIcon => Icon is not null;
    public bool IsWinGet => Match.State == CrosswalkState.Self;
    public string? Description => Metadata.Description;
    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);
    public string DescriptionText => HasDescription ? Description! : IsWinGet
        ? "No description: the package's manifest could not be read. Edit details to write one."
        : Match.WinGetId is null ? "No description: Evergreen and custom apps carry none, and no winget package is matched to this app yet. Choose one below, or press Edit details to write one."
        : "No description in the winget package's manifest. Edit details to write one.";

    /// <summary>What a technician set for this app (publisher, description, homepage, icon); null when nothing.</summary>
    public AppDetails? Chosen => Metadata.Details;
    public bool HasChosen => Chosen is not null;
    /// <summary>"Publisher, description and icon set here", for the pill under the name.</summary>
    public string ChosenText
    {
        get
        {
            if (Chosen is not { } d) return "";
            var set = new List<string>();
            if (d.Publisher is not null) set.Add("publisher");
            if (d.Description is not null) set.Add("description");
            if (d.Homepage is not null) set.Add("homepage");
            if (d.HasIcon) set.Add("icon");
            return set.Count == 0 ? "" : char.ToUpperInvariant(set[0][0]) + string.Join(", ", set)[1..] + " set here";
        }
    }
    public string? Publisher => Metadata.Publisher;
    public string? Homepage => Metadata.Homepage;
    public string? License => Metadata.License;
    public string? LicenseUrl => Metadata.LicenseUrl;
    public string LicenseText => License ?? (LicenseUrl is null ? "" : "Licence terms");
    public bool HasLicenseUrl => !string.IsNullOrWhiteSpace(LicenseUrl);
    public bool HasLicense => !string.IsNullOrWhiteSpace(LicenseText);
    /// <summary>A licence name with no link to its terms (shown as plain text).</summary>
    public bool ShowLicenseText => HasLicense && !HasLicenseUrl;
    public bool HasHomepage => !string.IsNullOrWhiteSpace(Homepage);
    public bool HasReleaseNotes => !string.IsNullOrWhiteSpace(ReleaseNotesUrl);
    public bool HasPublisher => !string.IsNullOrWhiteSpace(Publisher);
    /// <summary>A winget package is known (matched or the row itself): its latest version and manifests have rows.</summary>
    public bool HasWinGetPackage => !string.IsNullOrWhiteSpace(LatestVersion) || !string.IsNullOrWhiteSpace(ManifestUrl);
    public bool HasError => !string.IsNullOrWhiteSpace(Error);
    public string ErrorText => $"The winget manifest could not be read, so some details are missing: {Error}";
    public string? ReleaseNotesUrl => Metadata.ReleaseNotesUrl;
    public string? ManifestUrl => Package?.ManifestUrl ?? Metadata.ManifestUrl;
    public string? LatestVersion => Package?.LatestVersion ?? Metadata.WinGetVersion;
    public string? IconOrigin => Metadata.IconOrigin;
    public string? Error => Metadata.Error;

    // ---- the crosswalk row (Evergreen and custom apps) ----
    public bool ShowCrosswalk => !IsWinGet;
    public string WinGetText => Match.WinGetId ?? (Match.State == CrosswalkState.ConfirmedNone ? "None" : "Not matched");
    public string CrosswalkText => Match.State switch
    {
        CrosswalkState.Confirmed => "Confirmed" + (ConfirmedOn is { } d ? $" on {d:yyyy-MM-dd}" : "") + ". Descriptions and icons come from this package.",
        CrosswalkState.ConfirmedNone => "Confirmed: this app has no winget package.",
        CrosswalkState.Suggested => "Suggested by name, not confirmed yet. Descriptions and icons already use it; confirm it or choose another.",
        _ => Match.Suggestions.Count > 0
            ? "No clear match. Possible: " + string.Join(", ", Match.Suggestions.Take(3).Select(s => s.Package.Id)) + ". Choose one, or say there is none."
            : "No winget package has a similar name. Choose one if it exists under another name, or say there is none.",
    };
    private DateTimeOffset? ConfirmedOn { get; init; }
    public bool CanConfirm => Match.State == CrosswalkState.Suggested;
    public bool CanSayNone => Match.State is CrosswalkState.Suggested or CrosswalkState.Unknown;
    public bool CanForget => Match.State is CrosswalkState.Confirmed or CrosswalkState.ConfirmedNone;
    public bool IsUnconfirmed => Match.State is CrosswalkState.Suggested or CrosswalkState.Unknown;

    internal CatalogDetails WithConfirmedOn(DateTimeOffset? at) => new(App, Metadata, Match, Icon, Package) { ConfirmedOn = at };

    internal CatalogDetails WithIcon(ImageSource icon) => new(App, Metadata, Match, icon, Package) { ConfirmedOn = ConfirmedOn };
}

public sealed class CatalogMetadata
{
    /// <summary>Icons are kept at most this size (the details view draws them at 48 px, rows at 20).</summary>
    public const int MaxIconPixels = 192;

    private readonly SemaphoreSlim _rowWork = new(6, 6);
    private IReadOnlyDictionary<string, CrosswalkEntry> _confirmed = new Dictionary<string, CrosswalkEntry>();

    public CatalogMetadata(MetadataService service)
    {
        Service = service;
        ReloadCrosswalk();
    }

    /// <summary>The GUI's metadata service from alwaysblue.json, or null when Metadata.Enabled is false.</summary>
    public static CatalogMetadata? Create(CorePipelineService core)
    {
        if (!core.Config.Metadata.Enabled)
        {
            AppLogger.Info("Catalog: metadata is off (Metadata.Enabled is false): no winget rows, icons or descriptions");
            return null;
        }
        var service = MetadataService.FromConfig(core.Config,
            async (id, version, ct) => await (await core.ToolingAsync().ConfigureAwait(false)).GetWinGetPackageInfoAsync(id, version, ct).ConfigureAwait(false),
            core.Log, Downsize);
        return new CatalogMetadata(service);
    }

    public MetadataService Service { get; }

    /// <summary>Raised (on the UI thread) after a crosswalk answer was recorded or forgotten.</summary>
    public event Action? CrosswalkChanged;

    public AppVisual Visual(CatalogApp app, bool withDetails = false) => new(app, this, withDetails);

    public void ReloadCrosswalk()
    {
        try { _confirmed = Service.Crosswalk.Read(); }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidOperationException or UnauthorizedAccessException)
        {
            AppLogger.Warn($"Catalog: {Service.Crosswalk.Path} cannot be read ({ex.Message}); no confirmed winget matches are used");
            _confirmed = new Dictionary<string, CrosswalkEntry>();
        }
    }

    /// <summary>Records which winget package an app is (null: none), in the catalog folder's _crosswalk.json.</summary>
    public void Confirm(CatalogApp app, string? winGetId)
    {
        Service.Crosswalk.Confirm(app.Source, app.App, winGetId);
        AppLogger.Info($"Catalog: {app.Source}/{app.App} is winget {winGetId ?? "(none)"} - confirmed in {Service.Crosswalk.Path}");
        ReloadCrosswalk();
        CrosswalkChanged?.Invoke();
    }

    /// <summary>Forgets the answer, so the app is suggested again.</summary>
    public void Forget(CatalogApp app)
    {
        Service.Crosswalk.Forget(app.Source, app.App);
        AppLogger.Info($"Catalog: forgot the winget match of {app.Source}/{app.App}");
        ReloadCrosswalk();
        CrosswalkChanged?.Invoke();
    }

    // ---------------- details a technician sets by hand ----------------

    /// <summary>Raised (on the UI thread) after an app's details were saved or removed.</summary>
    public event Action? DetailsChanged;

    /// <summary>The details set for an app so far (empty when none).</summary>
    public AppDetails ChosenDetails(CatalogApp app) => Service.Details.Get(app.Source, app.App);

    /// <summary>
    /// Writes an app's details to the catalog folder's _metadata.json (empty details remove the entry). An icon file
    /// the technician picked is first copied under the catalog as a PNG of at most <see cref="MaxMediaPixels"/> px
    /// (<paramref name="iconFileToImport"/>); the details then name that copy. Throws when the image cannot be read.
    /// </summary>
    public void SaveDetails(CatalogApp app, AppDetails details, string? iconFileToImport)
    {
        if (iconFileToImport is not null)
            details = details with { Icon = ImportIcon(app, iconFileToImport), IconKey = null };
        Service.Details.Set(app.Source, app.App, details);
        AppLogger.Info($"Catalog: details of {app.Source}/{app.App} {(details.IsEmpty ? "removed from" : "saved to")} {Service.Details.Path}"
            + (details.HasIcon ? $" (icon: {details.IconKey ?? details.Icon})" : ""));
        DetailsChanged?.Invoke();
    }

    /// <summary>Icons technicians pick are kept at most this size (Wrapp's cap; Intune shows up to 512 px).</summary>
    public const int MaxMediaPixels = 512;

    /// <summary>
    /// Copies an image the technician picked to &lt;catalog&gt;\_media\&lt;source&gt;-&lt;app&gt;.png: decoded (the largest frame of
    /// an .ico), scaled down to 512 px when larger, written as PNG. Returns the path relative to the catalog folder.
    /// </summary>
    public string ImportIcon(CatalogApp app, string sourcePath)
    {
        var bytes = File.ReadAllBytes(sourcePath);
        using var input = new MemoryStream(bytes);
        var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var scaled = Scale(Largest(decoder), MaxMediaPixels);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(scaled));
        var relative = DetailsStore.MediaRelativePath(app.Source, app.App, ".png");
        var target = Path.Combine(Service.Details.CatalogPath, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var tmp = target + ".tmp";
        using (var output = File.Create(tmp)) encoder.Save(output);
        File.Move(tmp, target, true);
        AppLogger.Info($"Catalog: icon for {app.Source}/{app.App} copied from {sourcePath} to {target}");
        return relative;
    }

    /// <summary>The icon list's entries whose key holds every word typed (at most 60), for the picker.</summary>
    public IReadOnlyList<(string Key, string Url)> SearchIconList(string? query)
        => Service.IconDb.Current?.Search(query, 60) ?? Array.Empty<(string, string)>();

    /// <summary>A small picture of an icon-list entry or an address (downloaded into the cache under "_picker"); null when it cannot be had.</summary>
    public async Task<ImageSource?> PreviewIconAsync(string key, string url, CancellationToken ct = default)
    {
        var path = await Service.Icons.GetAsync("_picker", key, url, null, ct).ConfigureAwait(false);
        return path is null ? null : LoadImage(path, 64);
    }

    /// <summary>The picture of a file the technician is about to pick; null when it is not an image WPF can read.</summary>
    public static ImageSource? PreviewFile(string path) => LoadImage(path, 96);

    /// <summary>The winget index (downloaded at most once per Metadata.RefreshHours); null when there has never been a copy.</summary>
    public Task<WinGetIndex?> EnsureIndexAsync(CancellationToken ct = default) => Service.Index.EnsureAsync(false, ct);

    /// <summary>Loads a row's icon (and, for Apps rows, its description) in the background.</summary>
    internal void Request(AppVisual visual)
    {
        _ = Task.Run(async () =>
        {
            await _rowWork.WaitAsync().ConfigureAwait(false);
            try
            {
                var cached = Service.ReadCached(visual.App);
                if (cached?.Description is { } kept) Post(() => visual.Description = kept);
                string? path;
                if (visual.WithDetails)
                {
                    var m = await Service.GetAsync(visual.App, false, _confirmed).ConfigureAwait(false);
                    Post(() => visual.Description = m.Description);
                    path = await Service.GetIconAsync(m).ConfigureAwait(false);
                }
                else path = await Service.GetRowIconAsync(visual.App, _confirmed).ConfigureAwait(false);
                var image = path is null ? null : LoadImage(path, 40);
                if (image is not null) Post(() => visual.Icon = image);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                AppLogger.Warn($"Catalog: no icon for {visual.App.Source}/{visual.App.App} ({ex.Message})");
            }
            finally { _rowWork.Release(); }
        });
    }

    /// <summary>
    /// The details pane's content: the metadata record (read again when <paramref name="refresh"/>) and the crosswalk
    /// answer, with the icon only when it is already on disk. The text never waits for an icon download (an icon
    /// list's address may sit on a slow host): <see cref="WithIconAsync"/> brings the icon after.
    /// </summary>
    public async Task<CatalogDetails> LoadDetailsAsync(CatalogApp app, bool refresh, CancellationToken ct)
    {
        var m = await Service.GetAsync(app, refresh, _confirmed, ct).ConfigureAwait(false);
        var match = Service.Match(app, _confirmed);
        var kept = Service.PeekIcon(m);
        var icon = kept is null ? null : LoadImage(kept, 96);
        var package = Service.Index.Current?.Find(m.WinGetId);
        _confirmed.TryGetValue(CrosswalkStore.Key(app.Source, app.App), out var entry);
        return new CatalogDetails(app, m, match, icon, package).WithConfirmedOn(entry?.Confirmed);
    }

    /// <summary>The same details with their icon, downloading it when needed; null when there is none to add.</summary>
    public async Task<CatalogDetails?> WithIconAsync(CatalogDetails details, CancellationToken ct)
    {
        if (details.HasIcon) return null;
        var path = await Service.GetIconAsync(details.Metadata, ct).ConfigureAwait(false);
        var icon = path is null ? null : LoadImage(path, 96);
        return icon is null ? null : details.WithIcon(icon);
    }

    /// <summary>The kept details of an app, with no network access (shown at once while the fresh ones load).</summary>
    public CatalogDetails? CachedDetails(CatalogApp app)
    {
        var m = Service.ReadCached(app);
        if (m is null) return null;
        var path = Service.PeekIcon(m);
        _confirmed.TryGetValue(CrosswalkStore.Key(app.Source, app.App), out var entry);
        return new CatalogDetails(app, m, Service.Match(app, _confirmed), path is null ? null : LoadImage(path, 96), Service.Index.Current?.Find(m.WinGetId))
            .WithConfirmedOn(entry?.Confirmed);
    }

    // ---------------- images ----------------

    /// <summary>
    /// The IconCache's downsizer: an icon larger than 192 px, or an .ico (several sizes in one file), becomes one
    /// PNG of at most 192 px. Smaller PNG, JPEG, GIF and BMP files are kept as they are (null).
    /// </summary>
    public static byte[]? Downsize(byte[] bytes)
    {
        using var input = new MemoryStream(bytes);
        var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var frame = Largest(decoder);
        var isIco = decoder is IconBitmapDecoder;
        if (!isIco && frame.PixelWidth <= MaxIconPixels && frame.PixelHeight <= MaxIconPixels) return null;
        BitmapSource scaled = Scale(frame, MaxIconPixels);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(scaled));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }

    /// <summary>An icon file as a frozen image no larger than <paramref name="pixels"/>; null when it cannot be read.</summary>
    public static ImageSource? LoadImage(string path, int pixels)
    {
        try
        {
            using var input = new MemoryStream(File.ReadAllBytes(path));
            var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            var image = Scale(Largest(decoder), pixels);
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        {
            AppLogger.Warn($"Catalog: icon {path} cannot be drawn ({ex.Message})");
            return null;
        }
    }

    private static BitmapFrame Largest(BitmapDecoder decoder)
        => decoder.Frames.OrderByDescending(f => f.PixelWidth * f.PixelHeight).First();

    private static BitmapSource Scale(BitmapSource source, int pixels)
    {
        var longest = Math.Max(source.PixelWidth, source.PixelHeight);
        if (longest <= pixels) return source;
        var factor = (double)pixels / longest;
        return new TransformedBitmap(source, new ScaleTransform(factor, factor));
    }

    private static void Post(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }
}
