// AlwaysBlue.Core: the icon a run gives the Wrapp bundle (Icon\<name>.png, so
// the Intune app shows it). Runs download no metadata: the icon is a file that
// is already here. First the one a technician picked for the app (a file under
// the catalog's _media, from _metadata.json); else what the Catalog last cached
// for the app, when it is a PNG or JPEG (Intune takes no other type). Nothing
// when neither exists: the bundle keeps whatever icon its template had.
using AlwaysBlue.Catalog;
using AlwaysBlue.Config;

namespace AlwaysBlue.Metadata;

/// <summary>An icon file for the bundle, and whether a technician chose it (then it replaces the template's).</summary>
public sealed record BundleIconFile(string Path, bool Chosen, string Origin);

public static class BundleIcon
{
    public static BundleIconFile? Resolve(AlwaysBlueConfig cfg, CatalogEntry entry)
    {
        var app = CatalogApps.FromPolicy(cfg, entry);
        var store = new DetailsStore(cfg.Paths.ResolvedCatalogPath);
        var details = store.Get(app.Source, app.App);

        // A file the technician picked (the GUI keeps it as a PNG under _media).
        var picked = store.IconFilePath(details);
        if (picked is not null && File.Exists(picked) && IsIntuneType(IconCache.MimeOf(picked)))
            return new BundleIconFile(picked, true, "chosen in the Catalog (" + details.Icon + ")");

        // What the Catalog cached for this app (a chosen key or address, winget's icon, or the icon list's).
        if (!cfg.Metadata.Enabled) return null;
        var cached = IconCache.FilePathUnder(cfg.Paths.MediaCachePath, app.Source, app.App);
        var mime = IconCache.MimeOf(cached);
        if (mime is null) return null;
        if (!IsIntuneType(mime)) return null;
        return new BundleIconFile(cached, details.HasIcon, details.HasIcon ? "chosen in the Catalog" : "the Catalog's icon");
    }

    private static bool IsIntuneType(string? mime) => mime is "image/png" or "image/jpeg";
}
