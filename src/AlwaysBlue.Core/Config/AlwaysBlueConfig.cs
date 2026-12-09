// AlwaysBlue.Core: the per-runner configuration (alwaysblue.json). Mirrors
// Wrapp's defaults.local.json for tenants, sites and domains so the values a
// technician already has can be pasted across. Secrets are never values here,
// only references ("secret:<name>") resolved at run start.
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AlwaysBlue.Config;

public sealed class AlwaysBlueConfig
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    // Declared first so a file the GUI saves keeps its editor hint and notes at the top.
    [JsonPropertyName("$schema")] public string? Schema { get; set; }
    [JsonPropertyName("_comment")] public JsonElement? Comment { get; set; }

    public PathsConfig Paths { get; set; } = new();
    public FeaturesConfig Features { get; set; } = new();
    public SchedulingConfig Scheduling { get; set; } = new();
    public List<TenantConfig> Tenants { get; set; } = new();
    public List<SiteConfig> Sites { get; set; } = new();
    public List<DomainConfig> Domains { get; set; } = new();
    public List<RingConfig> Rings { get; set; } = new();
    public SmtpConfig Smtp { get; set; } = new();
    public SecretsConfig Secrets { get; set; } = new();
    public LoggingConfig Logging { get; set; } = new();
    public NotifyDefaults Notifications { get; set; } = new();

    /// <summary>Wrapp settings AlwaysBlue mirrors when it builds bundles (the Wrapp GUI keeps them in its own settings).</summary>
    public WrappConfig Wrapp { get; set; } = new();
    public ProxyConfig Proxy { get; set; } = new();
    public SigningConfig Signing { get; set; } = new();
    public RetentionConfig Retention { get; set; } = new();

    /// <summary>Where the Catalog's descriptions, icons and winget package list come from.</summary>
    public MetadataConfig Metadata { get; set; } = new();

    /// <summary>"secret:&lt;name&gt;" reference exported as GITHUB_TOKEN for Evergreen's GitHub calls.</summary>
    public string? GitHubToken { get; set; }

    /// <summary>Where this config was loaded from; null when defaults are in effect.</summary>
    [JsonIgnore] public string? ConfigPath { get; private set; }

    // -----------------------------------------------------------------------
    // Loading
    // -----------------------------------------------------------------------

    /// <summary>
    /// Finds and loads alwaysblue.json: explicit path, then ALWAYSBLUE_CONFIG,
    /// then the current directory, then the repository root (dev), then
    /// %ProgramData%\AlwaysBlue. Missing everywhere = defaults.
    /// </summary>
    public static AlwaysBlueConfig Load(string? explicitPath = null)
    {
        var path = explicitPath ?? FindConfigFile();
        AlwaysBlueConfig cfg;
        if (path is not null && File.Exists(path))
        {
            cfg = JsonSerializer.Deserialize<AlwaysBlueConfig>(File.ReadAllText(path), JsonOptions)
                  ?? throw new InvalidOperationException($"Config file is empty: {path}");
            cfg.ConfigPath = Path.GetFullPath(path);
        }
        else if (explicitPath is not null)
        {
            throw new FileNotFoundException("Config file not found", explicitPath);
        }
        else
        {
            cfg = new AlwaysBlueConfig();
        }
        cfg.Paths.Resolve(cfg.ConfigPath is null ? null : Path.GetDirectoryName(cfg.ConfigPath));
        return cfg;
    }

    public static string? FindConfigFile()
    {
        var candidates = new List<string>();
        var env = Environment.GetEnvironmentVariable("ALWAYSBLUE_CONFIG");
        if (!string.IsNullOrWhiteSpace(env)) candidates.Add(env);
        candidates.Add(Path.Combine(Directory.GetCurrentDirectory(), "alwaysblue.json"));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "alwaysblue.json"));
        var repo = RepoLocator.FindRepoRoot();
        if (repo is not null) candidates.Add(Path.Combine(repo, "alwaysblue.json"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AlwaysBlue", "alwaysblue.json"));
        return candidates.FirstOrDefault(File.Exists);
    }

    public void Save(string path)
    {
        State.AtomicFile.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
        ConfigPath = Path.GetFullPath(path);
    }

    public IReadOnlyList<string> Validate()
    {
        var issues = new List<string>();
        if (Features.ParallelDiscovery < 1 || Features.ParallelDiscovery > 32)
            issues.Add("Features.ParallelDiscovery must be between 1 and 32");
        if (!Scheduling.TryTick(out _)) issues.Add($"Scheduling.TickEvery '{Scheduling.TickEvery}' is not an ISO 8601 duration");
        if (Scheduling.MaxAppsPerRun < 1) issues.Add("Scheduling.MaxAppsPerRun must be at least 1");
        if (Scheduling.MinReleaseAgeDays is < 0 or > 365) issues.Add("Scheduling.MinReleaseAgeDays must be between 0 and 365");
        if (Scheduling.MaxRuntimeMinutes < 1) issues.Add("Scheduling.MaxRuntimeMinutes must be at least 1");
        if (Scheduling.StageTimeoutMinutes < 1) issues.Add("Scheduling.StageTimeoutMinutes must be at least 1");
        if (Retention.MinFreeSpaceGB < 0) issues.Add("Retention.MinFreeSpaceGB must be 0 or more");
        foreach (var t in Tenants)
        {
            if (string.IsNullOrWhiteSpace(t.Key)) issues.Add("A tenant has no Key (tenant id)");
            if (t.AuthFlow is "ClientSecret" && string.IsNullOrWhiteSpace(t.ClientSecret)) issues.Add($"Tenant {t.Key}: ClientSecret reference is required for AuthFlow ClientSecret");
            if (t.AuthFlow is "ClientCert" && string.IsNullOrWhiteSpace(t.CertThumbprint)) issues.Add($"Tenant {t.Key}: CertThumbprint is required for AuthFlow ClientCert");
            // Wrapp's validation refuses anything else, so every package for this tenant would fail; say so at startup.
            if (!string.IsNullOrWhiteSpace(t.CertThumbprint) && !System.Text.RegularExpressions.Regex.IsMatch(t.CertThumbprint.Trim(), "^[0-9A-Fa-f]{40}$"))
                issues.Add($"Tenant {t.Key}: CertThumbprint must be the certificate's 40-character hex thumbprint");
            if (t.AuthFlow is "ClientSecret" or "ClientCert" && string.IsNullOrWhiteSpace(t.ClientId)) issues.Add($"Tenant {t.Key}: ClientId is required for AuthFlow {t.AuthFlow}");
            if (t.AuthFlow is not ("Interactive" or "DeviceCode" or "ClientSecret" or "ClientCert" or "ManagedIdentity"))
                issues.Add($"Tenant {t.Key}: AuthFlow '{t.AuthFlow}' is not one of Interactive, DeviceCode, ClientSecret, ClientCert, ManagedIdentity");
        }
        foreach (var s in Sites)
            if (string.IsNullOrWhiteSpace(s.Key)) issues.Add("A site has no Key (site code)");
        if (Features.SignScripts && string.IsNullOrWhiteSpace(Signing.CertThumbprint))
            issues.Add("Features.SignScripts is on but Signing.CertThumbprint is not set");
        if (!string.IsNullOrWhiteSpace(Signing.CertThumbprint) && !System.Text.RegularExpressions.Regex.IsMatch(Signing.CertThumbprint.Trim(), "^[0-9A-Fa-f]{40}$"))
            issues.Add("Signing.CertThumbprint must be the certificate's 40-character hex thumbprint");
        if (!string.IsNullOrWhiteSpace(Proxy.Url) && !Uri.TryCreate(Proxy.Url, UriKind.Absolute, out _))
            issues.Add($"Proxy.Url '{Proxy.Url}' is not a URL");
        if (Metadata.RefreshHours < 1) issues.Add("Metadata.RefreshHours must be at least 1");
        if (Metadata.MetadataDays < 1) issues.Add("Metadata.MetadataDays must be at least 1");
        foreach (var (name, url) in new[] { ("Metadata.WinGetIndexUrl", Metadata.WinGetIndexUrl), ("Metadata.IconDatabaseUrl", Metadata.IconDatabaseUrl) })
        {
            // No icon list is the default.
            if (name == "Metadata.IconDatabaseUrl" && string.IsNullOrWhiteSpace(url)) continue;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeFile))
                issues.Add($"{name} '{url}' is not a URL");
        }
        if (Retention.KeepVersions < 1) issues.Add("Retention.KeepVersions must be at least 1");
        if (Retention.QuarantineDays < 1) issues.Add("Retention.QuarantineDays must be at least 1");
        if (Logging.RetentionDays < 1) issues.Add("Logging.RetentionDays must be at least 1");
        return issues;
    }

    /// <summary>
    /// What stops this configuration from running unattended (the service has no desktop): with Publish on, every
    /// tenant must sign in without a person (ClientCert, ClientSecret or ManagedIdentity). Empty when it can.
    /// </summary>
    public IReadOnlyList<string> UnattendedIssues()
    {
        var issues = new List<string>();
        if (!Features.Publish) return issues;
        foreach (var t in Tenants)
            if (t.AuthFlow is "Interactive" or "DeviceCode")
                issues.Add($"Tenant {t.Key}{(string.IsNullOrWhiteSpace(t.Name) ? "" : $" ({t.Name})")} signs in with {t.AuthFlow}, which needs a person at the desktop: use ClientCert, ClientSecret or ManagedIdentity, or turn Features.Publish off");
        return issues;
    }
}

public sealed class PathsConfig
{
    /// <summary>Root for State/, Work/ and Logs/. Default: %LOCALAPPDATA%\AlwaysBlue\data of whoever runs it, so a service
    /// (another account) needs this set to a shared folder that the GUI's config names too.</summary>
    public string? DataRoot { get; set; }

    /// <summary>Folder of catalog/&lt;Name&gt;.json files. Default: &lt;repo&gt;\catalog in dev, &lt;DataRoot&gt;\catalog otherwise.</summary>
    public string? CatalogPath { get; set; }

    /// <summary>Folder of built-in template bundles. Default: &lt;repo&gt;\templates\bundles.</summary>
    public string? TemplatesPath { get; set; }

    /// <summary>Evergreen module folder (the one with Evergreen.psd1) or null to import by name from PSModulePath.</summary>
    public string? EvergreenModulePath { get; set; }

    /// <summary>Evergreen apps cache (Apps/ and Manifests/). Exported as EVERGREEN_APPS_PATH. Default: %LOCALAPPDATA%\Evergreen.</summary>
    public string? EvergreenAppsPath { get; set; }

    /// <summary>AlwaysBlue.Apps module folder. Default: &lt;repo&gt;\modules\AlwaysBlue.Apps or &lt;exe&gt;\modules\AlwaysBlue.Apps.</summary>
    public string? AlwaysBlueAppsModulePath { get; set; }

    /// <summary>AlwaysBlue.Pipeline module folder (the stage cmdlets). Default: &lt;repo&gt;\modules\AlwaysBlue.Pipeline or &lt;exe&gt;\modules\AlwaysBlue.Pipeline.</summary>
    public string? AlwaysBluePipelineModulePath { get; set; }

    /// <summary>AlwaysBlue.Sources.WinGet module folder (Get-AlwaysBlueWinGetVersion). Default: &lt;repo&gt;\modules\AlwaysBlue.Sources.WinGet or &lt;exe&gt;\modules\AlwaysBlue.Sources.WinGet.</summary>
    public string? AlwaysBlueWinGetModulePath { get; set; }

    /// <summary>AlwaysBlue.Sources.Chocolatey module folder (Get-AlwaysBlueChocolateyVersion). Default: &lt;repo&gt;\modules\AlwaysBlue.Sources.Chocolatey or &lt;exe&gt;\modules\AlwaysBlue.Sources.Chocolatey.</summary>
    public string? AlwaysBlueChocolateyModulePath { get; set; }

    /// <summary>AlwaysBlue.Sources.Store module folder (Get-AlwaysBlueStoreApp). Default: &lt;repo&gt;\modules\AlwaysBlue.Sources.Store or &lt;exe&gt;\modules\AlwaysBlue.Sources.Store.</summary>
    public string? AlwaysBlueStoreModulePath { get; set; }

    /// <summary>Wrapp.Packager module folder. Default: searched (next to the exe, the Wrapp install, PSModulePath).</summary>
    public string? WrappPackagerModulePath { get; set; }

    /// <summary>Wrapp's Appease scaffold folder (Appease.ps1, DetectScript.ps1) that built-in templates take their framework
    /// scripts from. Default: next to the Wrapp.Packager module (wrappmodulesppease-template) or the Wrapp install root.</summary>
    public string? WrappFrameworkPath { get; set; }

    /// <summary>Wrapp's PSADT v4 scaffold folder (Invoke-AppDeployToolkit.ps1, PSAppDeployToolkit\) for the psadt-v4 built-in
    /// template. Default: the psadt-template folder beside WrappFrameworkPath.</summary>
    public string? WrappPsadtFrameworkPath { get; set; }

    /// <summary>Folder of mail templates (&lt;Event&gt;.html and .txt) that override the module's own. Null = the module's.</summary>
    public string? MailTemplatesPath { get; set; }

    [JsonIgnore] public string ResolvedDataRoot { get; private set; } = string.Empty;
    [JsonIgnore] public string ResolvedCatalogPath { get; private set; } = string.Empty;
    [JsonIgnore] public string ResolvedTemplatesPath { get; private set; } = string.Empty;
    [JsonIgnore] public string? ResolvedEvergreenModulePath { get; private set; }
    [JsonIgnore] public string ResolvedEvergreenAppsPath { get; private set; } = string.Empty;
    [JsonIgnore] public string? ResolvedAlwaysBlueAppsModulePath { get; private set; }
    [JsonIgnore] public string? ResolvedAlwaysBluePipelineModulePath { get; private set; }
    [JsonIgnore] public string? ResolvedAlwaysBlueWinGetModulePath { get; private set; }
    [JsonIgnore] public string? ResolvedAlwaysBlueChocolateyModulePath { get; private set; }
    [JsonIgnore] public string? ResolvedAlwaysBlueStoreModulePath { get; private set; }
    [JsonIgnore] public string? ResolvedWrappPackagerModulePath { get; private set; }
    [JsonIgnore] public string? ResolvedWrappFrameworkPath { get; private set; }
    [JsonIgnore] public string? ResolvedWrappPsadtFrameworkPath { get; private set; }
    [JsonIgnore] public string? ResolvedMailTemplatesPath { get; private set; }
    [JsonIgnore] public string? RepoRoot { get; private set; }

    public string StatePath => Path.Combine(ResolvedDataRoot, "State");
    public string WorkPath => Path.Combine(ResolvedDataRoot, "Work");
    public string LogsPath => Path.Combine(ResolvedDataRoot, "Logs");
    /// <summary>Source manifests cached between runs (winget-pkgs files by version folder). Safe to delete.</summary>
    public string SourceCachePath => Path.Combine(ResolvedDataRoot, "Cache");
    /// <summary>The winget package index, the icon database and one metadata record per app. Safe to delete.</summary>
    public string MetadataCachePath => Path.Combine(ResolvedDataRoot, "CachedMetadata");
    /// <summary>Downloaded app icons, one file per app with its source URL beside it. Safe to delete.</summary>
    public string MediaCachePath => Path.Combine(ResolvedDataRoot, "CachedMedia");

    internal void Resolve(string? configDir)
    {
        RepoRoot = RepoLocator.FindRepoRoot();
        string Abs(string p) => Path.IsPathRooted(p) ? p : Path.GetFullPath(Path.Combine(configDir ?? Directory.GetCurrentDirectory(), p));

        ResolvedDataRoot = DataRoot is not null
            ? Abs(Environment.ExpandEnvironmentVariables(DataRoot))
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AlwaysBlue", "data");

        ResolvedCatalogPath = CatalogPath is not null ? Abs(Environment.ExpandEnvironmentVariables(CatalogPath))
            : RepoRoot is not null ? Path.Combine(RepoRoot, "catalog")
            : Path.Combine(ResolvedDataRoot, "catalog");

        ResolvedTemplatesPath = TemplatesPath is not null ? Abs(Environment.ExpandEnvironmentVariables(TemplatesPath))
            : RepoRoot is not null ? Path.Combine(RepoRoot, "templates", "bundles")
            : Path.Combine(AppContext.BaseDirectory, "templates", "bundles");

        ResolvedEvergreenModulePath = EvergreenModulePath is not null ? Abs(Environment.ExpandEnvironmentVariables(EvergreenModulePath))
            : FirstExisting(
                RepoRoot is null ? null : Path.Combine(RepoRoot, "reference", "evergreen-module", "Evergreen"),
                Path.Combine(AppContext.BaseDirectory, "modules", "Evergreen"));

        var envApps = Environment.GetEnvironmentVariable("EVERGREEN_APPS_PATH");
        ResolvedEvergreenAppsPath = EvergreenAppsPath is not null ? Abs(Environment.ExpandEnvironmentVariables(EvergreenAppsPath))
            : !string.IsNullOrWhiteSpace(envApps) ? envApps
            : FirstExisting(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Evergreen"),
                RepoRoot is null ? null : Path.Combine(RepoRoot, "reference", "evergreen-apps"))
              ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Evergreen");

        ResolvedAlwaysBlueAppsModulePath = AlwaysBlueAppsModulePath is not null ? Abs(Environment.ExpandEnvironmentVariables(AlwaysBlueAppsModulePath))
            : FirstExisting(
                RepoRoot is null ? null : Path.Combine(RepoRoot, "modules", "AlwaysBlue.Apps"),
                Path.Combine(AppContext.BaseDirectory, "modules", "AlwaysBlue.Apps"));

        ResolvedAlwaysBluePipelineModulePath = AlwaysBluePipelineModulePath is not null ? Abs(Environment.ExpandEnvironmentVariables(AlwaysBluePipelineModulePath))
            : FirstExisting(
                RepoRoot is null ? null : Path.Combine(RepoRoot, "modules", "AlwaysBlue.Pipeline"),
                Path.Combine(AppContext.BaseDirectory, "modules", "AlwaysBlue.Pipeline"));

        ResolvedAlwaysBlueWinGetModulePath = AlwaysBlueWinGetModulePath is not null ? Abs(Environment.ExpandEnvironmentVariables(AlwaysBlueWinGetModulePath))
            : FirstExisting(
                RepoRoot is null ? null : Path.Combine(RepoRoot, "modules", "AlwaysBlue.Sources.WinGet"),
                Path.Combine(AppContext.BaseDirectory, "modules", "AlwaysBlue.Sources.WinGet"));

        ResolvedAlwaysBlueChocolateyModulePath = AlwaysBlueChocolateyModulePath is not null ? Abs(Environment.ExpandEnvironmentVariables(AlwaysBlueChocolateyModulePath))
            : FirstExisting(
                RepoRoot is null ? null : Path.Combine(RepoRoot, "modules", "AlwaysBlue.Sources.Chocolatey"),
                Path.Combine(AppContext.BaseDirectory, "modules", "AlwaysBlue.Sources.Chocolatey"));

        ResolvedAlwaysBlueStoreModulePath = AlwaysBlueStoreModulePath is not null ? Abs(Environment.ExpandEnvironmentVariables(AlwaysBlueStoreModulePath))
            : FirstExisting(
                RepoRoot is null ? null : Path.Combine(RepoRoot, "modules", "AlwaysBlue.Sources.Store"),
                Path.Combine(AppContext.BaseDirectory, "modules", "AlwaysBlue.Sources.Store"));

        ResolvedWrappPackagerModulePath = WrappPackagerModulePath is not null ? Abs(Environment.ExpandEnvironmentVariables(WrappPackagerModulePath))
            : FirstExisting(
                Path.Combine(AppContext.BaseDirectory, "modules", "Wrapp.Packager"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WrappApp", "current", "modules", "Wrapp.Packager"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Wrapp", "modules", "Wrapp.Packager"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "wrapp", "modules", "Wrapp.Packager"));

        var modulesDir = ResolvedWrappPackagerModulePath is null ? null : Path.GetDirectoryName(ResolvedWrappPackagerModulePath.TrimEnd(Path.DirectorySeparatorChar));
        ResolvedWrappFrameworkPath = WrappFrameworkPath is not null ? Abs(Environment.ExpandEnvironmentVariables(WrappFrameworkPath))
            : FirstExisting(
                modulesDir is null ? null : Path.Combine(modulesDir, "appease-template"),
                modulesDir is null ? null : Path.Combine(Path.GetDirectoryName(modulesDir) ?? modulesDir, "appease-template"));

        var frameworkParent = ResolvedWrappFrameworkPath is null ? null : Path.GetDirectoryName(ResolvedWrappFrameworkPath.TrimEnd(Path.DirectorySeparatorChar));
        ResolvedWrappPsadtFrameworkPath = WrappPsadtFrameworkPath is not null ? Abs(Environment.ExpandEnvironmentVariables(WrappPsadtFrameworkPath))
            : FirstExisting(
                frameworkParent is null ? null : Path.Combine(frameworkParent, "psadt-template"),
                modulesDir is null ? null : Path.Combine(modulesDir, "psadt-template"));

        ResolvedMailTemplatesPath = MailTemplatesPath is not null ? Abs(Environment.ExpandEnvironmentVariables(MailTemplatesPath)) : null;
    }

    private static string? FirstExisting(params string?[] paths)
        => paths.FirstOrDefault(p => p is not null && Directory.Exists(p));
}

public sealed class FeaturesConfig
{
    public bool Publish { get; set; } = true;
    public bool Notify { get; set; } = true;
    public bool DryRun { get; set; }
    public int ParallelDiscovery { get; set; } = 4;
    public bool SignScripts { get; set; }
}

/// <summary>Outbound proxy for downloads and vendor APIs. Null Url = the system proxy.</summary>
public sealed class ProxyConfig
{
    /// <summary>http://proxy.corp.example:8080; exported as HTTPS_PROXY and HTTP_PROXY for the PowerShell host.</summary>
    public string? Url { get; set; }
    /// <summary>Hosts that bypass the proxy; exported as NO_PROXY.</summary>
    public List<string> Bypass { get; set; } = new();
}

/// <summary>
/// The Catalog's metadata: the winget package index (every winget package, for listing and search), the winget
/// manifests' descriptions and icons, and the organisation's own icon list (catalog\_icons.json, or one named here). Each list is downloaded
/// at most once per <see cref="RefreshHours"/>; without internet access the last copy is used. Nothing here affects runs.
/// </summary>
public sealed class MetadataConfig
{
    /// <summary>False = no downloads at all: no winget rows in the Catalog, no icons, no descriptions.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>winget's pre-built package index (a signed MSIX holding a SQLite database), the one winget itself reads.</summary>
    public string WinGetIndexUrl { get; set; } = "https://cdn.winget.microsoft.com/cache/source2.msix";

    /// <summary>
    /// An icon list to download (http(s) or a file share; the screenshot-database-v2.json format), for apps whose
    /// winget manifest has no icon. Empty, the default: the catalog folder's own _icons.json is read instead, and
    /// nothing is downloaded.
    /// </summary>
    public string IconDatabaseUrl { get; set; } = "";

    /// <summary>Hours before the index and the icon database are checked again (an unchanged file is not downloaded again).</summary>
    public int RefreshHours { get; set; } = 24;

    /// <summary>Days before an app's description and icon are read again.</summary>
    public int MetadataDays { get; set; } = 7;
}

/// <summary>Code signing for the scripts AlwaysBlue generates (used when Features.SignScripts is on).</summary>
public sealed class SigningConfig
{
    /// <summary>Thumbprint of a code-signing certificate in CurrentUser\My or LocalMachine\My with a usable private key.</summary>
    public string? CertThumbprint { get; set; }
    public string? TimestampServer { get; set; } = "http://timestamp.digicert.com";
}

/// <summary>What the work folders keep. Applied after every run; nothing of the current version is ever removed.</summary>
public sealed class RetentionConfig
{
    /// <summary>Downloads, bundles and packages kept per app, newest first (the current version always counts as one).</summary>
    public int KeepVersions { get; set; } = 3;
    /// <summary>Days a quarantined download is kept for inspection.</summary>
    public int QuarantineDays { get; set; } = 30;
    /// <summary>A download is not started when it would leave the data root's drive with less than this (GB); the health check warns below it. 0 = no check.</summary>
    public int MinFreeSpaceGB { get; set; } = 5;
}

public sealed class SchedulingConfig
{
    /// <summary>How often the service looks for due apps (cheap: no run starts unless one is due). PT1M.</summary>
    public string TickEvery { get; set; } = "PT1M";

    /// <summary>
    /// Days a release must have been out before any app takes it (a site-wide stability guard). An app's own
    /// Source.MinReleaseAgeDays applies when it is larger. 0 = no global wait.
    /// </summary>
    public int MinReleaseAgeDays { get; set; }
    public int MaxAppsPerRun { get; set; } = 200;
    /// <summary>A run longer than this is stopped by the service, and its lock counts as stale for the next run.</summary>
    public int MaxRuntimeMinutes { get; set; } = 180;
    /// <summary>One stage of one app (a download, a wrap, a publish) longer than this is stopped and counts as a transient failure, so the slot retries it.</summary>
    public int StageTimeoutMinutes { get; set; } = 60;
    public string ProviderSyncEvery { get; set; } = "P7D";

    public bool TryTick(out TimeSpan tick) => Scheduling.ScheduleEvaluator.TryDuration(TickEvery, out tick);
}

public sealed class TenantConfig
{
    /// <summary>Tenant id (GUID). Same field name as Wrapp's IntuneTenants.</summary>
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string AuthFlow { get; set; } = "ClientCert";
    public string? ClientId { get; set; }
    public string? CertThumbprint { get; set; }
    /// <summary>"secret:&lt;name&gt;" reference, never a value.</summary>
    public string? ClientSecret { get; set; }
    public string? Domain { get; set; }
    /// <summary>
    /// Wrapp's legacy output root: the folder Wrapp writes this tenant's .intunewin files under (Company\Name\Version
    /// inside it) when a bundle names no output folder. Not the IntuneWinAppUtil tool. AlwaysBlue's own packages go
    /// to the data folder's Work\Output, and bundles AlwaysBlue prepares name that folder.
    /// </summary>
    public string? IntuneWinPath { get; set; }
    /// <summary>Wrapp's tenant defaults for new apps: x64, x86, arm64, x64_x86 ...</summary>
    public string? Architecture { get; set; }
    /// <summary>Wrapp's MinimumSupportedWindowsRelease for new apps (e.g. W10_21H2); empty = Wrapp's default.</summary>
    public string? MinimumSupportedWindowsRelease { get; set; }
    public List<string> ScopeTags { get; set; } = new();
}

public sealed class SiteConfig
{
    public string Key { get; set; } = string.Empty;
    public string? SmsProvider { get; set; }
    public string AppFolder { get; set; } = string.Empty;
    /// <summary>Distribution point groups the content goes to (Wrapp's SCCMSite.DeploymentGroups; Wrapp requires at least one).</summary>
    public List<string> DeploymentGroups { get; set; } = new();
    public List<string> EvaluationCollections { get; set; } = new();
}

public sealed class DomainConfig
{
    public string Key { get; set; } = string.Empty;
    public string IsDistPath { get; set; } = string.Empty;
    public string AppFolder { get; set; } = string.Empty;
    public string TagFolder { get; set; } = string.Empty;
}

public sealed class RingConfig
{
    public string Name { get; set; } = string.Empty;
    public string? IntuneGroup { get; set; }
    public string? ConfigMgrCollection { get; set; }
    public string Intent { get; set; } = "required";
}

public sealed class SmtpConfig
{
    public string? Host { get; set; }
    public int Port { get; set; } = 25;
    public bool UseStartTls { get; set; } = true;
    public string? From { get; set; }
    public string? Credential { get; set; }
}

public sealed class SecretsConfig
{
    /// <summary>SecretManagement (default), Dpapi, CredMan, Environment.</summary>
    public string Provider { get; set; } = "SecretManagement";
    public string? Vault { get; set; }
}

public sealed class LoggingConfig
{
    public string Level { get; set; } = "Info";
    public int RetentionDays { get; set; } = 30;
    public List<string> SensitivePatterns { get; set; } = new();
    public bool EventLog { get; set; }
}

public sealed class NotifyDefaults
{
    public List<string> Owners { get; set; } = new();
    public List<string> Security { get; set; } = new();
    public bool RunSummary { get; set; } = true;
}

/// <summary>Finds the repository root (the folder holding AlwaysBlue.slnx) from the exe or the working directory, for dev-time defaults.</summary>
public static class RepoLocator
{
    public static string? FindRepoRoot()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var dir = new DirectoryInfo(start);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "AlwaysBlue.slnx")) || File.Exists(Path.Combine(dir.FullName, "AlwaysBlue.sln")))
                    return dir.FullName;
                dir = dir.Parent;
            }
        }
        return null;
    }
}

/// <summary>Wrapp settings AlwaysBlue mirrors when it builds bundles.</summary>
public sealed class WrappConfig
{
    /// <summary>Wrapp's {{TagFolder}}: where Appease logs and caches on the endpoint. Wrapp's own default.</summary>
    public string EndpointTagFolder { get; set; } = @"C:\Wrapp\Tag";

    /// <summary>Wrapp's {{LocalAppFolder}}: the endpoint's local app root. Wrapp's own default.</summary>
    public string EndpointLocalAppFolder { get; set; } = @"C:\Wrapp\Apps";
}
