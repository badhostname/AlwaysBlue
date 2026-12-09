// AlwaysBlue.Core: the per-app policy file (catalog/<Name>.json). One entry
// describes everything the pipeline needs to know about an app: where its
// versions come from, how to judge a version, how to prove a download, when
// to check, how to package, where to publish and who to tell.
using System.Text.Json.Serialization;

namespace AlwaysBlue.Catalog;

public sealed class CatalogEntry
{
    /// <summary>The "$schema" line editors use for completion; kept as written so a save does not drop it.</summary>
    [JsonPropertyName("$schema")]
    [JsonPropertyOrder(-10)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Schema { get; set; }

    /// <summary>File-name identity: catalog/&lt;Name&gt;.json. Letters, digits, '.', '-', '_'.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>A deep copy (through JSON), for editors that must not touch the loaded entry until Save.</summary>
    public CatalogEntry Clone()
        => System.Text.Json.JsonSerializer.Deserialize<CatalogEntry>(System.Text.Json.JsonSerializer.Serialize(this, CatalogStore.JsonOptions), CatalogStore.JsonOptions)!;

    public string DisplayName { get; set; } = string.Empty;

    /// <summary>Vendor or publisher; becomes Wrapp's App.Company.</summary>
    public string Company { get; set; } = string.Empty;

    /// <summary>Stable lineage id written into the Intune app's Notes field so every version of this app can be found.</summary>
    public Guid AlwaysBlueId { get; set; } = Guid.NewGuid();

    public bool Enabled { get; set; } = true;

    /// <summary>Lower runs first within a tick. Default 100.</summary>
    public int Priority { get; set; } = 100;

    public SourceSpec Source { get; set; } = new();
    public VersionSpec Version { get; set; } = new();
    public IntegritySpec Integrity { get; set; } = new();
    public ScheduleSpec Schedule { get; set; } = new();
    public PackagingSpec Packaging { get; set; } = new();
    public PublishSpec Publish { get; set; } = new();
    public AssignmentSpec Assignment { get; set; } = new();
    public NotifySpec Notify { get; set; } = new();
    public EvaluationSpec Evaluation { get; set; } = new();

    /// <summary>Free-form notes for technicians; never used by the pipeline.</summary>
    public string Comment { get; set; } = string.Empty;
}

public enum ProviderKind
{
    Evergreen,
    AlwaysBlue,
    /// <summary>A winget package, read from the winget-pkgs manifests on GitHub (Get-AlwaysBlueWinGetVersion).</summary>
    WinGet,
    /// <summary>A Chocolatey package from the community feed: the vendor download its install script or
    /// VERIFICATION.txt names (Get-AlwaysBlueChocolateyVersion). Heuristic.</summary>
    Chocolatey,
    /// <summary>A Microsoft Store app by product ID (Get-AlwaysBlueStoreApp): published as Intune's Store app type,
    /// with nothing downloaded or packaged; Intune installs and updates it from the Store.</summary>
    Store,
}

public sealed class SourceSpec
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ProviderKind Provider { get; set; } = ProviderKind.Evergreen;

    /// <summary>
    /// What the source calls the app: the app function name for Evergreen (Get-EvergreenApp -Name &lt;App&gt;) and
    /// AlwaysBlue (Get-AlwaysBlueApp -Name &lt;App&gt;), the Package ID for WinGet (Get-AlwaysBlueWinGetVersion
    /// -PackageIdentifier &lt;App&gt;, case-sensitive, such as 7zip.7zip), the Package ID for Chocolatey
    /// (Get-AlwaysBlueChocolateyVersion -PackageId &lt;App&gt;, such as googlechrome), the product ID for Store
    /// (Get-AlwaysBlueStoreApp -ProductId &lt;App&gt;, such as 9WZDNCRFJ3PZ).
    /// </summary>
    public string App { get; set; } = string.Empty;

    /// <summary>
    /// Typed filter over the provider's output: property name to required
    /// value (case-insensitive). A missing or empty value means "any". The
    /// highest version among the matches is taken.
    /// </summary>
    public Dictionary<string, string?> Select { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Conditions beyond Select's "is", all of which must hold: <c>Version less than 2.0</c>, <c>Type is one of msi, exe</c>.
    /// Absent from the file when there are none. See <see cref="SelectFilter"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<SelectCondition>? Where { get; set; }

    /// <summary>
    /// Let scheduled runs use an app function whose manifest says Fragile (it scrapes a web page and breaks
    /// without notice). Off, such an app is only checked by Run now / --name.
    /// </summary>
    public bool AllowFragile { get; set; }

    /// <summary>Passed as -AppParams to the app function (FileDrop path, portal credentials reference, …).</summary>
    public Dictionary<string, string> AppParams { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Skip a release younger than this many days (stability guard). 0 = take immediately.</summary>
    public int MinReleaseAgeDays { get; set; }

    /// <summary>
    /// A script run over what the source returned, before the filter picks a candidate (Invoke-AlwaysBlueDiscoverScript):
    /// drop a build, fix a version string, add a property to filter on. Absent from the file when there is none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ScriptSpec? AfterDiscover { get; set; }
}

/// <summary>A technician's script: inline PowerShell, or a .ps1 beside the catalog.</summary>
public sealed class ScriptSpec
{
    public string? Inline { get; set; }
    public string? File { get; set; }
    public string? Comment { get; set; }
    [JsonIgnore] public bool IsEmpty => string.IsNullOrWhiteSpace(Inline) && string.IsNullOrWhiteSpace(File);
}

public enum VersionScheme { SystemVersion, SemVer, Pattern, Date }

public enum VersionPolicy { Any, MinorAndPatch, PatchOnly, Pinned }

public sealed class VersionSpec
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public VersionScheme Scheme { get; set; } = VersionScheme.SystemVersion;

    /// <summary>For Scheme = Pattern: a regex with named groups major, minor, patch, build and optionally prerelease.</summary>
    public string? Pattern { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public VersionPolicy Policy { get; set; } = VersionPolicy.Any;

    /// <summary>For Policy = Pinned: never take a version above this.</summary>
    public string? Max { get; set; }

    /// <summary>Raw version strings never to take.</summary>
    public List<string> Ignore { get; set; } = new();
}

/// <summary>IfProvided: compared when the source publishes one. Required: fails without one. Pinned: must equal KnownSha256. Ignore: the source's hash is not compared (the hash recorded when the version was first proven still applies).</summary>
public enum Sha256Policy { IfProvided, Required, Pinned, Ignore }

/// <summary>
/// Whether the version an installer carries (an .msi's ProductVersion, an .exe or .dll's version resource, an .msix's
/// package version) must match the discovered version. Default: an .msi must, other types are only reported.
/// Required: every type must. Warn logs the difference; Ignore does not compare it. Some vendors (Google Chrome's
/// MSI) never keep it in step.
/// </summary>
public enum InstallerVersionPolicy { Default, Required, Warn, Ignore }

public enum AuthenticodePolicy { Required, Preferred, None }

public sealed class IntegritySpec
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public Sha256Policy Sha256 { get; set; } = Sha256Policy.IfProvided;

    /// <summary>For Sha256 = Pinned: the hash the download must have.</summary>
    public string? KnownSha256 { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AuthenticodePolicy Authenticode { get; set; } = AuthenticodePolicy.Required;

    /// <summary>Accepted signer subjects (exact, case-insensitive) or substrings when prefixed with '~'.</summary>
    public List<string> SignerSubjects { get; set; } = new();

    public List<string> SignerThumbprints { get; set; } = new();

    public bool ScanWithDefender { get; set; }

    /// <summary>Whether the version inside the downloaded installer, whatever its type, must match the discovered version.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public InstallerVersionPolicy InstallerVersion { get; set; } = InstallerVersionPolicy.Default;

    /// <summary>
    /// Read only: this setting's name when it covered MSIs alone. Its Required meant "an MSI must match", which is
    /// Default now; Warn and Ignore keep their meaning. Never written.
    /// </summary>
    [JsonPropertyName("MsiVersion")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public InstallerVersionPolicy? LegacyMsiVersion
    {
        get => null;
        set
        {
            if (value is { } v)
                InstallerVersion = v == InstallerVersionPolicy.Required ? InstallerVersionPolicy.Default : v;
        }
    }

    /// <summary>
    /// The policy's own checks, run after the built-in ones by Test-AlwaysBlueDownloadCheck: the version written inside
    /// the download (TextVersion, FileVersion), an inner file's hash or signature, or a script. A check that finds a
    /// version compares it with the discovered one; OnMismatch says Fail, Warn or Adopt.
    /// </summary>
    public List<IntegrityCheck> Checks { get; set; } = new();
}

public enum IntegrityCheckAction { TextVersion, FileVersion, Hash, Signature, Script }

/// <summary>What to do when a check's version differs from the discovered one: fail the download (quarantined), only warn, or take the found version as the version of record.</summary>
public enum MismatchAction { Fail, Warn, Adopt }

/// <summary>One check in Integrity.Checks. Which fields matter depends on Do; unused fields stay null.</summary>
public sealed class IntegrityCheck
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public IntegrityCheckAction Do { get; set; }

    /// <summary>The file to look at: a glob relative to the download's folder, or to the archive's contents when Archive is set. Empty = the download itself.</summary>
    public string? In { get; set; }

    /// <summary>An archive (a glob beside the download, or the download itself) to look inside; extracted once per run.</summary>
    public string? Archive { get; set; }

    /// <summary>TextVersion: a regular expression whose first group is the version (default: a dotted number).</summary>
    public string? Pattern { get; set; }

    /// <summary>FileVersion: FileVersion (default) or ProductVersion from the version resource, or an MSI property name.</summary>
    public string? Property { get; set; }

    /// <summary>Hash: the SHA-256 the file must have.</summary>
    public string? Value { get; set; }

    /// <summary>Signature: accepted signers (exact, or a substring after ~) and thumbprints; empty = any valid signature.</summary>
    public List<string> SignerSubjects { get; set; } = new();
    public List<string> SignerThumbprints { get; set; } = new();

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public MismatchAction OnMismatch { get; set; } = MismatchAction.Fail;

    /// <summary>Script: inline PowerShell; it gets $AlwaysBlue (the download's context) and may return a version.</summary>
    public string? Inline { get; set; }

    /// <summary>Script: a .ps1 beside the catalog, instead of Inline.</summary>
    public string? File { get; set; }

    public string? Comment { get; set; }
}

/// <summary>How an app's checks are spread: every so often, every day at a time, or on some weekdays at a time.</summary>
public enum ScheduleFrequency { Interval, Daily, Weekly }

public sealed class ScheduleSpec
{
    /// <summary>Interval (Every, the default), Daily (every day at At) or Weekly (on Days at At).</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ScheduleFrequency Frequency { get; set; } = ScheduleFrequency.Interval;

    /// <summary>ISO 8601 duration between checks (P1D, PT6H, P7D). Interval only.</summary>
    public string Every { get; set; } = "P1D";

    /// <summary>Wall-clock time "HH:mm" (local). Daily and Weekly: the slot's time (03:00 when unset). Interval: the preferred time of day.</summary>
    public string? At { get; set; }

    /// <summary>Weekly: the weekdays (Mon, Tue ...) a slot falls on (Monday when empty).</summary>
    public List<string> Days { get; set; } = new();

    /// <summary>ISO 8601 duration a missed Daily or Weekly slot may still run late (the service was down at the time). PT6H when unset.</summary>
    public string? Grace { get; set; }

    /// <summary>When the schedule was last set (written by the editor and New-AlwaysBlueCatalogEntry): slots before it never fire.</summary>
    public DateTimeOffset? ConfiguredAt { get; set; }

    /// <summary>ISO 8601 duration of random spread added to the next check.</summary>
    public string? Jitter { get; set; }

    /// <summary>Weekday names (Sat, Sun) or dates (yyyy-MM-dd) on which nothing runs for this app.</summary>
    public List<string> Blackout { get; set; } = new();

    /// <summary>Publish only inside this window; discover and package any time.</summary>
    public MaintenanceWindowSpec? MaintenanceWindow { get; set; }

    /// <summary>Keep discovering, never package or publish.</summary>
    public bool Paused { get; set; }
}

public sealed class MaintenanceWindowSpec
{
    public string Start { get; set; } = "00:00";
    public string End { get; set; } = "23:59";
    public List<string> Days { get; set; } = new();
}

public enum PackagingSource { TemplateBundle, BuiltIn, Passthrough }

/// <summary>Where a new version's bundle starts from: the previous version's bundle (Wrapp's Upgrade Installer flow) or the template every time.</summary>
public enum UpgradeFrom { PreviousVersion, Template }

public sealed class PackagingSpec
{
    public bool Enabled { get; set; } = true;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public PackagingSource Source { get; set; } = PackagingSource.TemplateBundle;

    /// <summary>Path of a Wrapp bundle (authored in the Wrapp GUI) that seeds the first version; placeholders may be left literal.</summary>
    public string? TemplateBundle { get; set; }

    /// <summary>
    /// PreviousVersion (default): the new bundle is a copy of the last filled
    /// bundle, upgraded the way Wrapp's "Upgrade Installer" does it, so
    /// technician edits carry forward. Template: start from TemplateBundle every time.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public UpgradeFrom UpgradeFrom { get; set; } = UpgradeFrom.PreviousVersion;

    /// <summary>
    /// Root under which filled bundles are written as &lt;Company&gt;\&lt;Name&gt;\&lt;Version&gt;
    /// (Wrapp's default DirectoryFormat). Null = &lt;DataRoot&gt;\Work\Bundles\&lt;App&gt;\&lt;Version&gt;.
    /// </summary>
    public string? BundleRoot { get; set; }

    /// <summary>Post-download, pre-wrap preparation of the new bundle.</summary>
    public PrepareSpec Prepare { get; set; } = new();

    /// <summary>Built-in template name under templates/bundles (appease-msi, appease-exe, psadt-v4).</summary>
    public string Template { get; set; } = "appease-exe";

    public string InstallArgs { get; set; } = string.Empty;

    public bool Sign { get; set; }

    public DetectionSpec Detection { get; set; } = new();

    /// <summary>Extra placeholder values the template may use ({{Name}} -> value).</summary>
    public Dictionary<string, string> Placeholders { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// What happens to the new bundle between the download and the wrap: the
/// installer lands in the binary folder (B/ or Files/), files named in Keep
/// survive the upgrade, then the Steps run in order. Paths in steps take the
/// placeholders {{Installer}}, {{Staging}}, {{Bundle}}, {{Binaries}},
/// {{Previous}}, {{Version}}, {{DotVersion}}, {{Name}}, {{Company}}; a
/// relative Source is under the staging folder, a relative To/Path/File is
/// under the new bundle.
/// </summary>
public sealed class PrepareSpec
{
    /// <summary>Copy the downloaded installer into the binary folder (false when a step extracts the real installer from an archive).</summary>
    public bool PlaceInstaller { get; set; } = true;

    /// <summary>Globs (relative to the binary folder) that survive the upgrade: transforms, patches, answer files. Everything else in the folder is replaced, as Wrapp does.</summary>
    public List<string> Keep { get; set; } = new();

    /// <summary>Glob (relative to the binary folder) naming the file App.EXEFile or App.MSIFile should point at after the steps. Default: the placed installer.</summary>
    public string? SetupFile { get; set; }

    public List<PrepareStep> Steps { get; set; } = new();
}

public enum PrepareAction { Expand, Copy, Move, Delete, Rename, SetJson, ReplaceText, SetIcon, Script }

/// <summary>One preparation step. Which fields matter depends on Do; unused fields stay null.</summary>
public sealed class PrepareStep
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public PrepareAction Do { get; set; }

    /// <summary>Expand, Copy, Move: a file or glob (relative to staging).</summary>
    public string? Source { get; set; }

    /// <summary>Expand, Copy, Move: destination folder, or destination file when Source names one file (relative to the bundle).</summary>
    public string? To { get; set; }

    /// <summary>Delete, Rename: a file or glob (relative to the bundle). SetIcon: the PNG or JPEG to copy into Icon\ ({{Icon}} is the image the run resolved for the app).</summary>
    public string? Path { get; set; }

    /// <summary>Rename: the new file name.</summary>
    public string? NewName { get; set; }

    /// <summary>SetIcon: the icon's file stem (default App.Name).</summary>
    public string? Name { get; set; }

    /// <summary>SetIcon: replace an icon the bundle already has (default true).</summary>
    public bool Force { get; set; } = true;

    /// <summary>SetJson, ReplaceText, Script: the file (relative to the bundle; Script may also be relative to the catalog folder). SetJson defaults to Script/Config.json.</summary>
    public string? File { get; set; }

    /// <summary>SetJson: dotted path with [index] for arrays, e.g. Script.IntunePackager.Packages[0].InstallCommand.</summary>
    public string? JsonPath { get; set; }

    /// <summary>SetJson: the value (string, number or boolean).</summary>
    public System.Text.Json.JsonElement? Value { get; set; }

    /// <summary>ReplaceText: a regular expression.</summary>
    public string? Find { get; set; }

    /// <summary>ReplaceText: the replacement (regex substitutions allowed).</summary>
    public string? Replace { get; set; }

    /// <summary>Script: inline PowerShell instead of File. The step receives $AlwaysBlue (a hashtable of the paths and values above).</summary>
    public string? Inline { get; set; }

    /// <summary>When true (default) a step whose source matches nothing fails the app; when false it is logged and skipped.</summary>
    public bool Required { get; set; } = true;

    public string? Comment { get; set; }
}

public enum DetectionMode { FromTemplate, Msi, RegistryDisplayVersion, FileVersion }

public sealed class DetectionSpec
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public DetectionMode Mode { get; set; } = DetectionMode.FromTemplate;

    public string? DisplayNamePattern { get; set; }

    public string? Path { get; set; }
}

public enum IntunePublishMode { NewVersion, UpdateContent, Stage }

public sealed class PublishSpec
{
    public bool Enabled { get; set; }
    public IntunePublishSpec Intune { get; set; } = new();
    public ConfigMgrPublishSpec ConfigMgr { get; set; } = new();
}

public sealed class IntunePublishSpec
{
    public List<string> Tenants { get; set; } = new();

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public IntunePublishMode Mode { get; set; } = IntunePublishMode.NewVersion;

    public bool Supersede { get; set; } = true;
}

public sealed class ConfigMgrPublishSpec
{
    public List<string> Sites { get; set; } = new();
    public bool Distribute { get; set; } = true;
}

public sealed class AssignmentSpec
{
    public string? EvaluationGroup { get; set; }
    public string Intent { get; set; } = "available";
    public string? SelfServiceGroup { get; set; }
}

public sealed class NotifySpec
{
    public List<string> On { get; set; } = new() { "NewVersion", "Failure" };
    public List<string> To { get; set; } = new();
    public List<string> AssignTo { get; set; } = new();
    public int ReminderDays { get; set; } = 7;
}

/// <summary>What a technician does with a new version before it leaves the evaluation ring; the checklist goes into the NewVersion mail.</summary>
public sealed class EvaluationSpec
{
    /// <summary>The checklist, one line per step ("Install on a test device", "Open a document" ...).</summary>
    public List<string> Steps { get; set; } = new();

    /// <summary>When a version is rejected, remove its Intune app (a later phase); recorded now, acted on later.</summary>
    public bool RemoveOnReject { get; set; }
}
