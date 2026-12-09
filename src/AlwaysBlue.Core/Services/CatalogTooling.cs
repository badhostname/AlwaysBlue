// AlwaysBlue.Core: what the front end asks of the PowerShell modules, in one
// place. Every method is a short script over a cmdlet (the cmdlets hold the
// logic; technicians run the same ones by hand) plus the mapping of its
// output to records the GUI binds to.
using System.Management.Automation;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AlwaysBlue.Catalog;
using AlwaysBlue.Pipeline;
using AlwaysBlue.PowerShell;
using AlwaysBlue.Sources;

namespace AlwaysBlue.Services;

/// <summary>One object an app function returned, flattened for a grid.</summary>
public sealed record CandidateView(
    string Version, string Uri, string? Architecture, string? Type, string? Channel, string? Language,
    string? Platform, string? Release, string? Filename, string? Sha256, DateTimeOffset? Date,
    IReadOnlyDictionary<string, string?> Raw, bool IsChosen);

/// <summary>A dry discovery: every candidate, which one the catalog's Select would take and what the version policy says.</summary>
public sealed record DiscoveryPreview(
    IReadOnlyList<CandidateView> Candidates, string Reason, bool Waiting,
    string? ChosenVersion, string? Verdict, string? VerdictReason);

public sealed record NewCatalogEntryRequest(
    string Name, string? DisplayName, string? Company, ProviderKind Provider, string App,
    IReadOnlyDictionary<string, string?>? Select, string? TemplateBundle, bool Enabled,
    IReadOnlyList<SelectCondition>? Where = null);

/// <summary>A pattern New-AlwaysBlueApp can scaffold (Get-AlwaysBlueAppPattern).</summary>
public sealed record AppPattern(
    string Pattern, string Description, IReadOnlyList<string> Required, string? RepositoryHelp, string? UriHelp,
    string? DefaultMatchFileTypes, string? DefaultMatchVersion, string? Example)
{
    public bool NeedsRepository => Required.Contains("Repository", StringComparer.OrdinalIgnoreCase);
    public bool NeedsUri => Required.Contains("Uri", StringComparer.OrdinalIgnoreCase);
}

public sealed record NewAppRequest(
    string Name, string Pattern, string Application, string? Source, string? Repository, string? Uri,
    string? MatchFileTypes, string? MatchVersion, bool Fragile, bool Force);

/// <summary>The scaffolded files and a first test run of the new function (TestError set when it failed).</summary>
public sealed record NewAppResult(string FunctionPath, string ManifestPath, IReadOnlyList<CandidateView> TestCandidates, string? TestError);

public sealed record BundleFileInfo(string RelativePath, IReadOnlyList<string> Placeholders);

public sealed record BundleInspection(
    string Path, bool IsBundle, string Framework, string BinaryFolder,
    IReadOnlyList<BundleFileInfo> Files, IReadOnlyList<string> AllPlaceholders,
    bool HasVersionPlaceholder, bool HasInstallerPlaceholder, bool IsFillable,
    IReadOnlyDictionary<string, string?> App, IReadOnlyDictionary<string, string?>? Marker,
    IReadOnlyList<string> Binaries, IReadOnlyList<StaleVersion>? StaleVersions = null);

/// <summary>A name or tag that carries a version other than the bundle's own; the upgrade never changes it.</summary>
public sealed record StaleVersion(string Field, string Value, string Found);

public sealed record JsonChange(string Path, string? Before, string? After);

/// <summary>A placeholder name and its kind: BuiltIn (Wrapp's twelve) or AlwaysBlue.</summary>
public sealed record PlaceholderName(string Name, string Kind);

public sealed record ScriptChange(string File, int Line, string Before, string After);

public sealed record FillPreview(
    IReadOnlyList<JsonChange> ConfigChanges, IReadOnlyList<ScriptChange> ScriptChanges,
    int Replaced, int Filled, IReadOnlyList<string> LeftUnknown);

public sealed class CatalogTooling
{
    private readonly RunspaceHost _host;

    public CatalogTooling(RunspaceHost host) => _host = host;

    /// <summary>The catalog folder, where a policy's scripts (Source.AfterDiscover File) live; null when not known.</summary>
    public string? CatalogDir { get; init; }

    /// <summary>Runs the app function, Select-AlwaysBlueCandidate and Test-AlwaysBlueVersionPolicy; nothing is downloaded.</summary>
    public async Task<DiscoveryPreview> PreviewAsync(SourceSpec source, VersionSpec version, string? currentVersion, CancellationToken ct)
    {
        var kind = SourceKinds.For(source.Provider);
        var script = $@"
param($Name, $AppParams, $Select, $Where, $Scheme, $Pattern, $MinAge, $Current, $Policy, $Max, $Ignore, $AfterInline, $AfterFile, $CatalogDir, $Provider)
$ErrorActionPreference = 'Stop'
$all = {kind.DiscoverExpression}
if ($AfterInline -or $AfterFile) {{ $all = @(Invoke-AlwaysBlueDiscoverScript -Candidates $all -Inline $AfterInline -File $AfterFile -CatalogDir $CatalogDir -Name $Name -Source $Provider -SourceApp $Name) }}
$sel = $all | Select-AlwaysBlueCandidate -Select $Select -Where $Where -Scheme $Scheme -Pattern $Pattern -MinReleaseAgeDays $MinAge
$pol = $null
if ($sel.Candidate) {{
    $p = @{{ Candidate = $sel.Candidate.Version; Scheme = $Scheme; Policy = $Policy }}
    if ($Current) {{ $p['Current'] = $Current }}
    if ($Pattern) {{ $p['Pattern'] = $Pattern }}
    if ($Max) {{ $p['Max'] = $Max }}
    if ($Ignore) {{ $p['Ignore'] = $Ignore }}
    $pol = Test-AlwaysBlueVersionPolicy @p
}}
$chosen = -1
for ($i = 0; $i -lt $all.Count; $i++) {{ if ([object]::ReferenceEquals($all[$i], $sel.Candidate)) {{ $chosen = $i }} }}
[PSCustomObject]@{{ _Kind = 'Summary'; Reason = $sel.Reason; Waiting = [bool]$sel.Waiting; Chosen = $chosen; Verdict = $pol.Verdict; VerdictReason = $pol.Reason }}
foreach ($c in $all) {{ [PSCustomObject]@{{ _Kind = 'Candidate'; Item = $c }} }}
";
        var r = await _host.InvokeAsync(script, new Dictionary<string, object?>
        {
            ["Name"] = source.App,
            ["AppParams"] = source.AppParams.Count > 0 ? source.AppParams : null,
            ["Select"] = source.Select,
            ["Where"] = SelectFilter.ToPowerShell(source.Where),
            ["Scheme"] = version.Scheme.ToString(),
            ["Pattern"] = version.Pattern,
            ["MinAge"] = source.MinReleaseAgeDays,
            ["Current"] = currentVersion,
            ["Policy"] = version.Policy.ToString(),
            ["Max"] = version.Max,
            ["Ignore"] = version.Ignore.Count > 0 ? version.Ignore.ToArray() : null,
            ["AfterInline"] = source.AfterDiscover?.Inline,
            ["AfterFile"] = source.AfterDiscover?.File,
            ["CatalogDir"] = CatalogDir,
            ["Provider"] = source.Provider.ToString(),
        }, null, ct).ConfigureAwait(false);
        if (r.HadErrors) throw PsErrors.ToException(r, ErrorCodes.ProviderFailed, kind.Describe(source.App));

        var summary = r.Output.FirstOrDefault(o => o.Str("_Kind") == "Summary");
        var chosen = (int)(summary?.Long("Chosen") ?? -1);
        var items = r.Output.Where(o => o.Str("_Kind") == "Candidate").Select(o => o.Obj("Item")).Where(o => o is not null).ToList();
        var candidates = items.Select((o, i) => ToCandidate(o!, i == chosen)).ToList();
        return new DiscoveryPreview(candidates, summary?.Str("Reason") ?? "", summary?.Bool("Waiting") ?? false,
            chosen >= 0 && chosen < candidates.Count ? candidates[chosen].Version : null,
            summary?.Str("Verdict"), summary?.Str("VerdictReason"));
    }

    /// <summary>
    /// Get-AlwaysBlueWinGetPackageInfo: a winget package's description, homepage, licence and icon from its
    /// default-locale manifest. With a version (the index's latest) it costs no GitHub API call.
    /// <paramref name="manifestPath"/> reads saved manifests instead (tests).
    /// </summary>
    public async Task<Metadata.WinGetPackageInfo?> GetWinGetPackageInfoAsync(string id, string? version, CancellationToken ct, string? manifestPath = null)
    {
        var r = await _host.InvokeAsync(@"
param($Id, $Version, $ManifestPath)
$ErrorActionPreference = 'Stop'
$p = @{ PackageIdentifier = $Id }
if ($Version) { $p['Version'] = $Version }
if ($ManifestPath) { $p['ManifestPath'] = $ManifestPath }
Get-AlwaysBlueWinGetPackageInfo @p
", new Dictionary<string, object?> { ["Id"] = id, ["Version"] = version, ["ManifestPath"] = manifestPath }, null, ct).ConfigureAwait(false);
        if (r.HadErrors) throw PsErrors.ToException(r, ErrorCodes.ProviderFailed, $"Get-AlwaysBlueWinGetPackageInfo -PackageIdentifier {id}");
        var o = r.Output.LastOrDefault(x => x.Str("PackageIdentifier") is not null);
        return o is null ? null : new Metadata.WinGetPackageInfo(
            o.Str("PackageIdentifier")!, o.Str("Version"), o.Str("PackageName"), o.Str("Publisher"), o.Str("Description"), o.Str("Homepage"),
            o.Str("License"), o.Str("LicenseUrl"), o.Str("ReleaseNotesUrl"), o.Str("IconUrl"), o.Str("IconSha256"), o.Str("ManifestUrl"));
    }

    /// <summary>New-AlwaysBlueCatalogEntry: catalog\&lt;Name&gt;.json from the template with a fresh id. Returns the file path.</summary>
    public async Task<string> CreateCatalogEntryAsync(NewCatalogEntryRequest request, string catalogPath, CancellationToken ct)
    {
        var r = await _host.InvokeAsync(@"
param($Name, $CatalogPath, $DisplayName, $Company, $Provider, $App, $Select, $Where, $TemplateBundle, $Enabled)
$ErrorActionPreference = 'Stop'
$p = @{ Name = $Name; CatalogPath = $CatalogPath; Provider = $Provider; App = $App }
if ($DisplayName) { $p['DisplayName'] = $DisplayName }
if ($Company) { $p['Company'] = $Company }
# An empty filter is a choice (one download on offer): it is written as empty, never replaced by a default.
if ($null -ne $Select) { $p['Select'] = $Select }
if ($Where) { $p['Where'] = $Where }
if ($TemplateBundle) { $p['TemplateBundle'] = $TemplateBundle }
if ($Enabled) { $p['Enabled'] = $true }
New-AlwaysBlueCatalogEntry @p
", new Dictionary<string, object?>
        {
            ["Name"] = request.Name,
            ["CatalogPath"] = catalogPath,
            ["DisplayName"] = request.DisplayName,
            ["Company"] = request.Company,
            ["Provider"] = request.Provider.ToString(),
            ["App"] = request.App,
            ["Select"] = request.Select?.Where(kv => !string.IsNullOrWhiteSpace(kv.Value)).ToDictionary(kv => kv.Key, kv => (object?)kv.Value),
            ["Where"] = SelectFilter.ToPowerShell(request.Where),
            ["TemplateBundle"] = request.TemplateBundle,
            ["Enabled"] = request.Enabled,
        }, null, ct).ConfigureAwait(false);
        if (r.HadErrors) throw PsErrors.ToException(r, ErrorCodes.ValidationCatalog, "New-AlwaysBlueCatalogEntry");
        return r.Output.Select(o => o.BaseObject?.ToString()).LastOrDefault(s => !string.IsNullOrWhiteSpace(s))
               ?? Path.Combine(catalogPath, request.Name + ".json");
    }

    /// <summary>Get-AlwaysBlueAppPattern: the scaffold patterns with what each needs.</summary>
    public async Task<IReadOnlyList<AppPattern>> GetAppPatternsAsync(CancellationToken ct)
    {
        var r = await _host.InvokeAsync("Get-AlwaysBlueAppPattern", null, null, ct).ConfigureAwait(false);
        if (r.HadErrors) throw PsErrors.ToException(r, ErrorCodes.FatalPowerShell, "Get-AlwaysBlueAppPattern");
        return r.Output.Select(o => new AppPattern(
            o.Str("Pattern") ?? "", o.Str("Description") ?? "", o.Strings("Required"), o.Str("RepositoryHelp"), o.Str("UriHelp"),
            o.Str("DefaultMatchFileTypes"), o.Str("DefaultMatchVersion"), o.Str("Example"))).ToList();
    }

    /// <summary>New-AlwaysBlueApp, then a first Get-AlwaysBlueApp of the new function so the technician sees it work.</summary>
    public async Task<NewAppResult> NewAppFunctionAsync(NewAppRequest request, CancellationToken ct)
    {
        var r = await _host.InvokeAsync(@"
param($Name, $Pattern, $Application, $Source, $Repository, $Uri, $MatchFileTypes, $MatchVersion, $Fragile, $Force)
$ErrorActionPreference = 'Stop'
$p = @{ Name = $Name; Pattern = $Pattern; Application = $Application }
if ($Source) { $p['Source'] = $Source }
if ($Repository) { $p['Repository'] = $Repository }
if ($Uri) { $p['Uri'] = $Uri }
if ($MatchFileTypes) { $p['MatchFileTypes'] = $MatchFileTypes }
if ($MatchVersion) { $p['MatchVersion'] = $MatchVersion }
if ($Fragile) { $p['Fragile'] = $true }
if ($Force) { $p['Force'] = $true }
New-AlwaysBlueApp @p
", new Dictionary<string, object?>
        {
            ["Name"] = request.Name, ["Pattern"] = request.Pattern, ["Application"] = request.Application,
            ["Source"] = request.Source, ["Repository"] = request.Repository, ["Uri"] = request.Uri,
            ["MatchFileTypes"] = request.MatchFileTypes, ["MatchVersion"] = request.MatchVersion,
            ["Fragile"] = request.Fragile, ["Force"] = request.Force,
        }, null, ct).ConfigureAwait(false);
        if (r.HadErrors) throw PsErrors.ToException(r, ErrorCodes.ValidationCatalog, "New-AlwaysBlueApp");
        var created = r.Output.LastOrDefault(o => o.Str("FunctionPath") is not null)
                      ?? throw new AlwaysBlueException(ErrorClass.Validation, ErrorCodes.ValidationCatalog, "New-AlwaysBlueApp returned nothing");

        var test = await _host.InvokeAsync("param($Name) $ErrorActionPreference = 'Stop'; Get-AlwaysBlueApp -Name $Name",
            new Dictionary<string, object?> { ["Name"] = request.Name }, null, ct).ConfigureAwait(false);
        var candidates = test.Output.Where(o => o.Str("Version") is not null).Select(o => ToCandidate(o, false)).ToList();
        string? testError = test.HadErrors ? test.ErrorText
            : candidates.Count == 0 ? "The function ran but returned no objects with Version and URI; edit the manifest's match patterns."
            : candidates.Any(c => string.Equals(c.Version, "RateLimited", StringComparison.OrdinalIgnoreCase)) ? "GitHub rate limit reached; the function is fine, try again later or set GitHubToken."
            : null;
        return new NewAppResult(created.Str("FunctionPath")!, created.Str("ManifestPath") ?? "", candidates, testError);
    }

    /// <summary>Test-AlwaysBlueBundle, plus the files in the binary folder.</summary>
    public async Task<BundleInspection> InspectBundleAsync(string path, CancellationToken ct)
    {
        var r = await _host.InvokeAsync("param($Path) $ErrorActionPreference = 'Stop'; Test-AlwaysBlueBundle -Path $Path",
            new Dictionary<string, object?> { ["Path"] = path }, null, ct).ConfigureAwait(false);
        if (r.HadErrors) throw PsErrors.ToException(r, ErrorCodes.ValidationBundle, "Test-AlwaysBlueBundle");
        var o = r.Output.LastOrDefault() ?? throw new AlwaysBlueException(ErrorClass.Validation, ErrorCodes.ValidationBundle, "Test-AlwaysBlueBundle returned nothing");

        var files = new List<BundleFileInfo>();
        if (o.Properties["Files"]?.Value is { } filesValue)
        {
            var enumerable = (filesValue is PSObject p ? p.BaseObject : filesValue) as System.Collections.IEnumerable;
            foreach (var f in enumerable?.Cast<object>() ?? Enumerable.Empty<object>())
            {
                var fo = PSObject.AsPSObject(f);
                files.Add(new BundleFileInfo(fo.Str("RelativePath") ?? "", fo.Strings("Placeholders")));
            }
        }

        var app = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var config = o.Obj("Config");
        var appSection = config?.Obj("App");
        if (appSection is not null)
            foreach (var key in new[] { "Company", "Name", "DotVersion", "Version", "MSIFile", "EXEFile", "ScriptFramework", "GUID", "Language" })
                app[key] = appSection.Str(key);

        Dictionary<string, string?>? marker = null;
        var markerObj = o.Obj("Marker");
        if (markerObj is not null)
        {
            marker = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var key in new[] { "App", "Version", "Sha256", "Installer", "Source", "SourceKind", "PreparedUtc", "RunId" })
                marker[key] = markerObj.Str(key);
        }

        var binaryFolder = o.Str("BinaryFolder") ?? "B";
        var binDir = Path.Combine(path, binaryFolder);
        var binaries = Directory.Exists(binDir)
            ? Directory.EnumerateFiles(binDir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(binDir, f)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList()
            : new List<string>();

        var stale = o.Objects("StaleVersions").Select(s => new StaleVersion(s.Str("Field") ?? "", s.Str("Value") ?? "", s.Str("Found") ?? "")).ToList();

        return new BundleInspection(path, o.Bool("IsBundle"), o.Str("Framework") ?? "", binaryFolder, files, o.Strings("AllPlaceholders"),
            o.Bool("HasVersionPlaceholder"), o.Bool("HasInstallerPlaceholder"), o.Bool("IsFillable"), app, marker, binaries, stale);
    }

    /// <summary>
    /// What Update-AlwaysBlueBundleVersion would change, run on a temporary copy of the bundle's Config.json and
    /// scripts only (binaries are never copied, the bundle itself is never touched).
    /// </summary>
    public async Task<FillPreview> PreviewFillAsync(string bundle, string dotVersion, string? setupFile, IReadOnlyDictionary<string, string>? placeholders, CancellationToken ct)
    {
        var r = await _host.InvokeAsync(@"
param($Bundle, $DotVersion, $SetupFile, $Placeholders)
$ErrorActionPreference = 'Stop'
$tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('ab-preview-' + [guid]::NewGuid().ToString('N'))
try {
    $scriptDir = Join-Path $tmp 'Script'
    New-Item -ItemType Directory -Path $scriptDir -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $Bundle 'Script\Config.json') -Destination $scriptDir
    Get-ChildItem -LiteralPath (Join-Path $Bundle 'Script') -Filter '*.ps1' -File | Copy-Item -Destination $scriptDir
    $psadt = Join-Path $Bundle 'Invoke-AppDeployToolkit.ps1'
    if (Test-Path -LiteralPath $psadt) { Copy-Item -LiteralPath $psadt -Destination $tmp }
    $before = @{}
    Get-ChildItem -LiteralPath $tmp -Recurse -File | ForEach-Object { $before[$_.FullName.Substring($tmp.Length + 1)] = [System.IO.File]::ReadAllText($_.FullName) }
    $p = @{ Bundle = $tmp; DotVersion = $DotVersion }
    if ($SetupFile) { $p['SetupFile'] = $SetupFile }
    if ($Placeholders) { $p['Placeholders'] = $Placeholders }
    $u = Update-AlwaysBlueBundleVersion @p
    [PSCustomObject]@{ _Kind = 'Summary'; Replaced = $u.Replaced; Filled = $u.Filled; LeftUnknown = $u.LeftUnknown }
    foreach ($k in $before.Keys) {
        [PSCustomObject]@{ _Kind = 'File'; File = $k; Before = $before[$k]; After = [System.IO.File]::ReadAllText((Join-Path $tmp $k)) }
    }
}
finally { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }
", new Dictionary<string, object?>
        {
            ["Bundle"] = bundle, ["DotVersion"] = dotVersion, ["SetupFile"] = setupFile,
            ["Placeholders"] = placeholders?.ToDictionary(kv => kv.Key, kv => (object?)kv.Value),
        }, null, ct).ConfigureAwait(false);
        if (r.HadErrors) throw PsErrors.ToException(r, ErrorCodes.ValidationBundle, "Update-AlwaysBlueBundleVersion (preview)");

        var summary = r.Output.FirstOrDefault(o => o.Str("_Kind") == "Summary");
        var configChanges = new List<JsonChange>();
        var scriptChanges = new List<ScriptChange>();
        foreach (var f in r.Output.Where(o => o.Str("_Kind") == "File"))
        {
            var file = f.Str("File") ?? "";
            var before = f.Str("Before") ?? "";
            var after = f.Str("After") ?? "";
            if (before == after) continue;
            if (file.EndsWith("Config.json", StringComparison.OrdinalIgnoreCase)) configChanges.AddRange(DiffJson(before, after));
            else scriptChanges.AddRange(DiffLines(file, before, after));
        }
        return new FillPreview(configChanges, scriptChanges, (int)(summary?.Long("Replaced") ?? 0), (int)(summary?.Long("Filled") ?? 0),
            summary?.Strings("LeftUnknown") ?? Array.Empty<string>());
    }

    /// <summary>Get-AlwaysBluePlaceholderName: Wrapp's built-ins (always replaced) and AlwaysBlue's additions.</summary>
    public async Task<IReadOnlyList<PlaceholderName>> GetPlaceholderNamesAsync(CancellationToken ct)
    {
        var r = await _host.InvokeAsync("Get-AlwaysBluePlaceholderName", null, null, ct).ConfigureAwait(false);
        if (r.HadErrors) throw PsErrors.ToException(r, ErrorCodes.FatalPowerShell, "Get-AlwaysBluePlaceholderName");
        return r.Output.Select(o => new PlaceholderName(o.Str("Name") ?? "", o.Str("Kind") ?? "")).ToList();
    }

    // -----------------------------------------------------------------------
    // Pure helpers (unit-tested)
    // -----------------------------------------------------------------------

    /// <summary>Properties that never make a useful Select: they differ for every release or carry the payload itself.</summary>
    private static readonly HashSet<string> NotSelectable = new(StringComparer.OrdinalIgnoreCase)
    {
        "Version", "URI", "Uri", "URL", "Download", "Size", "Sha256", "Sha1", "Md5", "Hash", "Date", "ReleaseDate",
        "Filename", "FileName", "File", "Name", "Description", "Notes", "ReleaseNotes", "PSComputerName",
        "Revision", "Build", "BuildNumber", "BuildId", "Commit", "Sha", "Tag",
        // An MSI's ProductCode (and PackageCode) is new in every release: a filter on it matches only this one.
        "ProductCode", "PackageCode",
    };

    /// <summary>A GUID, braced or not: ProductCode-style identifiers that change with each release.</summary>
    private static readonly Regex GuidShape = new(@"^\{?[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\}?$", RegexOptions.Compiled);

    /// <summary>Filler values feeds use for "nothing here".</summary>
    private static readonly HashSet<string> NoValue = new(StringComparer.OrdinalIgnoreCase) { "N/A", "NA", "-", "none", "null", "unknown", "n.a." };

    /// <summary>A build number, revision or version: changes every release, so it can never be a filter.</summary>
    private static readonly Regex ReleaseSpecific = new(@"^v?\d+([._-]\d+)*$", RegexOptions.Compiled);

    /// <summary>
    /// The Select a technician means when they point at one candidate: every property whose value differs
    /// among the candidates (Architecture, Type, Channel, Language...), set to the chosen candidate's value.
    /// Properties that change every release (Version, URI, Size, hashes, dates, file names, product codes and other
    /// GUIDs, values that carry the version) and long or URL values are left out: the newest version that passes the
    /// filter is taken each run, so several versions matching is right. One candidate means no filter is needed.
    /// </summary>
    public static IReadOnlyDictionary<string, string?> DistinguishingSelect(IReadOnlyList<CandidateView> all, CandidateView chosen)
    {
        var select = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (all.Count < 2) return select;
        foreach (var (key, value) in chosen.Raw)
        {
            if (NotSelectable.Contains(key) || string.IsNullOrWhiteSpace(value)) continue;
            if (value.Length > 64 || value.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;
            if (ReleaseSpecific.IsMatch(value) || string.Equals(value, chosen.Version, StringComparison.OrdinalIgnoreCase)) continue;
            // A GUID (DYMO Connect's ProductCode) or a value that carries this release's version (DCDSetup1.6.4.6-X64)
            // stops matching on the next release.
            if (GuidShape.IsMatch(value.Trim())) continue;
            if (chosen.Version.Length >= 3 && chosen.Version.Contains('.') && value.Contains(chosen.Version, StringComparison.OrdinalIgnoreCase)) continue;
            // Dates (StartDate, EndDate, Published ...) change with every release, and "N/A"-style fillers mean nothing.
            if (key.EndsWith("Date", StringComparison.OrdinalIgnoreCase) || key.Contains("Time", StringComparison.OrdinalIgnoreCase)
                || DateTime.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AllowWhiteSpaces, out _)
                || DateTime.TryParse(value, System.Globalization.CultureInfo.CurrentCulture, System.Globalization.DateTimeStyles.AllowWhiteSpaces, out _)
                || NoValue.Contains(value.Trim())) continue;
            var distinct = all.Select(c => c.Raw.TryGetValue(key, out var v) ? v ?? "" : "").Distinct(StringComparer.OrdinalIgnoreCase).Count();
            if (distinct > 1) select[key] = value;
        }
        return select;
    }

    /// <summary>Every leaf whose value differs between two JSON documents, by dotted path (array items as [i]).</summary>
    public static IReadOnlyList<JsonChange> DiffJson(string before, string after)
    {
        var a = Flatten(JsonNode.Parse(before));
        var b = Flatten(JsonNode.Parse(after));
        var changes = new List<JsonChange>();
        foreach (var key in a.Keys.Union(b.Keys).OrderBy(k => k, StringComparer.Ordinal))
        {
            a.TryGetValue(key, out var x);
            b.TryGetValue(key, out var y);
            if (!string.Equals(x, y, StringComparison.Ordinal)) changes.Add(new JsonChange(key, x, y));
        }
        // Keep the document's own order rather than alphabetical where possible.
        var order = b.Keys.Concat(a.Keys).Distinct().Select((k, i) => (k, i)).ToDictionary(t => t.k, t => t.i);
        return changes.OrderBy(c => order.TryGetValue(c.Path, out var i) ? i : int.MaxValue).ToList();
    }

    private static Dictionary<string, string?> Flatten(JsonNode? node)
    {
        var map = new Dictionary<string, string?>(StringComparer.Ordinal);
        void Walk(JsonNode? n, string path)
        {
            switch (n)
            {
                case JsonObject o:
                    foreach (var (k, v) in o) Walk(v, path.Length == 0 ? k : $"{path}.{k}");
                    break;
                case JsonArray arr:
                    for (var i = 0; i < arr.Count; i++) Walk(arr[i], $"{path}[{i}]");
                    break;
                case null:
                    map[path] = null;
                    break;
                default:
                    var v2 = n.AsValue();
                    map[path] = v2.TryGetValue<string>(out var s) ? s : n.ToJsonString();
                    break;
            }
        }
        Walk(node, "");
        return map;
    }

    /// <summary>Line-by-line differences of a script (placeholders filled, versions replaced): same line count compares line to line.</summary>
    public static IReadOnlyList<ScriptChange> DiffLines(string file, string before, string after)
    {
        var a = before.Replace("\r\n", "\n").Split('\n');
        var b = after.Replace("\r\n", "\n").Split('\n');
        var changes = new List<ScriptChange>();
        if (a.Length == b.Length)
        {
            for (var i = 0; i < a.Length; i++)
                if (!string.Equals(a[i], b[i], StringComparison.Ordinal)) changes.Add(new ScriptChange(file, i + 1, a[i].Trim(), b[i].Trim()));
        }
        else changes.Add(new ScriptChange(file, 0, $"{a.Length} lines", $"{b.Length} lines"));
        return changes;
    }

    private static CandidateView ToCandidate(PSObject o, bool chosen)
    {
        var c = VersionCandidateMapper.FromPsObject(o, "");
        return new CandidateView(c.Version, c.Uri, c.Architecture, c.Type, c.Channel, c.Language, c.Platform, c.Release,
            c.EffectiveFilename, c.Sha256, c.Date, c.Raw, chosen);
    }
}
