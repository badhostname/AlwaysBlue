// AlwaysBlue: what a dropdown shows versus what the app policy stores. The
// file keeps the enum names (TemplateBundle, IfProvided, ...); technicians
// see plain words. Combos bind SelectedValue to the stored value and show
// Label (DisplayMemberPath="Label" SelectedValuePath="Value").
using AlwaysBlue.Catalog;
using AlwaysBlue.Sources;

namespace AlwaysBlue.ViewModels;

/// <summary>One dropdown item: the stored value and the words shown for it.</summary>
public sealed record Choice(object Value, string Label)
{
    public override string ToString() => Label;
}

public static class Choices
{
    /// <summary>The words a dropdown shows for <paramref name="value"/> (the value itself when no choice has it).</summary>
    public static string LabelOf(IEnumerable<Choice> choices, object value) => choices.FirstOrDefault(c => c.Value.Equals(value))?.Label ?? value.ToString() ?? "";

    /// <summary>Every source kind, labelled as SourceKinds names it (Evergreen, AlwaysBlue (custom app), winget).</summary>
    public static readonly Choice[] Provider = SourceKinds.All.Select(k => new Choice(k.Kind, k.DisplayName)).ToArray();

    public static readonly Choice[] Frequency =
    {
        new(ScheduleFrequency.Interval, "Every so often (interval)"),
        new(ScheduleFrequency.Daily, "Every day at a time"),
        new(ScheduleFrequency.Weekly, "On some weekdays at a time"),
    };

    public static readonly Choice[] Scheme =
    {
        new(VersionScheme.SystemVersion, "Dotted numbers (1.2.3.4)"),
        new(VersionScheme.SemVer, "Semantic (1.2.3-beta)"),
        new(VersionScheme.Pattern, "My pattern (regex)"),
        new(VersionScheme.Date, "Date"),
    };

    public static readonly Choice[] VersionPolicy =
    {
        new(Catalog.VersionPolicy.Any, "Every newer version"),
        new(Catalog.VersionPolicy.MinorAndPatch, "Same major version only"),
        new(Catalog.VersionPolicy.PatchOnly, "Patches only"),
        new(Catalog.VersionPolicy.Pinned, "Never above a maximum"),
    };

    public static readonly Choice[] Sha256 =
    {
        new(Sha256Policy.IfProvided, "Check when available"),
        new(Sha256Policy.Required, "Required"),
        new(Sha256Policy.Pinned, "Must match a pinned hash"),
        new(Sha256Policy.Ignore, "Don't compare the vendor's hash"),
    };

    public static readonly Choice[] CheckVerb =
    {
        new(IntegrityCheckAction.TextVersion, "Version in a text file"),
        new(IntegrityCheckAction.FileVersion, "A file's version"),
        new(IntegrityCheckAction.Hash, "A file's SHA256"),
        new(IntegrityCheckAction.Signature, "A file's signature"),
        new(IntegrityCheckAction.Script, "A script"),
    };

    public static readonly Choice[] Mismatch =
    {
        new(MismatchAction.Fail, "Fail if different"),
        new(MismatchAction.Warn, "Warn if different"),
        new(MismatchAction.Adopt, "Adopt if different"),
    };

    public static readonly Choice[] InstallerVersion =
    {
        new(InstallerVersionPolicy.Default, "An MSI must match; other files only warn"),
        new(InstallerVersionPolicy.Required, "Must match, whatever the file type"),
        new(InstallerVersionPolicy.Warn, "Warn when it differs"),
        new(InstallerVersionPolicy.Ignore, "Ignore the installer's version"),
    };

    public static readonly Choice[] Authenticode =
    {
        new(AuthenticodePolicy.Required, "Required"),
        new(AuthenticodePolicy.Preferred, "Check when signed"),
        new(AuthenticodePolicy.None, "Don't check"),
    };

    public static readonly Choice[] PackagingSource =
    {
        new(Catalog.PackagingSource.TemplateBundle, "My Wrapp template"),
        new(Catalog.PackagingSource.BuiltIn, "Built-in template"),
        new(Catalog.PackagingSource.Passthrough, "No bundle (download only)"),
    };

    public static readonly Choice[] UpgradeFrom =
    {
        new(Catalog.UpgradeFrom.PreviousVersion, "Last version's bundle"),
        new(Catalog.UpgradeFrom.Template, "The template"),
    };

    public static readonly Choice[] Detection =
    {
        new(DetectionMode.FromTemplate, "Keep the template's"),
        new(DetectionMode.Msi, "MSI product code"),
        new(DetectionMode.RegistryDisplayVersion, "Installed-programs entry"),
        new(DetectionMode.FileVersion, "File version"),
    };

    public static readonly Choice[] IntuneMode =
    {
        new(IntunePublishMode.NewVersion, "New app per version"),
        new(IntunePublishMode.UpdateContent, "Update the existing app"),
        new(IntunePublishMode.Stage, "Upload only (not assigned)"),
    };

    public static readonly Choice[] Intent =
    {
        new("available", "Available"),
        new("required", "Required"),
        new("uninstall", "Uninstall"),
        new("availablewithoutenrollment", "Available without enrollment"),
    };

    /// <summary>How a tenant signs in (TenantConfig.AuthFlow's words stored; the Settings Tenants editor shows these).</summary>
    public static readonly Choice[] AuthFlow =
    {
        new("Interactive", "Sign in with your account"),
        new("DeviceCode", "Sign in with a device code"),
        new("ClientSecret", "App-only (secret reference)"),
        new("ClientCert", "App-only (certificate)"),
        new("ManagedIdentity", "App-only (managed identity)"),
    };

    /// <summary>The built-in templates (templates\bundles\&lt;name&gt;): the folder name stored, and what each one does.</summary>
    public static readonly Choice[] BuiltInTemplate =
    {
        new("appease-msi", "appease-msi: one MSI, detected by its product code"),
        new("appease-exe", "appease-exe: one EXE with the install arguments"),
        new("psadt-v4", "psadt-v4: PSADT v4 bundle (MSI or EXE)"),
    };

    /// <summary>Where a version stands with the technician evaluating it (the Evaluation dialog and `AlwaysBlueService evaluate`).</summary>
    public static readonly Choice[] EvaluationStatus =
    {
        new(State.EvaluationStatus.Pending, "Pending: nobody has taken it yet"),
        new(State.EvaluationStatus.InProgress, "In progress: being evaluated"),
        new(State.EvaluationStatus.Approved, "Approved"),
        new(State.EvaluationStatus.Rejected, "Rejected"),
    };

    /// <summary>Short words for an evaluation status, for lists and cards.</summary>
    public static string EvaluationLabel(State.EvaluationStatus? status) => status switch
    {
        State.EvaluationStatus.Pending => "Pending",
        State.EvaluationStatus.InProgress => "In progress",
        State.EvaluationStatus.Approved => "Approved",
        State.EvaluationStatus.Rejected => "Rejected",
        _ => "Not started",
    };

    public static readonly Choice[] Verb =
    {
        new(PrepareAction.Expand, "Expand (unzip)"),
        new(PrepareAction.Copy, "Copy"),
        new(PrepareAction.Move, "Move"),
        new(PrepareAction.Delete, "Delete"),
        new(PrepareAction.Rename, "Rename"),
        new(PrepareAction.SetJson, "Set a Config.json value"),
        new(PrepareAction.ReplaceText, "Replace text"),
        new(PrepareAction.SetIcon, "Set the bundle's icon"),
        new(PrepareAction.Script, "Run a script"),
    };

    /// <summary>Schedule intervals: the label shown and the ISO 8601 duration stored.</summary>
    public static readonly (string Label, string Iso)[] Every =
    {
        ("Every hour", "PT1H"),
        ("Every 6 hours", "PT6H"),
        ("Every 12 hours", "PT12H"),
        ("Daily", "P1D"),
        ("Every 2 days", "P2D"),
        ("Weekly", "P7D"),
        ("Every 2 weeks", "P14D"),
        ("Every 30 days", "P30D"),
    };

    public static readonly string[] EveryLabels = Every.Select(e => e.Label).ToArray();

    /// <summary>"PT6H" -> "Every 6 hours"; another duration in words ("Every 3 days"); text that is no duration as it is.</summary>
    public static string EveryToLabel(string? iso)
    {
        var t = (iso ?? "").Trim();
        foreach (var (label, value) in Every)
            if (string.Equals(value, t, StringComparison.OrdinalIgnoreCase)) return label;
        return Scheduling.ScheduleEvaluator.TryDuration(t, out _) ? "Every " + Scheduling.DurationWords.ToWords(t) : t;
    }

    /// <summary>"Every 6 hours" -> "PT6H"; "every 3 days", "90 minutes" and PT2H are read too; other text passes through (and fails validation).</summary>
    public static string EveryFromLabel(string? text)
    {
        var t = (text ?? "").Trim();
        foreach (var (label, value) in Every)
            if (string.Equals(label, t, StringComparison.OrdinalIgnoreCase)) return value;
        var words = t.StartsWith("every ", StringComparison.OrdinalIgnoreCase) ? t[6..] : t;
        return Scheduling.DurationWords.TryParse(words, out var iso) && iso.Length > 0 ? iso : t;
    }

    /// <summary>The random delay's choices, in words (the file keeps ISO 8601: PT30M).</summary>
    public static readonly string[] JitterLabels = { "none", "5 minutes", "15 minutes", "30 minutes", "1 hour", "2 hours", "4 hours" };

    /// <summary>How late a missed Daily or Weekly time may still run, in words.</summary>
    public static readonly string[] GraceLabels = { "1 hour", "3 hours", "6 hours", "12 hours", "1 day" };
}

/// <summary>Plain words for run outcomes and stage failures, one set everywhere.</summary>
public static class RunWords
{
    public static string Outcome(State.AppOutcome outcome) => outcome switch
    {
        State.AppOutcome.Succeeded => "Succeeded",
        State.AppOutcome.NothingNew => "Nothing new",
        State.AppOutcome.Skipped => "Skipped",
        State.AppOutcome.Failed => "Failed",
        State.AppOutcome.Stopped => "Stopped",
        _ => outcome.ToString(),
    };

    /// <summary>"Failed at Acquire: the hash does not match (error AB2003)".</summary>
    public static string Failure(string? stage, string? message, string? code)
        => $"Failed{(string.IsNullOrWhiteSpace(stage) ? "" : $" at {stage}")}: {(string.IsNullOrWhiteSpace(message) ? "no message" : message.Trim())}"
           + (string.IsNullOrWhiteSpace(code) ? "" : $" (error {code})");

    /// <summary>One line for an app's run result.</summary>
    public static string Summary(State.AppRunSummary s, bool packageOnly = false)
    {
        if (s.Outcome == State.AppOutcome.Failed) return Failure(s.FailedStage, s.Error, s.ErrorCode);
        var line = Outcome(s.Outcome) + (s.Version is null ? "" : $": {s.Version}");
        if (packageOnly && s.PackagePath is not null) return $"{line}. Package at {s.PackagePath}";
        return s.Detail is null ? line : $"{line} - {s.Detail}";
    }
}
