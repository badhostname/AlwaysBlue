// AlwaysBlue.Core: the source contract. Every kind of source (Evergreen, the
// AlwaysBlue app functions, winget, Chocolatey, the Microsoft Store) is a PowerShell command that returns
// Evergreen-shaped objects (Version, URI, Architecture, Type, ...), which
// VersionCandidateMapper turns into a VersionCandidate. This registry is the one
// place that knows each kind's commands and what its objects carry, so the
// stages, the CLI and the GUI never branch on the kind themselves.
using AlwaysBlue.Catalog;

namespace AlwaysBlue.Sources;

/// <summary>What every object of a source kind carries and what the kind supports. "Always" means the
/// source guarantees it for every app; Evergreen and the app functions vary app by app, so they say no.</summary>
/// <param name="Sha256Always">Every installer comes with its SHA-256 (winget requires one), so Integrity.Sha256 = Required is safe.</param>
/// <param name="PublisherAlways">Every app names its publisher.</param>
/// <param name="CanBeFragile">An app may read a web page instead of an API; scheduled runs skip it unless Source.AllowFragile.</param>
/// <param name="TakesAppParams">The command accepts Source.AppParams.</param>
/// <param name="UsesGitHubApi">Calls api.github.com, so GitHubToken raises its rate limit.</param>
/// <param name="Downloads">The objects are installers to download, verify and package. False for Store apps, which
/// Intune installs from the Store itself: Acquire, Prepare and Package skip, and Publish adds the Store app type.</param>
public sealed record SourceCapabilities(
    bool Sha256Always,
    bool PublisherAlways,
    bool CanBeFragile,
    bool TakesAppParams,
    bool UsesGitHubApi,
    bool Downloads = true);

/// <summary>One kind of source: its commands, how a technician names an app in it, and what it returns.</summary>
public sealed record SourceKind(
    ProviderKind Kind,
    string DisplayName,
    string IdLabel,
    string IdExample,
    string DiscoverCommand,
    string IdParameter,
    string SaveCommand,
    SourceCapabilities Capabilities)
{
    /// <summary>
    /// A PowerShell expression that runs the discovery and yields an array, for scripts that declare
    /// <c>param($Name, $AppParams, ...)</c>: <c>$all = {DiscoverExpression}</c>.
    /// </summary>
    public string DiscoverExpression => Capabilities.TakesAppParams
        ? $"@(if ($AppParams -and $AppParams.Count -gt 0) {{ {DiscoverCommand} -{IdParameter} $Name -AppParams $AppParams }} else {{ {DiscoverCommand} -{IdParameter} $Name }})"
        : $"@({DiscoverCommand} -{IdParameter} $Name)";

    /// <summary>The call as a technician would type it, for messages: <c>Get-EvergreenApp -Name 7zip</c>.</summary>
    public string Describe(string app) => $"{DiscoverCommand} -{IdParameter} {app}";
}

public static class SourceKinds
{
    public static readonly SourceKind Evergreen = new(
        ProviderKind.Evergreen, "Evergreen", "App ID", "MicrosoftEdge",
        "Get-EvergreenApp", "Name", "Save-AlwaysBlueApp",
        new SourceCapabilities(Sha256Always: false, PublisherAlways: false, CanBeFragile: false, TakesAppParams: true, UsesGitHubApi: true));

    public static readonly SourceKind AlwaysBlue = new(
        ProviderKind.AlwaysBlue, "AlwaysBlue (custom app)", "App ID", "AlwaysBlueSample",
        "Get-AlwaysBlueApp", "Name", "Save-AlwaysBlueApp",
        new SourceCapabilities(Sha256Always: false, PublisherAlways: false, CanBeFragile: true, TakesAppParams: true, UsesGitHubApi: true));

    /// <summary>winget-pkgs manifests read from GitHub: no winget needed on the machine. Downloads go through Save-AlwaysBlueApp.</summary>
    public static readonly SourceKind WinGet = new(
        ProviderKind.WinGet, "winget", "Package ID", "7zip.7zip",
        "Get-AlwaysBlueWinGetVersion", "PackageIdentifier", "Save-AlwaysBlueApp",
        new SourceCapabilities(Sha256Always: true, PublisherAlways: true, CanBeFragile: false, TakesAppParams: false, UsesGitHubApi: true));

    /// <summary>
    /// The Chocolatey community feed: versions from its OData API, the download read (never run) from each
    /// package's install script or VERIFICATION.txt. The checksum comes from the package and is SHA-256 for most,
    /// not all; a few compute their URL at install time and fail with AB2001.
    /// </summary>
    public static readonly SourceKind Chocolatey = new(
        ProviderKind.Chocolatey, "Chocolatey", "Package ID", "googlechrome",
        "Get-AlwaysBlueChocolateyVersion", "PackageId", "Save-AlwaysBlueApp",
        new SourceCapabilities(Sha256Always: false, PublisherAlways: true, CanBeFragile: false, TakesAppParams: false, UsesGitHubApi: false));

    /// <summary>
    /// A Microsoft Store app by product ID: its name, publisher, icon and version from the Store's catalog
    /// (StoreEdge). Nothing is downloaded; Publish adds it as Intune's Store app type, which Intune keeps current.
    /// </summary>
    public static readonly SourceKind Store = new(
        ProviderKind.Store, "Microsoft Store", "Product ID", "9WZDNCRFJ3PZ",
        "Get-AlwaysBlueStoreApp", "ProductId", "Save-AlwaysBlueApp",
        new SourceCapabilities(Sha256Always: false, PublisherAlways: true, CanBeFragile: false, TakesAppParams: false, UsesGitHubApi: false, Downloads: false));

    public static IReadOnlyList<SourceKind> All { get; } = [Evergreen, AlwaysBlue, WinGet, Chocolatey, Store];

    /// <summary>Whether this policy's versions are files to download and package (false for Store apps).</summary>
    public static bool Downloads(ProviderKind kind) => For(kind).Capabilities.Downloads;

    public static SourceKind For(ProviderKind kind) => kind switch
    {
        ProviderKind.Evergreen => Evergreen,
        ProviderKind.AlwaysBlue => AlwaysBlue,
        ProviderKind.WinGet => WinGet,
        ProviderKind.Chocolatey => Chocolatey,
        ProviderKind.Store => Store,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown source kind"),
    };
}
