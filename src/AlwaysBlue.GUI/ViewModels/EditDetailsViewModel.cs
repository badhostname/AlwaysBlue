// AlwaysBlue: "Edit details" for one Catalog app - the publisher, description,
// homepage and icon a technician sets by hand when winget and the icon list
// have none, or the wrong ones (a custom app). Saved to the catalog folder's
// _metadata.json (CatalogMetadata.SaveDetails); a picked icon file is copied
// under the catalog as a PNG. The icon can also be an entry of the icon list
// (searched here, with a small picture of each hit) or an http(s) address.
// Nothing is nested in another dialog: the icon list search sits inside this one.
using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AlwaysBlue.Metadata;
using AlwaysBlue.Services;

namespace AlwaysBlue.ViewModels;

/// <summary>Where the icon the dialog will save comes from.</summary>
public enum IconChoice
{
    /// <summary>No icon set by hand: winget's manifest or the icon list decide.</summary>
    Default,
    /// <summary>A file the technician picked (copied under the catalog on save).</summary>
    File,
    /// <summary>An entry of the icon list, by key.</summary>
    ListKey,
    /// <summary>An http(s) address.</summary>
    Url,
}

/// <summary>One hit of the icon list search, with its picture loaded when first shown.</summary>
public sealed partial class IconListHit : ObservableObject
{
    private readonly Func<IconListHit, Task> _load;
    private int _requested;
    private ImageSource? _icon;

    public IconListHit(string key, string url, Func<IconListHit, Task> load)
    {
        Key = key; Url = url; _load = load;
    }

    public string Key { get; }
    public string Url { get; }

    public ImageSource? Icon
    {
        get
        {
            if (Interlocked.Exchange(ref _requested, 1) == 0) _ = _load(this);
            return _icon;
        }
        set => SetProperty(ref _icon, value);
    }
}

public sealed partial class EditDetailsViewModel : ObservableObject
{
    private readonly CatalogMetadata? _metadata;
    private readonly AppDetails _existing;
    private CancellationTokenSource? _searchCts;

    /// <param name="current">The app's details as shown now (winget's and the icon list's with the technician's laid over), for the placeholders.</param>
    public EditDetailsViewModel(CatalogApp app, string appName, AppMetadata? current, AppDetails existing, CatalogMetadata? metadata, ImageSource? currentIcon)
    {
        App = app;
        AppName = appName;
        _metadata = metadata;
        _existing = existing;
        _publisher = existing.Publisher ?? "";
        _description = existing.Description ?? "";
        _homepage = existing.Homepage ?? "";
        PublisherPlaceholder = Placeholder(current?.Publisher, existing.Publisher, "e.g. Amazon Web Services");
        DescriptionPlaceholder = Placeholder(current?.Description, existing.Description, "One or two sentences on what the software is for.");
        HomepagePlaceholder = Placeholder(current?.Homepage, existing.Homepage, "https://");
        DefaultIcon = existing.HasIcon ? null : currentIcon;
        if (existing.IconKey is not null) { _iconChoice = IconChoice.ListKey; _iconKey = existing.IconKey; }
        else if (existing.IconIsUrl) { _iconChoice = IconChoice.Url; _iconUrl = existing.Icon!; }
        else if (existing.Icon is not null) { _iconChoice = IconChoice.File; _iconFile = existing.Icon; _iconFileIsImport = false; }
        else _iconChoice = IconChoice.Default;
        IconPreview = existing.HasIcon ? currentIcon : null;
        // Where the icon comes from without a choice here (the kept record says, unless the kept icon is itself a choice).
        _defaultOrigin = current?.IconOrigin is { } origin && !origin.StartsWith(DetailsStore.ChosenOrigin, StringComparison.Ordinal) ? origin : null;
        DefaultIconText = existing.HasIcon
            ? (_defaultOrigin is not null ? $"Without a choice here the icon would come from the {_defaultOrigin}." : "Without a choice here the app would have no icon.")
            : "";
        _ = SearchAsync();
    }

    private static string Placeholder(string? shown, string? own, string fallback)
        => shown is not null && shown != own ? $"Now: {shown}" : fallback;

    public CatalogApp App { get; }
    public string AppName { get; }
    public string Title => $"Details of {AppName}";
    public string Intro => "What the Catalog and the Apps view show for this app, and the icon its Intune app gets. A field left empty keeps what winget's package or the icon list give.";

    // ---- text ----
    [ObservableProperty] private string _publisher;
    [ObservableProperty] private string _description;
    [ObservableProperty] private string _homepage;
    public string PublisherPlaceholder { get; }
    public string DescriptionPlaceholder { get; }
    public string HomepagePlaceholder { get; }

    // ---- icon ----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IconText), nameof(IsDefaultIcon), nameof(HasOwnIcon))]
    private IconChoice _iconChoice;

    /// <summary>The file picked with Browse (a path to import), or the catalog-relative path already saved.</summary>
    [ObservableProperty][NotifyPropertyChangedFor(nameof(IconText))] private string? _iconFile;
    private bool _iconFileIsImport;
    [ObservableProperty][NotifyPropertyChangedFor(nameof(IconText))] private string? _iconKey;
    [ObservableProperty][NotifyPropertyChangedFor(nameof(IconText))] private string _iconUrl = "";
    [ObservableProperty][NotifyPropertyChangedFor(nameof(HasIconPreview))] private ImageSource? _iconPreview;
    public bool HasIconPreview => IconPreview is not null;

    /// <summary>The icon shown when nothing is chosen here (winget's or the icon list's), for the Default row.</summary>
    public ImageSource? DefaultIcon { get; }
    private readonly string? _defaultOrigin;
    public string DefaultIconText { get; }
    public bool IsDefaultIcon => IconChoice == IconChoice.Default;
    public bool HasOwnIcon => IconChoice != IconChoice.Default;

    public string IconText => IconChoice switch
    {
        IconChoice.File => _iconFileIsImport ? $"File: {Path.GetFileName(IconFile)} (copied under the catalog on save)" : $"File under the catalog: {IconFile}",
        IconChoice.ListKey => $"Icon list entry: {IconKey}",
        IconChoice.Url => string.IsNullOrWhiteSpace(IconUrl) ? "Address: type an http(s) address below" : $"Address: {IconUrl}",
        _ => _defaultOrigin is not null ? $"Default: from the {_defaultOrigin}" : "Default: none (winget's manifest and the icon list name no icon for this app)",
    };

    [ObservableProperty] private string? _error;

    /// <summary>Pick an image file (png, jpg, ico, bmp, gif); it is copied under the catalog when the dialog is saved.</summary>
    [RelayCommand]
    private void BrowseIcon()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = $"Icon for {AppName}",
            Filter = "Images|*.png;*.jpg;*.jpeg;*.ico;*.bmp;*.gif|All files|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog() != true) return;
        UseFile(dialog.FileName);
    }

    /// <summary>A dropped or browsed file: previewed now, copied on save. Not an image: an error line, nothing changes.</summary>
    public void UseFile(string path)
    {
        var preview = CatalogMetadata.PreviewFile(path);
        if (preview is null) { Error = $"{Path.GetFileName(path)} is not an image AlwaysBlue can read (PNG, JPEG, ICO, BMP or GIF)."; return; }
        Error = null;
        IconFile = path;
        _iconFileIsImport = true;
        IconChoice = IconChoice.File;
        IconPreview = preview;
    }

    /// <summary>Back to winget's icon or the icon list's.</summary>
    [RelayCommand]
    private void UseDefaultIcon()
    {
        IconChoice = IconChoice.Default;
        IconPreview = DefaultIcon;
        Error = null;
    }

    /// <summary>Take an entry of the icon list.</summary>
    [RelayCommand]
    private void UseListHit(IconListHit? hit)
    {
        if (hit is null) return;
        IconKey = hit.Key;
        IconChoice = IconChoice.ListKey;
        IconPreview = hit.Icon;
        Error = null;
        if (IconPreview is null) _ = PreviewAsync(hit.Key, hit.Url);
    }

    /// <summary>Use the address typed in the Address box.</summary>
    [RelayCommand]
    private void UseUrl()
    {
        var url = IconUrl.Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp))
        {
            Error = "An icon address starts with https:// or http://. For a file on this PC or a share, use Browse.";
            return;
        }
        Error = null;
        IconUrl = url;
        IconChoice = IconChoice.Url;
        IconPreview = null;
        _ = PreviewAsync("url", url);
    }

    private async Task PreviewAsync(string key, string url)
    {
        if (_metadata is null) return;
        try
        {
            var image = await _metadata.PreviewIconAsync(key, url).ConfigureAwait(true);
            if (image is null) { Error = $"The icon at {url} could not be downloaded or is not an image ({_metadata.Service.Icons.LastError})."; return; }
            if ((IconChoice == IconChoice.ListKey && IconKey == key) || (IconChoice == IconChoice.Url && IconUrl == url)) IconPreview = image;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Error = ex.Message; }
    }

    // ---- the icon list search ----
    [ObservableProperty] private string _search = "";
    public ObservableCollection<IconListHit> Hits { get; } = new();
    [ObservableProperty] private string _searchStatus = "";

    partial void OnSearchChanged(string value) => _ = SearchAsync();

    private async Task SearchAsync()
    {
        _searchCts?.Cancel();
        var cts = _searchCts = new CancellationTokenSource();
        try { await Task.Delay(200, cts.Token).ConfigureAwait(true); } catch (OperationCanceledException) { return; }
        if (_metadata is null) { SearchStatus = "Metadata is off (Metadata.Enabled), so there is no icon list to search."; return; }
        var query = Search.Trim();
        if (query.Length == 0 && App.Name is { Length: > 0 } name) query = IconDatabase.Normalize(name).Split('-')[0];
        var hits = _metadata.SearchIconList(query);
        if (cts.IsCancellationRequested) return;
        Hits.Clear();
        foreach (var (key, url) in hits) Hits.Add(new IconListHit(key, url, LoadHitAsync));
        var total = _metadata.Service.IconDb.Current?.Count ?? 0;
        SearchStatus = total == 0 ? "The icon list has not been read yet."
            : hits.Count == 0 ? $"Nothing in the icon list matches '{query}'. Try another word, or Browse to a file."
            : hits.Count >= 60 ? $"The first 60 of the list's {total:n0} entries that match '{query}'; type more to narrow it."
            : $"{hits.Count} of the list's {total:n0} entries match '{query}'.";
    }

    private async Task LoadHitAsync(IconListHit hit)
    {
        if (_metadata is null) return;
        try
        {
            var image = await _metadata.PreviewIconAsync(hit.Key, hit.Url).ConfigureAwait(true);
            if (image is not null) hit.Icon = image;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { AppLogger.Warn($"Catalog: icon list preview {hit.Key}: {ex.Message}"); }
    }

    // ---- save ----

    /// <summary>The details as the dialog has them, and the file to import (null when none was picked).</summary>
    public (AppDetails Details, string? ImportFile) Result()
    {
        string? icon = null, key = null, import = null;
        switch (IconChoice)
        {
            case IconChoice.File:
                if (_iconFileIsImport) import = IconFile; else icon = IconFile;
                break;
            case IconChoice.ListKey: key = IconKey; break;
            case IconChoice.Url: icon = IconUrl.Trim(); break;
        }
        var details = new AppDetails(Trim(Publisher), Trim(Description), Trim(Homepage), icon, key, _existing.Updated);
        return (details, import);
    }

    private static string? Trim(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>Writes the details; false with <see cref="Error"/> set when they could not be saved.</summary>
    public bool Save()
    {
        if (_metadata is null) { Error = "Metadata is off (Metadata.Enabled in alwaysblue.json), so details cannot be saved."; return false; }
        var (details, import) = Result();
        if (!string.IsNullOrWhiteSpace(details.Homepage) && !Uri.TryCreate(details.Homepage, UriKind.Absolute, out _))
        {
            Error = "The homepage is not an address (https://...).";
            return false;
        }
        try
        {
            _metadata.SaveDetails(App, details, import);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or InvalidOperationException or ArgumentException)
        {
            Error = $"The details could not be saved: {ex.Message}";
            return false;
        }
    }
}
