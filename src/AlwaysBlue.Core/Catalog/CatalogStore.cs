// AlwaysBlue.Core: reads and validates catalog/<Name>.json files. Validation
// returns structured issues (the Test-WrappConfig pattern) so the host prints
// them and the GUI can badge them; an invalid entry is reported and skipped,
// never fatal to a run.
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml;

namespace AlwaysBlue.Catalog;

public sealed record CatalogIssue(string Entry, string FieldPath, string Severity, string Message);

public sealed record CatalogLoadResult(IReadOnlyList<CatalogEntry> Entries, IReadOnlyList<CatalogIssue> Issues)
{
    public bool HasErrors => Issues.Any(i => i.Severity == "Error");
}

/// <summary>One catalog file as an editor sees it: the entry when the JSON parses (even with validation errors), and its issues.</summary>
public sealed record CatalogFile(string Path, string Name, CatalogEntry? Entry, IReadOnlyList<CatalogIssue> Issues)
{
    public bool HasErrors => Issues.Any(i => i.Severity == "Error");
}

public sealed class CatalogStore
{
    private static readonly Regex NameRx = new(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$", RegexOptions.Compiled);

    /// <summary>The templates under templates\bundles (Packaging.Template when Source is BuiltIn).</summary>
    public static readonly string[] BuiltInTemplates = { "appease-msi", "appease-exe", "psadt-v4" };

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters = { new JsonStringEnumConverter() },
    };

    public string CatalogPath { get; }

    public CatalogStore(string catalogPath)
    {
        CatalogPath = catalogPath;
    }

    /// <summary>Every *.json in the catalog folder, validated. Files starting with '_' are templates and are skipped.</summary>
    public CatalogLoadResult LoadAll()
    {
        var entries = new List<CatalogEntry>();
        var issues = new List<CatalogIssue>();
        if (!Directory.Exists(CatalogPath))
        {
            issues.Add(new CatalogIssue("*", "Paths.CatalogPath", "Error", $"Catalog folder not found: {CatalogPath}"));
            return new CatalogLoadResult(entries, issues);
        }

        foreach (var file in Directory.EnumerateFiles(CatalogPath, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var baseName = Path.GetFileNameWithoutExtension(file);
            if (baseName.StartsWith('_')) continue;
            var entry = TryLoad(file, issues);
            if (entry is null) continue;
            if (!string.Equals(entry.Name, baseName, StringComparison.Ordinal))
                issues.Add(new CatalogIssue(baseName, "Name", "Error", $"Name '{entry.Name}' must equal the file name '{baseName}'"));
            var entryIssues = Validate(entry);
            issues.AddRange(entryIssues);
            if (entryIssues.All(i => i.Severity != "Error") && string.Equals(entry.Name, baseName, StringComparison.Ordinal))
                entries.Add(entry);
        }
        return new CatalogLoadResult(entries, issues);
    }

    /// <summary>
    /// Every catalog file, including the ones a run would skip: an entry with
    /// validation errors still comes back (so an editor can fix it), a file
    /// that is not JSON comes back with Entry null and the parse error.
    /// </summary>
    public IReadOnlyList<CatalogFile> ReadAll()
    {
        var files = new List<CatalogFile>();
        if (!Directory.Exists(CatalogPath)) return files;
        foreach (var file in Directory.EnumerateFiles(CatalogPath, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var baseName = Path.GetFileNameWithoutExtension(file);
            if (baseName.StartsWith('_')) continue;
            var issues = new List<CatalogIssue>();
            var entry = TryLoad(file, issues);
            if (entry is not null)
            {
                if (!string.Equals(entry.Name, baseName, StringComparison.Ordinal))
                    issues.Add(new CatalogIssue(baseName, "Name", "Error", $"Name '{entry.Name}' must equal the file name '{baseName}'"));
                issues.AddRange(Validate(entry));
            }
            files.Add(new CatalogFile(file, baseName, entry, issues));
        }
        return files;
    }

    public string PathFor(string name) => Path.Combine(CatalogPath, name + ".json");

    public CatalogEntry? TryLoad(string file, List<CatalogIssue> issues)
    {
        var baseName = Path.GetFileNameWithoutExtension(file);
        try
        {
            var json = File.ReadAllText(file);
            var entry = JsonSerializer.Deserialize<CatalogEntry>(json, JsonOptions);
            if (entry is null)
            {
                issues.Add(new CatalogIssue(baseName, "*", "Error", "File is empty"));
                return null;
            }
            return entry;
        }
        catch (JsonException ex)
        {
            issues.Add(new CatalogIssue(baseName, ex.Path ?? "*", "Error", $"Invalid JSON: {ex.Message}"));
            return null;
        }
        catch (IOException ex)
        {
            issues.Add(new CatalogIssue(baseName, "*", "Error", $"Cannot read: {ex.Message}"));
            return null;
        }
    }

    public void Save(CatalogEntry entry)
    {
        Directory.CreateDirectory(CatalogPath);
        var path = Path.Combine(CatalogPath, entry.Name + ".json");
        var json = JsonSerializer.Serialize(entry, JsonOptions);
        State.AtomicFile.WriteAllText(path, json);
    }

    public static IReadOnlyList<CatalogIssue> Validate(CatalogEntry e)
    {
        var issues = new List<CatalogIssue>();
        void Error(string path, string msg) => issues.Add(new CatalogIssue(e.Name, path, "Error", msg));
        void Warn(string path, string msg) => issues.Add(new CatalogIssue(e.Name, path, "Warning", msg));

        if (string.IsNullOrWhiteSpace(e.Name) || !NameRx.IsMatch(e.Name))
            Error("Name", "Name is required: letters, digits, '.', '-' and '_' only");
        if (string.IsNullOrWhiteSpace(e.DisplayName))
            Warn("DisplayName", "DisplayName is empty; the Name will be shown instead");
        if (string.IsNullOrWhiteSpace(e.Source.App))
            Error("Source.App", "Source.App is required (the app function name)");
        foreach (var (key, value) in e.Source.Select)
        {
            // A value that changes with every release makes the filter stop matching at the next one.
            if (string.IsNullOrWhiteSpace(value)) continue;
            var v = value.Trim();
            var releaseSpecific = key.EndsWith("Date", StringComparison.OrdinalIgnoreCase) || key.Contains("Time", StringComparison.OrdinalIgnoreCase)
                || key.Equals("Revision", StringComparison.OrdinalIgnoreCase) || key.Equals("Build", StringComparison.OrdinalIgnoreCase)
                || Regex.IsMatch(v, @"^v?\d+([._-]\d+)*$")
                || DateTime.TryParse(v, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AllowWhiteSpaces, out _);
            // An MSI's ProductCode or PackageCode, or another GUID: new in every release, so the filter holds the app on one.
            // An UpgradeCode is the GUID that stays the same across releases.
            var perRelease = key.Equals("ProductCode", StringComparison.OrdinalIgnoreCase) || key.Equals("PackageCode", StringComparison.OrdinalIgnoreCase)
                || (!key.Contains("Upgrade", StringComparison.OrdinalIgnoreCase)
                    && Regex.IsMatch(v, @"^\{?[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\}?$"));
            if (perRelease)
                Warn($"Source.Select.{key}", $"'{v}' is new in every release (like an MSI's ProductCode), so this filter keeps the app on the one release that has it and newer versions are never taken; remove it (filter on Channel, Architecture, Type, Language ...)");
            else if (releaseSpecific)
                Warn($"Source.Select.{key}", $"'{v}' changes with every release, so this filter will stop matching at the next one; remove it (filter on Channel, Architecture, Type, Language ...)");
            else if (v.Equals("N/A", StringComparison.OrdinalIgnoreCase))
                Warn($"Source.Select.{key}", "'N/A' is a feed's filler value, not something to filter on; remove it");
        }
        for (var i = 0; i < (e.Source.Where?.Count ?? 0); i++)
        {
            var c = e.Source.Where![i];
            var at = $"Source.Where[{i}]";
            if (string.IsNullOrWhiteSpace(c.Property))
                Error(at, "A filter condition needs a Property (Architecture, Type, Version ...)");
            if (!SelectFilter.IsKnown(c.Op))
                Error($"{at}.Op", $"'{c.Op}' is not a filter operator; use one of {string.Join(", ", SelectFilter.Ops.Select(o => o.Op))}");
            else if (c.Op == "matches" && !string.IsNullOrWhiteSpace(c.Value) && !SelectFilter.IsValidRegex(c.Value, out var regexError))
                Error($"{at}.Value", $"Invalid regex: {regexError}");
            else if (SelectFilter.IsInert(c) && !string.IsNullOrWhiteSpace(c.Property))
                Warn($"{at}.Value", $"{c.Property} {SelectFilter.Label(c.Op)} has no value, so it filters nothing; give it one or remove it");
        }
        for (var i = 0; i < e.Integrity.Checks.Count; i++)
        {
            var c = e.Integrity.Checks[i];
            var at = $"Integrity.Checks[{i}]";
            if (!string.IsNullOrWhiteSpace(c.Archive) && string.IsNullOrWhiteSpace(c.In)) Error(at, $"{c.Do} with Archive needs In: the file inside the archive to look at");
            switch (c.Do)
            {
                case IntegrityCheckAction.TextVersion:
                    if (string.IsNullOrWhiteSpace(c.In)) Error(at, "TextVersion needs In: the text file to read");
                    if (!string.IsNullOrWhiteSpace(c.Pattern)) { try { _ = new Regex(c.Pattern); } catch (ArgumentException ex) { Error(at, $"Pattern is not a valid regex: {ex.Message}"); } }
                    break;
                case IntegrityCheckAction.Hash:
                    if (string.IsNullOrWhiteSpace(c.Value) || !Regex.IsMatch(c.Value.Trim(), "^[0-9A-Fa-f]{64}$")) Error(at, "Hash needs Value: the file's SHA-256 (64 hex characters)");
                    break;
                case IntegrityCheckAction.Script:
                    if (string.IsNullOrWhiteSpace(c.Inline) && string.IsNullOrWhiteSpace(c.File)) Error(at, "Script needs Inline or File");
                    break;
            }
            if (c.Do is IntegrityCheckAction.Hash or IntegrityCheckAction.Signature && c.OnMismatch != MismatchAction.Fail)
                Warn(at, $"{c.Do} finds no version, so OnMismatch is not used");
        }
        if (e.AlwaysBlueId == Guid.Empty)
            Error("AlwaysBlueId", "AlwaysBlueId must be a non-empty GUID");

        if (e.Version.Scheme == VersionScheme.Pattern)
        {
            if (string.IsNullOrWhiteSpace(e.Version.Pattern))
                Error("Version.Pattern", "Version.Pattern is required when Scheme is Pattern");
            else
            {
                try { _ = new Regex(e.Version.Pattern); }
                catch (ArgumentException ex) { Error("Version.Pattern", $"Invalid regex: {ex.Message}"); }
            }
        }
        if (e.Version.Policy == VersionPolicy.Pinned && string.IsNullOrWhiteSpace(e.Version.Max))
            Error("Version.Max", "Version.Max is required when Policy is Pinned");

        // A Store app downloads nothing: integrity and packaging do not apply (Intune installs it from the Store).
        var downloads = Sources.SourceKinds.Downloads(e.Source.Provider);
        if (downloads && e.Integrity.Sha256 == Sha256Policy.Pinned && string.IsNullOrWhiteSpace(e.Integrity.KnownSha256))
            Error("Integrity.KnownSha256", "Integrity.KnownSha256 is required when Sha256 is Pinned");
        if (downloads && e.Integrity.Authenticode == AuthenticodePolicy.None && e.Integrity.Sha256 == Sha256Policy.Ignore)
            Warn("Integrity.Sha256", "Neither the signature nor the vendor's hash is checked: only the hash recorded at the first download proves later copies of a version; add a check under Integrity.Checks or pin a hash");
        else if (downloads && e.Integrity.Authenticode == AuthenticodePolicy.None && e.Integrity.Sha256 != Sha256Policy.Pinned)
            Warn("Integrity.Authenticode", "Unsigned vendor: consider Sha256 = Pinned so the download is still proven");
        if (downloads && e.Integrity.Authenticode == AuthenticodePolicy.Required && e.Integrity.SignerSubjects.Count == 0 && e.Integrity.SignerThumbprints.Count == 0)
            Warn("Integrity.SignerSubjects", "Authenticode is Required but no signer is listed; any valid signature will be accepted");
        if (!downloads && e.Packaging.Enabled)
            Warn("Packaging.Enabled", "A Microsoft Store app is not packaged: Intune installs it from the Store, so the packaging settings are not used");
        if (!downloads && e.Source.Select.Any(kv => !string.IsNullOrWhiteSpace(kv.Value)))
            Warn("Source.Select", "A Microsoft Store app is one app with no downloads to choose from: remove the filter (" + string.Join(", ", e.Source.Select.Where(kv => !string.IsNullOrWhiteSpace(kv.Value)).Select(kv => $"{kv.Key}={kv.Value}")) + "), or it matches nothing");
        if (!downloads && string.IsNullOrWhiteSpace(e.Assignment.EvaluationGroup))
            Warn("Assignment.EvaluationGroup", "No evaluation group: the Store app is added to Intune but assigned to nobody");

        if (!TryDuration(e.Schedule.Every, out var every) || every <= TimeSpan.Zero)
            Error("Schedule.Every", $"'{e.Schedule.Every}' is not a duration: in the editor type it in words (every 6 hours, 2 days); the file keeps ISO 8601 (PT6H, P2D)");
        if (e.Schedule.Jitter is not null && !TryDuration(e.Schedule.Jitter, out _))
            Error("Schedule.Jitter", $"'{e.Schedule.Jitter}' is not a duration: type the random delay in words (30 minutes, 2 hours) or as ISO 8601 (PT30M)");
        if (e.Schedule.At is not null && !TimeOnly.TryParseExact(e.Schedule.At, "HH:mm", out _))
            Error("Schedule.At", $"'{e.Schedule.At}' is not HH:mm");
        foreach (var b in e.Schedule.Blackout)
        {
            if (!Scheduling.ScheduleEvaluator.IsBlackoutToken(b))
                Error("Schedule.Blackout", $"'{b}' is neither a weekday (Mon..Sun) nor a date (yyyy-MM-dd)");
        }
        foreach (var d in e.Schedule.Days)
        {
            if (!Scheduling.ScheduleEvaluator.IsDayToken(d))
                Error("Schedule.Days", $"'{d}' is not a weekday (Mon..Sun)");
        }
        if (e.Schedule.Grace is not null && (!TryDuration(e.Schedule.Grace, out var grace) || grace < TimeSpan.Zero))
            Error("Schedule.Grace", $"'{e.Schedule.Grace}' is not a duration: type it in words (6 hours, 1 day) or as ISO 8601 (PT6H)");
        if (e.Schedule.Frequency == ScheduleFrequency.Weekly && e.Schedule.Days.Count == 0)
            Warn("Schedule.Days", "Weekly with no Days runs on Mondays");
        if (e.Schedule.Frequency != ScheduleFrequency.Interval && e.Schedule.Jitter is not null)
            Warn("Schedule.Jitter", "Jitter only applies to Interval schedules; Daily and Weekly run at their slot");

        if (e.Packaging.Enabled && downloads)
        {
            if (e.Packaging.Source == PackagingSource.TemplateBundle && string.IsNullOrWhiteSpace(e.Packaging.TemplateBundle))
                Error("Packaging.TemplateBundle", "Packaging.TemplateBundle is required when Source is TemplateBundle (the bundle that seeds the first version)");
            if (e.Packaging.Source == PackagingSource.BuiltIn)
            {
                var template = e.Packaging.Template?.Trim() ?? "";
                if (template.Length == 0)
                    Error("Packaging.Template", $"Packaging.Template is required when Source is BuiltIn ({string.Join(", ", BuiltInTemplates)})");
                else if (!BuiltInTemplates.Contains(template, StringComparer.OrdinalIgnoreCase))
                    Error("Packaging.Template", $"'{template}' is not a built-in template (there are: {string.Join(", ", BuiltInTemplates)})");
                else if (string.Equals(template, "psadt-v4", StringComparison.OrdinalIgnoreCase))
                {
                    // psadt-v4 takes an MSI or an EXE; its default detection (the MSI's ProductCode) only fits an MSI.
                    if (e.Packaging.Detection.Mode == DetectionMode.FromTemplate)
                        Warn("Packaging.Detection.Mode", "psadt-v4 detects by the MSI's ProductCode; for an EXE installer choose FileVersion or RegistryDisplayVersion");
                    if (string.IsNullOrWhiteSpace(e.Packaging.InstallArgs))
                        Warn("Packaging.InstallArgs", "psadt-v4 runs an EXE with InstallArgs: without its silent switch (/S, /quiet ...) it may wait for a click (an MSI is always silent)");
                }
                else if (string.Equals(template, "appease-exe", StringComparison.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrWhiteSpace(e.Packaging.InstallArgs))
                        Warn("Packaging.InstallArgs", "appease-exe runs the installer with InstallArgs: without its silent switch (/S, /quiet ...) it may wait for a click");
                    if (e.Packaging.Detection.Mode == DetectionMode.FromTemplate)
                        Error("Packaging.Detection.Mode", "appease-exe has no detection of its own: choose FileVersion or RegistryDisplayVersion");
                    if (e.Packaging.Detection.Mode == DetectionMode.Msi)
                        Error("Packaging.Detection.Mode", "Msi detection needs an MSI installer; appease-exe installs an EXE");
                }
                // appease-msi with FromTemplate detects by the MSI's ProductCode (the template's DefaultDetection).
            }
            if (e.Packaging.Detection.Mode == DetectionMode.FileVersion && string.IsNullOrWhiteSpace(e.Packaging.Detection.Path))
                Error("Packaging.Detection.Path", "FileVersion detection needs the path of the file whose version proves the install");
            if (e.Packaging.Detection.Mode == DetectionMode.RegistryDisplayVersion)
            {
                if (string.IsNullOrWhiteSpace(e.Packaging.Detection.DisplayNamePattern))
                    Error("Packaging.Detection.DisplayNamePattern", "RegistryDisplayVersion needs a regex on the uninstall entry's DisplayName");
                else
                {
                    try { _ = new Regex(e.Packaging.Detection.DisplayNamePattern); }
                    catch (ArgumentException ex) { Error("Packaging.Detection.DisplayNamePattern", $"Invalid regex: {ex.Message}"); }
                }
            }
            var p = e.Packaging.Prepare;
            if (!p.PlaceInstaller && string.IsNullOrWhiteSpace(p.SetupFile))
                Error("Packaging.Prepare.SetupFile", "SetupFile is required when PlaceInstaller is false (which file in the binary folder is the installer?)");
            for (var i = 0; i < p.Steps.Count; i++)
            {
                var s = p.Steps[i];
                var at = $"Packaging.Prepare.Steps[{i}]";
                switch (s.Do)
                {
                    case PrepareAction.Expand or PrepareAction.Copy or PrepareAction.Move:
                        if (string.IsNullOrWhiteSpace(s.Source)) Error(at, $"{s.Do} needs Source");
                        if (string.IsNullOrWhiteSpace(s.To)) Error(at, $"{s.Do} needs To");
                        break;
                    case PrepareAction.Delete:
                        if (string.IsNullOrWhiteSpace(s.Path)) Error(at, "Delete needs Path");
                        break;
                    case PrepareAction.Rename:
                        if (string.IsNullOrWhiteSpace(s.Path) || string.IsNullOrWhiteSpace(s.NewName)) Error(at, "Rename needs Path and NewName");
                        break;
                    case PrepareAction.SetIcon:
                        if (string.IsNullOrWhiteSpace(s.Path)) Error(at, "SetIcon needs Path (a PNG or JPEG; {{Icon}} is the image the run resolved for the app)");
                        break;
                    case PrepareAction.SetJson:
                        if (string.IsNullOrWhiteSpace(s.JsonPath) || s.Value is null) Error(at, "SetJson needs JsonPath and Value");
                        break;
                    case PrepareAction.ReplaceText:
                        if (string.IsNullOrWhiteSpace(s.File) || string.IsNullOrWhiteSpace(s.Find) || s.Replace is null) Error(at, "ReplaceText needs File, Find and Replace");
                        else { try { _ = new Regex(s.Find); } catch (ArgumentException ex) { Error(at, $"Find is not a valid regex: {ex.Message}"); } }
                        break;
                    case PrepareAction.Script:
                        if (string.IsNullOrWhiteSpace(s.File) && string.IsNullOrWhiteSpace(s.Inline)) Error(at, "Script needs File or Inline");
                        break;
                }
            }
            if (e.Packaging.Source == PackagingSource.BuiltIn && string.IsNullOrWhiteSpace(e.Packaging.Template))
                Error("Packaging.Template", "Packaging.Template is required when Source is BuiltIn");
            if (e.Packaging.Source == PackagingSource.BuiltIn && e.Packaging.Detection.Mode == DetectionMode.FromTemplate)
                Warn("Packaging.Detection.Mode", "Built-in templates need a detection source (Msi, RegistryDisplayVersion or FileVersion)");
            if (e.Packaging.Detection.Mode == DetectionMode.RegistryDisplayVersion && string.IsNullOrWhiteSpace(e.Packaging.Detection.DisplayNamePattern))
                Error("Packaging.Detection.DisplayNamePattern", "DisplayNamePattern is required for RegistryDisplayVersion detection");
            if (e.Packaging.Detection.Mode == DetectionMode.FileVersion && string.IsNullOrWhiteSpace(e.Packaging.Detection.Path))
                Error("Packaging.Detection.Path", "Path is required for FileVersion detection");
        }

        if (e.Publish.Enabled)
        {
            if (!e.Packaging.Enabled && downloads)
                Error("Publish.Enabled", "Publish needs Packaging.Enabled");
            // No tenants listed means every tenant the bundle routes to (Publish refuses an unrouted bundle with AB4007).
            if (e.Publish.Intune.Tenants.Count > 0 && e.Publish.Intune.Mode != IntunePublishMode.Stage && string.IsNullOrWhiteSpace(e.Assignment.EvaluationGroup))
                Error("Assignment.EvaluationGroup", "An evaluation group is required to publish to Intune (or use Mode = Stage)");
        }

        foreach (var ev in e.Notify.On.Where(ev => !Pipeline.NotifyEvents.IsAppEvent(ev)))
            Error("Notify.On", $"'{ev}' is not a notification event ({string.Join(", ", Pipeline.NotifyEvents.AppEvents)})");

        return issues;
    }

    internal static bool TryDuration(string? value, out TimeSpan result)
    {
        result = TimeSpan.Zero;
        if (string.IsNullOrWhiteSpace(value)) return false;
        try { result = XmlConvert.ToTimeSpan(value); return true; }
        catch (FormatException) { return false; }
    }
}
