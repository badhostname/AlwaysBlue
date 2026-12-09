// AlwaysBlue.Core: an app policy's app as the Catalog names it (source, app or
// Package ID, the manifest's display name and vendor link), for the metadata
// service outside the GUI (the CLI's metadata command).
using System.Text.Json;
using AlwaysBlue.Catalog;
using AlwaysBlue.Config;

namespace AlwaysBlue.Metadata;

public static class CatalogApps
{
    /// <summary>
    /// The Catalog app a policy points at. An Evergreen or custom app takes its name and link from its manifest
    /// (Evergreen's apps folder, AlwaysBlue.Apps), falling back to the policy's display name.
    /// </summary>
    public static CatalogApp FromPolicy(AlwaysBlueConfig cfg, CatalogEntry entry)
    {
        var source = entry.Source.Provider.ToString();
        var app = entry.Source.App;
        string? folder = entry.Source.Provider switch
        {
            ProviderKind.Evergreen => cfg.Paths.ResolvedEvergreenAppsPath,
            ProviderKind.AlwaysBlue => cfg.Paths.ResolvedAlwaysBlueAppsModulePath,
            _ => null,
        };
        string? name = null, link = null;
        var manifest = folder is null ? null : Path.Combine(folder, "Manifests", app + ".json");
        if (manifest is not null && File.Exists(manifest))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(manifest), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                if (doc.RootElement.TryGetProperty("Name", out var n) && n.ValueKind == JsonValueKind.String) name = n.GetString();
                if (doc.RootElement.TryGetProperty("Source", out var s) && s.ValueKind == JsonValueKind.String) link = s.GetString();
            }
            catch (JsonException) { /* an unreadable manifest: the policy's names stand in */ }
        }
        return new CatalogApp(source, app, name ?? (string.IsNullOrWhiteSpace(entry.DisplayName) ? entry.Name : entry.DisplayName), link);
    }
}
