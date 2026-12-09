// AlwaysBlue.Core: `AlwaysBlueService health` and the GUI's health card. Each check
// is a row: name, pass/fail, one line of detail. The Phase 0 exit gate.
using System.Security.Cryptography.X509Certificates;
using AlwaysBlue.Catalog;
using AlwaysBlue.Config;
using AlwaysBlue.Logging;
using AlwaysBlue.PowerShell;

namespace AlwaysBlue.Services;

public sealed record HealthItem(string Check, bool Ok, string Detail, bool Warning = false);

public static class HealthCheck
{
    /// <summary>The data root's drive against Retention.MinFreeSpaceGB; a share cannot be asked and passes with a note.</summary>
    internal static HealthItem FreeSpaceItem(string dataRoot, int minFreeGb)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(dataRoot));
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
                return new HealthItem("Free space", true, $"{dataRoot} is on a share; its free space is not checked here");
            var free = new DriveInfo(root).AvailableFreeSpace;
            var gb = free / 1024.0 / 1024 / 1024;
            var ok = minFreeGb <= 0 || gb >= minFreeGb;
            return new HealthItem("Free space", ok, $"{gb:0.0} GB free on {root}{(minFreeGb > 0 ? $" (downloads stop below {minFreeGb} GB, Retention.MinFreeSpaceGB)" : "")}", Warning: !ok);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new HealthItem("Free space", true, $"not checked: {ex.Message}", Warning: true);
        }
    }

    public static async Task<IReadOnlyList<HealthItem>> RunAsync(AlwaysBlueConfig cfg, IAbLog log, CancellationToken ct)
    {
        var items = new List<HealthItem>();
        var p = cfg.Paths;

        items.Add(new HealthItem("Config file", cfg.ConfigPath is not null, cfg.ConfigPath ?? "none found; defaults in effect", Warning: cfg.ConfigPath is null));
        var cfgIssues = cfg.Validate();
        items.Add(new HealthItem("Config valid", cfgIssues.Count == 0, cfgIssues.Count == 0 ? "ok" : string.Join("; ", cfgIssues)));

        try
        {
            Directory.CreateDirectory(p.ResolvedDataRoot);
            var probe = Path.Combine(p.ResolvedDataRoot, ".write-probe");
            File.WriteAllText(probe, DateTime.UtcNow.ToString("O"));
            File.Delete(probe);
            items.Add(new HealthItem("Data root writable", true, p.ResolvedDataRoot));
            // The service runs under its own account: a per-user data root means it would not see the GUI's state, and the reverse.
            var perUser = p.ResolvedDataRoot.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), StringComparison.OrdinalIgnoreCase);
            items.Add(new HealthItem("Data root shared", !perUser,
                perUser ? "inside this user's profile: the AlwaysBlue service (another account) would keep its own state and downloads; scripts\\Install-AlwaysBlueService.ps1 sets it to C:\\ProgramData\\AlwaysBlue\\data (or set Paths.DataRoot to another shared folder) before the service runs"
                        : "outside any user profile; the service and the GUI can share it", Warning: perUser));
        }
        catch (Exception ex)
        {
            items.Add(new HealthItem("Data root writable", false, $"{p.ResolvedDataRoot}: {ex.Message}"));
        }
        items.Add(FreeSpaceItem(p.ResolvedDataRoot, cfg.Retention.MinFreeSpaceGB));
        // The service has no desktop: with Publish on, every tenant must sign in without a person.
        var unattended = cfg.UnattendedIssues();
        items.Add(new HealthItem("Unattended sign-in", unattended.Count == 0,
            unattended.Count == 0
                ? cfg.Features.Publish ? $"{cfg.Tenants.Count} tenant(s) sign in without a person (the service can publish)" : "Publish is off, so no tenant sign-in is needed"
                : string.Join("; ", unattended),
            Warning: unattended.Count > 0));

        var catalog = new CatalogStore(p.ResolvedCatalogPath).LoadAll();
        var errors = catalog.Issues.Count(i => i.Severity == "Error");
        items.Add(new HealthItem("Catalog", errors == 0, $"{catalog.Entries.Count} valid entr{(catalog.Entries.Count == 1 ? "y" : "ies")} in {p.ResolvedCatalogPath}{(errors > 0 ? $", {errors} error(s)" : "")}"));

        var builtIns = Directory.Exists(p.ResolvedTemplatesPath)
            ? Directory.GetDirectories(p.ResolvedTemplatesPath).Where(d => File.Exists(Path.Combine(d, "template.json"))).Select(Path.GetFileName).ToList()
            : new List<string?>();
        items.Add(new HealthItem("Built-in templates", builtIns.Count > 0, builtIns.Count > 0 ? $"{string.Join(", ", builtIns)} in {p.ResolvedTemplatesPath}" : $"none in {p.ResolvedTemplatesPath}", Warning: builtIns.Count == 0));
        var framework = p.ResolvedWrappFrameworkPath;
        var frameworkOk = framework is not null && File.Exists(Path.Combine(framework, "Appease.ps1")) && File.Exists(Path.Combine(framework, "DetectScript.ps1"));
        items.Add(new HealthItem("Wrapp framework scripts", frameworkOk, frameworkOk ? framework! : $"Appease.ps1 and DetectScript.ps1 not found{(framework is null ? "" : $" in {framework}")}: built-in templates need Wrapp's appease-template (Paths.WrappFrameworkPath)", Warning: !frameworkOk));
        var psadt = p.ResolvedWrappPsadtFrameworkPath;
        var psadtOk = psadt is not null && File.Exists(Path.Combine(psadt, "Invoke-AppDeployToolkit.ps1")) && File.Exists(Path.Combine(psadt, "PSAppDeployToolkit", "PSAppDeployToolkit.psd1"));
        items.Add(new HealthItem("Wrapp PSADT scaffold", psadtOk, psadtOk ? psadt! : $"Invoke-AppDeployToolkit.ps1 and PSAppDeployToolkit\\ not found{(psadt is null ? "" : $" in {psadt}")}: the psadt-v4 template needs Wrapp's psadt-template (Paths.WrappPsadtFrameworkPath)", Warning: !psadtOk));

        if (cfg.Features.SignScripts)
        {
            var thumbprint = cfg.Signing.CertThumbprint?.Trim() ?? "";
            var cert = thumbprint.Length == 0 ? null : FindCertificate(thumbprint);
            var certOk = cert is { HasPrivateKey: true };
            items.Add(new HealthItem("Code-signing certificate", certOk,
                thumbprint.Length == 0 ? "Features.SignScripts is on but Signing.CertThumbprint is not set"
                : cert is null ? $"{thumbprint} not found in CurrentUser\\My or LocalMachine\\My"
                : !cert.HasPrivateKey ? $"{cert.Subject} ({cert.Store}) has no private key; scripts cannot be signed with it"
                : $"{cert.Subject} ({cert.Store}), expires {cert.NotAfter:yyyy-MM-dd}{(cert.NotAfter < DateTime.Now ? " - EXPIRED" : "")}"));
        }

        var egModule = p.ResolvedEvergreenModulePath;
        items.Add(new HealthItem("Evergreen module", egModule is null || File.Exists(Path.Combine(egModule, "Evergreen.psd1")), egModule ?? "by name from PSModulePath"));
        var egManifests = Directory.Exists(Path.Combine(p.ResolvedEvergreenAppsPath, "Manifests")) ? Directory.EnumerateFiles(Path.Combine(p.ResolvedEvergreenAppsPath, "Manifests"), "*.json").Count() : 0;
        // Empty on a new install, and not a failure there: the first run fills it with Update-Evergreen (EvergreenSync).
        var egFillable = !EvergreenSync.IsDevClone(cfg);
        items.Add(egManifests > 0
            ? new HealthItem("Evergreen apps cache", true, $"{egManifests} manifests in {p.ResolvedEvergreenAppsPath}")
            : new HealthItem("Evergreen apps cache", egFillable,
                egFillable ? $"empty: the first run downloads Evergreen's app definitions into {p.ResolvedEvergreenAppsPath}" : $"0 manifests in {p.ResolvedEvergreenAppsPath} (a development clone: run scripts\\Get-ReferenceRepos.ps1)",
                Warning: egFillable));

        var abModule = p.ResolvedAlwaysBlueAppsModulePath;
        var abPsd1 = abModule is null ? null : Path.Combine(abModule, "AlwaysBlue.Apps.psd1");
        var abManifests = abModule is not null && Directory.Exists(Path.Combine(abModule, "Manifests")) ? Directory.EnumerateFiles(Path.Combine(abModule, "Manifests"), "*.json").Count() : 0;
        items.Add(new HealthItem("AlwaysBlue.Apps module", abPsd1 is not null && File.Exists(abPsd1), abPsd1 is null ? "not found" : $"{abPsd1} ({abManifests} manifests)"));

        var pipeline = p.ResolvedAlwaysBluePipelineModulePath;
        var pipelinePsd1 = pipeline is null ? null : Path.Combine(pipeline, "AlwaysBlue.Pipeline.psd1");
        items.Add(new HealthItem("AlwaysBlue.Pipeline module", pipelinePsd1 is not null && File.Exists(pipelinePsd1), pipelinePsd1 ?? "not found (the stage cmdlets)"));

        var winget = p.ResolvedAlwaysBlueWinGetModulePath;
        var wingetPsd1 = winget is null ? null : Path.Combine(winget, "AlwaysBlue.Sources.WinGet.psd1");
        var wingetOk = wingetPsd1 is not null && File.Exists(wingetPsd1);
        var wingetPolicies = catalog.Entries.Count(e => e.Source.Provider == ProviderKind.WinGet);
        items.Add(new HealthItem("AlwaysBlue.Sources.WinGet module", wingetOk || wingetPolicies == 0,
            wingetOk ? wingetPsd1! : $"not found; {wingetPolicies} app policies use winget", Warning: !wingetOk && wingetPolicies == 0));

        var choco = p.ResolvedAlwaysBlueChocolateyModulePath;
        var chocoPsd1 = choco is null ? null : Path.Combine(choco, "AlwaysBlue.Sources.Chocolatey.psd1");
        var chocoOk = chocoPsd1 is not null && File.Exists(chocoPsd1);
        var chocoPolicies = catalog.Entries.Count(e => e.Source.Provider == ProviderKind.Chocolatey);
        items.Add(new HealthItem("AlwaysBlue.Sources.Chocolatey module", chocoOk || chocoPolicies == 0,
            chocoOk ? chocoPsd1! : $"not found; {chocoPolicies} app policies use Chocolatey", Warning: !chocoOk && chocoPolicies == 0));

        var store = p.ResolvedAlwaysBlueStoreModulePath;
        var storePsd1 = store is null ? null : Path.Combine(store, "AlwaysBlue.Sources.Store.psd1");
        var storeOk = storePsd1 is not null && File.Exists(storePsd1);
        var storePolicies = catalog.Entries.Count(e => e.Source.Provider == ProviderKind.Store);
        items.Add(new HealthItem("AlwaysBlue.Sources.Store module", storeOk || storePolicies == 0,
            storeOk ? storePsd1! : $"not found; {storePolicies} app policies use the Microsoft Store", Warning: !storeOk && storePolicies == 0));

        // The Catalog's metadata: never needed by a run, so a warning at most. No download happens here.
        if (cfg.Metadata.Enabled)
        {
            items.Add(CachedListItem("winget package index", Path.Combine(p.MetadataCachePath, "WinGet", "source2.msix"), cfg.Metadata.RefreshHours,
                "the Catalog lists winget packages and matches Evergreen apps to them"));
            items.Add(IconListItem(cfg, p));
            try
            {
                var answers = new Metadata.CrosswalkStore(p.ResolvedCatalogPath).Read();
                items.Add(new HealthItem("Crosswalk", true, answers.Count == 0
                    ? "no confirmed winget matches yet; the Catalog suggests them (confirm in the Catalog's details)"
                    : $"{answers.Count} confirmed in {Path.Combine(p.ResolvedCatalogPath, Metadata.CrosswalkStore.FileName)}"));
            }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidOperationException)
            {
                items.Add(new HealthItem("Crosswalk", false, $"{Metadata.CrosswalkStore.FileName} cannot be read: {ex.Message}", Warning: true));
            }
        }
        else items.Add(new HealthItem("Catalog metadata", true, "off (Metadata.Enabled is false): no winget rows, icons or descriptions in the Catalog"));

        var wrapp = p.ResolvedWrappPackagerModulePath;
        items.Add(new HealthItem("Wrapp.Packager module", wrapp is not null && File.Exists(Path.Combine(wrapp, "Wrapp.Packager.psd1")), wrapp ?? "not found (needed to package and publish)", Warning: wrapp is null));

        try
        {
            using var host = new RunspaceHost(RunspaceHostFactory.Options(cfg, includeWrapp: false), log);
            var r = await host.InvokeAsync(@"
$m = Get-Module | Where-Object { $_.Name -in 'Evergreen','AlwaysBlue.Apps','AlwaysBlue.Pipeline','AlwaysBlue.Sources.WinGet','AlwaysBlue.Sources.Chocolatey','AlwaysBlue.Sources.Store' } | Select-Object -ExpandProperty Name
$ab = if (Get-Command Find-AlwaysBlueApp -ErrorAction SilentlyContinue) { @(Find-AlwaysBlueApp).Count } else { -1 }
$eg = if (Get-Command Find-EvergreenApp -ErrorAction SilentlyContinue) { @(Find-EvergreenApp).Count } else { -1 }
$stages = @('Select-AlwaysBlueCandidate','Test-AlwaysBlueVersionPolicy','Test-AlwaysBlueDownload','Invoke-AlwaysBluePrepare','New-AlwaysBlueTemplateBundle','Set-AlwaysBlueBundleEnvironment','Set-AlwaysBlueDetection','New-AlwaysBluePackage','Publish-AlwaysBluePackage','Publish-AlwaysBlueStoreApp') | Where-Object { -not (Get-Command $_ -ErrorAction SilentlyContinue) }
[PSCustomObject]@{ PSVersion = $PSVersionTable.PSVersion.ToString(); Modules = ($m -join ', '); AlwaysBlueApps = $ab; EvergreenApps = $eg; MissingStageCmdlets = ($stages -join ', ') }
", null, null, ct).ConfigureAwait(false);
            var o = r.Output.FirstOrDefault();
            if (o is null || r.HadErrors)
                items.Add(new HealthItem("PowerShell host", false, r.ErrorText.Length > 0 ? r.ErrorText : "no output"));
            else
            {
                items.Add(new HealthItem("PowerShell host", true, $"PowerShell {o.Str("PSVersion")}, modules: {o.Str("Modules")}"));
                var ab = o.Long("AlwaysBlueApps") ?? -1;
                var eg = o.Long("EvergreenApps") ?? -1;
                items.Add(new HealthItem("Find-AlwaysBlueApp", ab >= 0, ab >= 0 ? $"{ab} app(s)" : "command not available"));
                items.Add(new HealthItem("Find-EvergreenApp", eg >= 0, eg >= 0 ? $"{eg} app(s)" : "command not available"));
                var missing = o.Str("MissingStageCmdlets");
                items.Add(new HealthItem("Stage cmdlets", string.IsNullOrWhiteSpace(missing), string.IsNullOrWhiteSpace(missing) ? "Select, policy, download, prepare, template, environment, detection, package and publish cmdlets available" : $"missing: {missing}"));
            }
        }
        catch (Exception ex)
        {
            items.Add(new HealthItem("PowerShell host", false, ex.Message));
        }

        return items;
    }

    /// <summary>
    /// The icon list: one downloaded from Metadata.IconDatabaseUrl, else the catalog folder's own _icons.json (read here,
    /// so a typo made while editing it shows), else none.
    /// </summary>
    private static HealthItem IconListItem(AlwaysBlueConfig cfg, PathsConfig p)
    {
        if (!string.IsNullOrWhiteSpace(cfg.Metadata.IconDatabaseUrl))
            return CachedListItem("Icon list", Path.Combine(p.MetadataCachePath, "icon-database.json"), cfg.Metadata.RefreshHours, "the Catalog shows app icons");
        var own = Path.Combine(p.ResolvedCatalogPath, Metadata.IconDatabaseStore.CatalogFileName);
        if (!File.Exists(own))
            return new HealthItem("Icon list", true, $"none ({own} is not there and Metadata.IconDatabaseUrl is empty): icons come from the winget manifests only");
        try
        {
            var count = Metadata.IconDatabase.Load(own, allowFileUrls: true).Count;
            return new HealthItem("Icon list", count > 0, $"{count:N0} icons in {own}, edited {File.GetLastWriteTime(own):yyyy-MM-dd HH:mm}", Warning: count == 0);
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            return new HealthItem("Icon list", false, $"{own} cannot be read ({ex.Message}); the Catalog keeps the last copy it read", Warning: true);
        }
    }

    /// <summary>A list the Catalog downloads (the winget index, the icon database): present, and checked recently.</summary>
    private static HealthItem CachedListItem(string check, string file, int refreshHours, string purpose)
    {
        if (!File.Exists(file))
            return new HealthItem(check, false, $"not downloaded yet; it is fetched when the Catalog opens ({purpose})", Warning: true);
        var checkedAt = File.Exists(file + ".checked") ? File.GetLastWriteTimeUtc(file + ".checked") : File.GetLastWriteTimeUtc(file);
        var age = DateTime.UtcNow - checkedAt;
        var stale = age > TimeSpan.FromHours(refreshHours * 3);
        var ageText = age.TotalHours < 1 ? "less than an hour ago" : age.TotalDays < 2 ? $"{age.TotalHours:0} hours ago" : $"{age.TotalDays:0} days ago";
        return new HealthItem(check, !stale, $"checked {ageText} ({new FileInfo(file).Length / 1024:N0} KB, {file})" + (stale ? "; the download keeps failing, so the Catalog uses this old copy" : ""), Warning: stale);
    }

    public sealed record CertificateInfo(string Subject, string Store, bool HasPrivateKey, DateTime NotAfter);

    /// <summary>A certificate by thumbprint in CurrentUser\My, then LocalMachine\My (the stores Set-AlwaysBlueScriptSignature searches), or null.</summary>
    public static CertificateInfo? FindCertificate(string thumbprint)
    {
        var wanted = new string(thumbprint.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        foreach (var location in new[] { StoreLocation.CurrentUser, StoreLocation.LocalMachine })
        {
            try
            {
                using var store = new X509Store(StoreName.My, location);
                store.Open(OpenFlags.ReadOnly);
                var found = store.Certificates.Find(X509FindType.FindByThumbprint, wanted, validOnly: false);
                if (found.Count > 0)
                {
                    var c = found[0];
                    return new CertificateInfo(c.Subject, $"{location}\\My", c.HasPrivateKey, c.NotAfter);
                }
            }
            catch (Exception) { /* a store that cannot be opened holds nothing for us */ }
        }
        return null;
    }
}

public static class RunspaceHostFactory
{
    public static RunspaceHostOptions Options(AlwaysBlueConfig cfg, bool includeWrapp)
    {
        var o = new RunspaceHostOptions { MaxRunspaces = Math.Max(2, cfg.Features.ParallelDiscovery + 1) };
        var p = cfg.Paths;
        o.ModulePaths.Add(p.ResolvedEvergreenModulePath is not null ? Path.Combine(p.ResolvedEvergreenModulePath, "Evergreen.psd1") : "Evergreen");
        if (p.ResolvedAlwaysBlueAppsModulePath is not null) o.ModulePaths.Add(Path.Combine(p.ResolvedAlwaysBlueAppsModulePath, "AlwaysBlue.Apps.psd1"));
        if (p.ResolvedAlwaysBluePipelineModulePath is not null) o.ModulePaths.Add(Path.Combine(p.ResolvedAlwaysBluePipelineModulePath, "AlwaysBlue.Pipeline.psd1"));
        if (p.ResolvedAlwaysBlueWinGetModulePath is not null) o.ModulePaths.Add(Path.Combine(p.ResolvedAlwaysBlueWinGetModulePath, "AlwaysBlue.Sources.WinGet.psd1"));
        if (p.ResolvedAlwaysBlueChocolateyModulePath is not null) o.ModulePaths.Add(Path.Combine(p.ResolvedAlwaysBlueChocolateyModulePath, "AlwaysBlue.Sources.Chocolatey.psd1"));
        if (p.ResolvedAlwaysBlueStoreModulePath is not null) o.ModulePaths.Add(Path.Combine(p.ResolvedAlwaysBlueStoreModulePath, "AlwaysBlue.Sources.Store.psd1"));
        if (includeWrapp && p.ResolvedWrappPackagerModulePath is not null)
        {
            // Wrapp vendors IntuneWin32App beside Wrapp.Packager (modules\IntuneWin32App\<ver>\); the wrapper needs it.
            var siblings = Path.GetDirectoryName(p.ResolvedWrappPackagerModulePath);
            var intuneWin32App = siblings is null ? null : Path.Combine(siblings, "IntuneWin32App");
            if (intuneWin32App is not null && Directory.Exists(intuneWin32App))
            {
                var psd1 = Directory.EnumerateFiles(intuneWin32App, "IntuneWin32App.psd1", SearchOption.AllDirectories).OrderByDescending(f => f).FirstOrDefault();
                if (psd1 is not null) o.ModulePaths.Add(psd1);
            }
            o.ModulePaths.Add(Path.Combine(p.ResolvedWrappPackagerModulePath, "Wrapp.Packager.psd1"));
        }
        o.EnvironmentVariables["EVERGREEN_APPS_PATH"] = p.ResolvedEvergreenAppsPath;
        // Downloads and vendor APIs go out through the host's HttpClient, which honours these in PowerShell 7.
        if (!string.IsNullOrWhiteSpace(cfg.Proxy.Url))
        {
            o.EnvironmentVariables["HTTPS_PROXY"] = cfg.Proxy.Url.Trim();
            o.EnvironmentVariables["HTTP_PROXY"] = cfg.Proxy.Url.Trim();
            if (cfg.Proxy.Bypass.Count > 0) o.EnvironmentVariables["NO_PROXY"] = string.Join(",", cfg.Proxy.Bypass);
        }
        if (p.ResolvedAlwaysBlueAppsModulePath is not null) o.EnvironmentVariables["ALWAYSBLUE_APPS_PATH"] = p.ResolvedAlwaysBlueAppsModulePath;
        o.EnvironmentVariables["ALWAYSBLUE_WINGET_CACHE"] = Path.Combine(p.SourceCachePath, "WinGet");
        o.EnvironmentVariables["ALWAYSBLUE_CHOCOLATEY_CACHE"] = Path.Combine(p.SourceCachePath, "Chocolatey");
        return o;
    }
}
