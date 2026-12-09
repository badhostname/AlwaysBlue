// AlwaysBlue.Core: where tenants, sites and domains come from. Wrapp keeps
// them in two places - the GUI's saved preferences and each bundle's
// Script\Config.json (IntuneTenant.<id>, SCCMSite.<code>, Domain.<fqdn>) -
// and AlwaysBlue mirrors that: alwaysblue.json is the saved list, and every
// bundle a policy uses carries its own. KnownEnvironment is the union, so the
// GUI's sign-in and the Settings editor see the tenants a run will meet even
// when alwaysblue.json has never heard of them.
using System.Text.Json;
using AlwaysBlue.Catalog;
using AlwaysBlue.State;

namespace AlwaysBlue.Config;

/// <summary>Where an entry was found: alwaysblue.json, or a bundle (its policy's name and the bundle path).</summary>
public sealed record EnvironmentSource(string Kind, string Name, string? Path)
{
    public const string ConfigKind = "config";
    public const string BundleKind = "bundle";
    public bool IsConfig => Kind == ConfigKind;
    public override string ToString() => IsConfig ? "alwaysblue.json" : $"bundle of {Name}";
}

public sealed class KnownTenant
{
    public required TenantConfig Tenant { get; init; }
    public List<EnvironmentSource> Sources { get; } = new();
    public bool InConfig => Sources.Any(s => s.IsConfig);
}

public sealed class KnownSite
{
    public required SiteConfig Site { get; init; }
    public List<EnvironmentSource> Sources { get; } = new();
    public bool InConfig => Sources.Any(s => s.IsConfig);
}

public sealed class KnownDomain
{
    public required DomainConfig Domain { get; init; }
    public List<EnvironmentSource> Sources { get; } = new();
    public bool InConfig => Sources.Any(s => s.IsConfig);
}

public sealed class KnownEnvironment
{
    public List<KnownTenant> Tenants { get; } = new();
    public List<KnownSite> Sites { get; } = new();
    public List<KnownDomain> Domains { get; } = new();
    /// <summary>Bundles that could not be read, with the reason (missing, unreadable, no Config.json).</summary>
    public List<string> Notes { get; } = new();

    /// <summary>The tenants a run of these policies will meet: the policy's own targets when it names any, else every tenant its bundles carry, else every configured tenant.</summary>
    public IReadOnlyList<TenantConfig> TenantsFor(CatalogEntry entry)
    {
        var named = entry.Publish.Intune.Tenants.Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
        if (named.Count > 0)
            return named.Select(id => Tenants.FirstOrDefault(t => string.Equals(t.Tenant.Key, id, StringComparison.OrdinalIgnoreCase))?.Tenant
                                      ?? new TenantConfig { Key = id, Name = id, AuthFlow = "Interactive" }).ToList();
        var fromBundles = Tenants.Where(t => t.Sources.Any(s => !s.IsConfig && string.Equals(s.Name, entry.Name, StringComparison.OrdinalIgnoreCase))).Select(t => t.Tenant).ToList();
        if (fromBundles.Count > 0) return fromBundles;
        return Tenants.Where(t => t.InConfig).Select(t => t.Tenant).ToList();
    }
}

/// <summary>Reads the environment sections of a Wrapp bundle's Script\Config.json.</summary>
public sealed class BundleEnvironmentEntries
{
    public List<TenantConfig> Tenants { get; } = new();
    public List<SiteConfig> Sites { get; } = new();
    public List<DomainConfig> Domains { get; } = new();
}

public static class BundleEnvironment
{
    public static string ConfigPath(string bundlePath) => Path.Combine(bundlePath, "Script", "Config.json");

    /// <summary>Reads a bundle's tenants, sites and domains; both Wrapp layouts (keyed objects and arrays). Throws when the file is missing or not JSON.</summary>
    public static BundleEnvironmentEntries Read(string bundlePath)
    {
        var result = new BundleEnvironmentEntries();
        using var doc = JsonDocument.Parse(File.ReadAllText(ConfigPath(bundlePath)), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var root = doc.RootElement;
        foreach (var (key, el) in Entries(root, "IntuneTenant", "IntuneTenants"))
        {
            result.Tenants.Add(new TenantConfig
            {
                Key = key,
                Name = Str(el, "Name") ?? Str(el, "Comment") ?? key,
                AuthFlow = Str(el, "AuthFlow") is { Length: > 0 } f ? f : "Interactive",
                ClientId = Str(el, "ClientID") ?? Str(el, "ClientId"),
                CertThumbprint = Str(el, "CertThumbprint"),
                Domain = Str(el, "Domain"),
                IntuneWinPath = Str(el, "IntuneWinPath"),
                Architecture = Str(el, "Architecture"),
                MinimumSupportedWindowsRelease = Str(el, "MinimumSupportedWindowsRelease"),
                ScopeTags = List(el, "ScopeTags"),
            });
        }
        foreach (var (key, el) in Entries(root, "SCCMSite", "SCCMSites"))
        {
            result.Sites.Add(new SiteConfig
            {
                Key = key,
                AppFolder = Str(el, "AppFolder") ?? string.Empty,
                DeploymentGroups = List(el, "DeploymentGroups"),
            });
        }
        foreach (var (key, el) in Entries(root, "Domain", "Domains"))
        {
            result.Domains.Add(new DomainConfig
            {
                Key = key,
                IsDistPath = Str(el, "IsDistPath") ?? Str(el, "isDistPath") ?? string.Empty,
                AppFolder = Str(el, "AppFolder") ?? string.Empty,
                TagFolder = Str(el, "TagFolder") ?? string.Empty,
            });
        }
        return result;
    }

    /// <summary>
    /// Everything the configuration and the policies' bundles know. Bundles that are missing are noted,
    /// never thrown. Entries are merged by key, case-insensitive; the configuration's values win, and a
    /// later source only fills fields the first one left empty.
    /// </summary>
    public static KnownEnvironment Collect(AlwaysBlueConfig cfg, IEnumerable<CatalogEntry> entries, IStateStore? state = null)
    {
        var known = new KnownEnvironment();
        var config = new EnvironmentSource(EnvironmentSource.ConfigKind, "alwaysblue.json", cfg.ConfigPath);
        foreach (var t in cfg.Tenants.Where(t => !string.IsNullOrWhiteSpace(t.Key))) AddTenant(known, t, config);
        foreach (var s in cfg.Sites.Where(s => !string.IsNullOrWhiteSpace(s.Key))) AddSite(known, s, config);
        foreach (var d in cfg.Domains.Where(d => !string.IsNullOrWhiteSpace(d.Key))) AddDomain(known, d, config);

        foreach (var e in entries)
        {
            foreach (var bundle in BundlesOf(e, state))
            {
                var source = new EnvironmentSource(EnvironmentSource.BundleKind, e.Name, bundle);
                BundleEnvironmentEntries read;
                try
                {
                    if (!File.Exists(ConfigPath(bundle))) { known.Notes.Add($"{e.Name}: no Script\\Config.json in {bundle}"); continue; }
                    read = Read(bundle);
                }
                catch (Exception ex) { known.Notes.Add($"{e.Name}: {bundle}: {ex.Message}"); continue; }
                foreach (var t in read.Tenants) AddTenant(known, t, source);
                foreach (var s in read.Sites) AddSite(known, s, source);
                foreach (var d in read.Domains) AddDomain(known, d, source);
            }
        }
        return known;
    }

    /// <summary>The bundles a policy draws its environment from: its template bundle and its newest prepared bundle.</summary>
    public static IReadOnlyList<string> BundlesOf(CatalogEntry e, IStateStore? state)
    {
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(e.Packaging.TemplateBundle))
        {
            var p = Environment.ExpandEnvironmentVariables(e.Packaging.TemplateBundle);
            if (Directory.Exists(p)) list.Add(p);
        }
        if (state is not null)
        {
            try
            {
                var newest = state.GetApp(e.Name).Versions.Values
                    .Where(v => v.BundlePath is not null && Directory.Exists(v.BundlePath))
                    .OrderByDescending(v => v.DiscoveredUtc).Select(v => v.BundlePath!).FirstOrDefault();
                if (newest is not null && !list.Contains(newest, StringComparer.OrdinalIgnoreCase)) list.Add(newest);
            }
            catch (Exception) { }
        }
        return list;
    }

    private static void AddTenant(KnownEnvironment known, TenantConfig t, EnvironmentSource source)
    {
        var existing = known.Tenants.FirstOrDefault(k => string.Equals(k.Tenant.Key, t.Key, StringComparison.OrdinalIgnoreCase));
        if (existing is null) { existing = new KnownTenant { Tenant = t }; known.Tenants.Add(existing); }
        else
        {
            var x = existing.Tenant;
            if (string.IsNullOrWhiteSpace(x.Name) || x.Name == x.Key) x.Name = t.Name;
            x.ClientId ??= t.ClientId; x.CertThumbprint ??= t.CertThumbprint; x.Domain ??= t.Domain;
            x.IntuneWinPath ??= t.IntuneWinPath; x.Architecture ??= t.Architecture; x.MinimumSupportedWindowsRelease ??= t.MinimumSupportedWindowsRelease;
            if (x.ScopeTags.Count == 0) x.ScopeTags = t.ScopeTags;
        }
        existing.Sources.Add(source);
    }

    private static void AddSite(KnownEnvironment known, SiteConfig s, EnvironmentSource source)
    {
        var existing = known.Sites.FirstOrDefault(k => string.Equals(k.Site.Key, s.Key, StringComparison.OrdinalIgnoreCase));
        if (existing is null) { existing = new KnownSite { Site = s }; known.Sites.Add(existing); }
        else
        {
            if (string.IsNullOrWhiteSpace(existing.Site.AppFolder)) existing.Site.AppFolder = s.AppFolder;
            if (existing.Site.DeploymentGroups.Count == 0) existing.Site.DeploymentGroups = s.DeploymentGroups;
        }
        existing.Sources.Add(source);
    }

    private static void AddDomain(KnownEnvironment known, DomainConfig d, EnvironmentSource source)
    {
        var existing = known.Domains.FirstOrDefault(k => string.Equals(k.Domain.Key, d.Key, StringComparison.OrdinalIgnoreCase));
        if (existing is null) { existing = new KnownDomain { Domain = d }; known.Domains.Add(existing); }
        else
        {
            if (string.IsNullOrWhiteSpace(existing.Domain.IsDistPath)) existing.Domain.IsDistPath = d.IsDistPath;
            if (string.IsNullOrWhiteSpace(existing.Domain.TagFolder)) existing.Domain.TagFolder = d.TagFolder;
        }
        existing.Sources.Add(source);
    }

    /// <summary>Keyed object ("IntuneTenant": { "<id>": {...}, "Comment": "..." }) or array ("IntuneTenants": [{ "Key": ... }]) entries.</summary>
    private static IEnumerable<(string Key, JsonElement Element)> Entries(JsonElement root, string keyedName, string arrayName)
    {
        if (root.ValueKind != JsonValueKind.Object) yield break;
        if (TryGet(root, keyedName, out var keyed) && keyed.ValueKind == JsonValueKind.Object)
            foreach (var p in keyed.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.Object) yield return (p.Name, p.Value);
        if (TryGet(root, arrayName, out var array) && array.ValueKind == JsonValueKind.Array)
            foreach (var el in array.EnumerateArray())
                if (el.ValueKind == JsonValueKind.Object && Str(el, "Key") is { Length: > 0 } key) yield return (key, el);
    }

    private static bool TryGet(JsonElement o, string name, out JsonElement value)
    {
        foreach (var p in o.EnumerateObject())
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) { value = p.Value; return true; }
        value = default;
        return false;
    }

    private static string? Str(JsonElement o, string name)
    {
        if (!TryGet(o, name, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.String => string.IsNullOrWhiteSpace(v.GetString()) ? null : v.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => v.ToString(),
            _ => null,
        };
    }

    private static List<string> List(JsonElement o, string name)
    {
        if (!TryGet(o, name, out var v)) return new List<string>();
        return v.ValueKind switch
        {
            JsonValueKind.Array => v.EnumerateArray().Select(x => x.ToString()).Where(x => !string.IsNullOrWhiteSpace(x)).ToList(),
            JsonValueKind.String when !string.IsNullOrWhiteSpace(v.GetString()) => new List<string> { v.GetString()! },
            _ => new List<string>(),
        };
    }
}
