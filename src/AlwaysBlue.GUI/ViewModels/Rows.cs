// AlwaysBlue: small observable rows the policy editor and the dialogs bind to.
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using AlwaysBlue.Catalog;
using AlwaysBlue.Services;

namespace AlwaysBlue.ViewModels;

/// <summary>One Select filter (Architecture = x64) or one placeholder.</summary>
public sealed partial class KeyValueRow : ObservableObject
{
    public KeyValueRow(string key = "", string? value = "")
    {
        _key = key;
        _value = value ?? string.Empty;
    }

    [ObservableProperty] private string _key;
    [ObservableProperty] private string _value;
}

/// <summary>
/// One line of a policy's filter ("which download"): Property, operator, Value. The Add to Apps form and the policy
/// editor share it, and its conversions: an "is" line is stored in Source.Select (as every policy always has), any
/// other operator in Source.Where. The operators are the list filter's words (SelectFilter.Ops).
/// </summary>
public sealed partial class FilterRow : ObservableObject
{
    public static IReadOnlyList<Choice> Operators { get; } = Catalog.SelectFilter.Ops.Select(o => new Choice(o.Op, o.Label)).ToList();

    public FilterRow(string key = "", string? value = "", string op = "eq")
    {
        _key = key;
        _value = value ?? string.Empty;
        _op = Catalog.SelectFilter.IsKnown(op) ? op : "eq";
    }

    [ObservableProperty] private string _key;
    [ObservableProperty] private string _value;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowValue), nameof(ValueHint))]
    private string _op;

    /// <summary>"has a value" and "is empty" take no value.</summary>
    public bool ShowValue => !Catalog.SelectFilter.IsUnary(Op);

    public string ValueHint => Catalog.SelectFilter.IsMultiValue(Op) ? "Values, separated by commas" : "Value (empty = any)";

    /// <summary>The lines as a policy stores them: "is" lines as Select (trimmed, the last line for a property wins), the rest as Where (null when none).</summary>
    public static (Dictionary<string, string?> Select, List<Catalog.SelectCondition>? Where) ToFilter(IEnumerable<FilterRow> rows)
    {
        var select = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var where = new List<Catalog.SelectCondition>();
        foreach (var r in rows)
        {
            var key = (r.Key ?? "").Trim();
            if (key.Length == 0) continue;
            var value = (r.Value ?? "").Trim();
            if (r.Op == "eq") { select[key] = value; continue; }
            var c = new Catalog.SelectCondition(key, r.Op, Catalog.SelectFilter.IsUnary(r.Op) || value.Length == 0 ? null : value);
            if (Catalog.SelectFilter.IsMultiValue(r.Op)) { c.Values = Catalog.SelectFilter.ValueList(c).ToList(); c.Value = null; }
            where.Add(c);
        }
        return (select, where.Count > 0 ? where : null);
    }

    /// <summary>The lines for a policy's Select and Where.</summary>
    public static IEnumerable<FilterRow> FromFilter(IReadOnlyDictionary<string, string?>? select, IEnumerable<Catalog.SelectCondition>? where)
    {
        foreach (var (k, v) in select ?? new Dictionary<string, string?>()) yield return new FilterRow(k, v);
        foreach (var c in where ?? Enumerable.Empty<Catalog.SelectCondition>())
            yield return new FilterRow(c.Property, Catalog.SelectFilter.IsMultiValue(c.Op) ? string.Join(", ", Catalog.SelectFilter.ValueList(c)) : c.Value, c.Op);
    }
}

/// <summary>One notification event in the policy editor's "Notify on" list: the name the file stores, plain words, and its help.</summary>
public sealed partial class NotifyEventRow : ObservableObject
{
    public NotifyEventRow(string name, string label, string helpKey)
    {
        Name = name;
        Label = label;
        Help = System.Windows.Application.Current?.TryFindResource(helpKey) as string ?? label;
    }

    /// <summary>The event as Notify.On stores it (NewVersion, Packaged ...).</summary>
    public string Name { get; }
    public string Label { get; }
    /// <summary>The tooltip (Help.Policy.NotifyOn.&lt;event&gt;).</summary>
    public string Help { get; }

    [ObservableProperty] private bool _isOn;

    /// <summary>
    /// The events an app policy may list, in the order the pipeline raises them. RunSummary is not here:
    /// it goes to the owners in alwaysblue.json (Notifications.RunSummary), not per app.
    /// </summary>
    public static IEnumerable<NotifyEventRow> All() => new[]
    {
        new NotifyEventRow(Pipeline.NotifyEvents.NewVersion, "New version published to the evaluation group", "Help.Policy.NotifyOn.NewVersion"),
        new NotifyEventRow(Pipeline.NotifyEvents.Packaged, "Packaged, waiting (publishing is off for this app)", "Help.Policy.NotifyOn.Packaged"),
        new NotifyEventRow(Pipeline.NotifyEvents.Failure, "A stage failed", "Help.Policy.NotifyOn.Failure"),
        new NotifyEventRow(Pipeline.NotifyEvents.IntegrityFailure, "A download failed its hash or signature check (quarantined)", "Help.Policy.NotifyOn.IntegrityFailure"),
        new NotifyEventRow(Pipeline.NotifyEvents.ProviderDegraded, "The version check failed three times in a row", "Help.Policy.NotifyOn.ProviderDegraded"),
        new NotifyEventRow(Pipeline.NotifyEvents.Downgrade, "The vendor offers a lower version than the one recorded", "Help.Policy.NotifyOn.Downgrade"),
        new NotifyEventRow(Pipeline.NotifyEvents.EvaluationReminder, "Reminder: a version is still waiting for its evaluation", "Help.Policy.NotifyOn.EvaluationReminder"),
    };
}

/// <summary>One Intune app a version was published as, for the Published card: the tenant, the name, and the admin-center link.</summary>
public sealed record PublishedAppRow(string Key, string AppId, string TenantId, string Name, string Detail, string Url)
{
    /// <summary>Builds a row from a PublishIds entry (Intune:&lt;tenant id&gt;:&lt;app name&gt; -> id) and the read-back record when there is one.</summary>
    public static PublishedAppRow From(string key, string appId, State.PublishedAppRecord? record)
    {
        var parts = key.Split(':', 3);
        var tenant = record?.TenantId is { Length: > 0 } t ? t : parts.Length >= 2 ? parts[1] : "";
        var name = record?.DisplayName is { Length: > 0 } d ? d : record?.AppName is { Length: > 0 } a ? a : parts.Length == 3 ? parts[2] : key;
        var detail = record is null ? "not read back yet"
            : $"Intune version {record.Version ?? "?"}, content version {record.ContentVersion ?? "?"}, {record.AssignmentIds.Count} assignment(s), read back {record.ReadBackUtc.ToLocalTime():MMM d HH:mm}";
        return new PublishedAppRow(key, appId, tenant, name, detail, Pipeline.NotifyModel.AdminCenterAppUrl + appId);
    }

    /// <summary>"Google Chrome (x64) in tenant 1234..." for the card.</summary>
    public string Title => string.IsNullOrEmpty(TenantId) ? Name : $"{Name}  ·  tenant {TenantId}";
}

/// <summary>One object an app function returned, with whether the current Select keeps it and whether it is the one taken.</summary>
public sealed partial class CandidateRow : ObservableObject
{
    public CandidateRow(CandidateView view) => View = view;

    public CandidateView View { get; }
    public string Version => View.Version;
    public string? Architecture => View.Architecture;
    public string? Type => View.Type;
    public string? Channel => View.Channel;
    public string? Language => View.Language;
    public string? Release => View.Release ?? View.Platform;
    public string? Filename => View.Filename;
    public string Uri => View.Uri;
    public string DateText => View.Date is { } d ? d.ToLocalTime().ToString("yyyy-MM-dd") : string.Empty;

    /// <summary>The Select filter keeps this row.</summary>
    [ObservableProperty] private bool _isMatch = true;

    /// <summary>The row the pipeline would take.</summary>
    [ObservableProperty] private bool _isChosen;

    /// <summary>Marks the rows the filter keeps (Select exact, empty = any; every Where condition) and the highest version among them as chosen.</summary>
    public static void Mark(IReadOnlyList<CandidateRow> rows, IReadOnlyDictionary<string, string?> select, CandidateRow? pinned = null,
        IEnumerable<Catalog.SelectCondition>? where = null)
    {
        var conditions = where?.ToList();
        foreach (var r in rows)
        {
            r.IsMatch = Catalog.SelectFilter.Matches(r.View.Raw, select, conditions);
            r.IsChosen = false;
        }
        var chosen = pinned is { IsMatch: true } ? pinned
            : rows.Where(r => r.IsMatch).OrderByDescending(r => r.Version, VersionTextComparer.Instance).FirstOrDefault();
        if (chosen is not null) chosen.IsChosen = true;
    }
}

/// <summary>Orders dotted numeric versions numerically ("10.0" after "9.9"); anything else ordinally. For display only; the pipeline decides with Compare-AlwaysBlueVersion.</summary>
public sealed class VersionTextComparer : IComparer<string>
{
    public static readonly VersionTextComparer Instance = new();

    public int Compare(string? x, string? y) => Catalog.VersionText.Compare(x, y);
}

/// <summary>One Integrity check in the editor (a policy's own check on the download). Which fields show depends on the verb.</summary>
public sealed partial class CheckRow : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowIn), nameof(ShowPattern), nameof(ShowProperty), nameof(ShowValue), nameof(ShowSigners), nameof(ShowScript), nameof(ShowOnMismatch), nameof(Summary))]
    private IntegrityCheckAction _do = IntegrityCheckAction.TextVersion;

    [ObservableProperty][NotifyPropertyChangedFor(nameof(Summary))] private string _in = "";
    [ObservableProperty][NotifyPropertyChangedFor(nameof(Summary))] private string _archive = "";
    [ObservableProperty][NotifyPropertyChangedFor(nameof(Summary))] private string _pattern = "";
    [ObservableProperty][NotifyPropertyChangedFor(nameof(Summary))] private string _property = "";
    [ObservableProperty][NotifyPropertyChangedFor(nameof(Summary))] private string _value = "";
    [ObservableProperty][NotifyPropertyChangedFor(nameof(Summary))] private string _signerSubjectsText = "";
    [ObservableProperty][NotifyPropertyChangedFor(nameof(Summary))] private string _signerThumbprintsText = "";
    [ObservableProperty][NotifyPropertyChangedFor(nameof(Summary))] private MismatchAction _onMismatch = MismatchAction.Fail;
    [ObservableProperty][NotifyPropertyChangedFor(nameof(Summary))] private string _inline = "";
    [ObservableProperty][NotifyPropertyChangedFor(nameof(Summary))] private string _file = "";
    [ObservableProperty][NotifyPropertyChangedFor(nameof(Summary))] private string _comment = "";

    public bool ShowIn => Do != IntegrityCheckAction.Script;
    public bool ShowPattern => Do == IntegrityCheckAction.TextVersion;
    public bool ShowProperty => Do == IntegrityCheckAction.FileVersion;
    public bool ShowValue => Do == IntegrityCheckAction.Hash;
    public bool ShowSigners => Do == IntegrityCheckAction.Signature;
    public bool ShowScript => Do == IntegrityCheckAction.Script;
    public bool ShowOnMismatch => Do is IntegrityCheckAction.TextVersion or IntegrityCheckAction.FileVersion or IntegrityCheckAction.Script;

    private string Where => string.IsNullOrWhiteSpace(Archive) ? (string.IsNullOrWhiteSpace(In) ? "the download" : In) : $"{In} in {Archive}";

    /// <summary>One line for the list: "Version in VERSION.file in *.zip; fail when it differs".</summary>
    public string Summary
    {
        get
        {
            var text = Do switch
            {
                IntegrityCheckAction.TextVersion => $"Version text in {Where}",
                IntegrityCheckAction.FileVersion => $"{(string.IsNullOrWhiteSpace(Property) ? "FileVersion" : Property)} of {Where}",
                IntegrityCheckAction.Hash => $"SHA256 of {Where}",
                IntegrityCheckAction.Signature => $"Signature of {Where}",
                IntegrityCheckAction.Script => string.IsNullOrWhiteSpace(File) ? "An inline script" : $"Script {File}",
                _ => Do.ToString(),
            };
            if (ShowOnMismatch) text += OnMismatch switch { MismatchAction.Warn => "; warn when it differs", MismatchAction.Adopt => "; the version found is the version of record", _ => "; fail when it differs" };
            if (!string.IsNullOrWhiteSpace(Comment)) text += $"  ({Comment})";
            return text;
        }
    }

    public static CheckRow From(IntegrityCheck c) => new()
    {
        Do = c.Do, In = c.In ?? "", Archive = c.Archive ?? "", Pattern = c.Pattern ?? "", Property = c.Property ?? "", Value = c.Value ?? "",
        SignerSubjectsText = string.Join(Environment.NewLine, c.SignerSubjects), SignerThumbprintsText = string.Join(Environment.NewLine, c.SignerThumbprints),
        OnMismatch = c.OnMismatch, Inline = c.Inline ?? "", File = c.File ?? "", Comment = c.Comment ?? "",
    };

    /// <summary>The check as the file stores it: only the fields the verb uses (switching verbs leaves the others behind).</summary>
    public IntegrityCheck ToCheck() => new()
    {
        Do = Do,
        In = ShowIn ? Blank(In) : null, Archive = ShowIn ? Blank(Archive) : null,
        Pattern = ShowPattern ? Blank(Pattern) : null, Property = ShowProperty ? Blank(Property) : null, Value = ShowValue ? Blank(Value) : null,
        SignerSubjects = ShowSigners ? Lines(SignerSubjectsText) : new(), SignerThumbprints = ShowSigners ? Lines(SignerThumbprintsText) : new(),
        OnMismatch = ShowOnMismatch ? OnMismatch : MismatchAction.Fail,
        Inline = ShowScript ? Blank(Inline) : null, File = ShowScript ? Blank(File) : null, Comment = Blank(Comment),
    };

    private static string? Blank(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    private static List<string> Lines(string s) => s.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
}

/// <summary>One Prepare step in the editor. Which fields show depends on the verb.</summary>
public sealed partial class StepRow : ObservableObject
{
    public static readonly PrepareAction[] Verbs = Enum.GetValues<PrepareAction>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSource), nameof(ShowTo), nameof(ShowPath), nameof(ShowNewName), nameof(ShowFile),
        nameof(ShowJson), nameof(ShowFindReplace), nameof(ShowInline), nameof(Summary), nameof(Hint))]
    private PrepareAction _do = PrepareAction.Copy;

    [ObservableProperty][NotifyPropertyChangedFor(nameof(Summary))] private string _source = "";
    [ObservableProperty][NotifyPropertyChangedFor(nameof(Summary))] private string _to = "";
    [ObservableProperty][NotifyPropertyChangedFor(nameof(Summary))] private string _path = "";
    [ObservableProperty][NotifyPropertyChangedFor(nameof(Summary))] private string _newName = "";
    [ObservableProperty][NotifyPropertyChangedFor(nameof(Summary))] private string _file = "";
    [ObservableProperty][NotifyPropertyChangedFor(nameof(Summary))] private string _jsonPath = "";
    [ObservableProperty][NotifyPropertyChangedFor(nameof(Summary))] private string _valueText = "";
    [ObservableProperty][NotifyPropertyChangedFor(nameof(Summary))] private string _find = "";
    [ObservableProperty][NotifyPropertyChangedFor(nameof(Summary))] private string _replace = "";
    [ObservableProperty][NotifyPropertyChangedFor(nameof(Summary))] private string _inline = "";
    [ObservableProperty][NotifyPropertyChangedFor(nameof(Summary))] private bool _required = true;
    [ObservableProperty][NotifyPropertyChangedFor(nameof(Summary))] private string _comment = "";
    [ObservableProperty][NotifyPropertyChangedFor(nameof(Summary))] private string _iconName = "";
    [ObservableProperty][NotifyPropertyChangedFor(nameof(Summary))] private bool _force = true;

    public bool ShowSource => Do is PrepareAction.Expand or PrepareAction.Copy or PrepareAction.Move;
    public bool ShowTo => ShowSource;
    public bool ShowPath => Do is PrepareAction.Delete or PrepareAction.Rename or PrepareAction.SetIcon;
    public bool ShowNewName => Do == PrepareAction.Rename;
    public bool ShowIcon => Do == PrepareAction.SetIcon;
    public bool ShowFile => Do is PrepareAction.SetJson or PrepareAction.ReplaceText or PrepareAction.Script;
    public bool ShowJson => Do == PrepareAction.SetJson;
    public bool ShowFindReplace => Do == PrepareAction.ReplaceText;
    public bool ShowInline => Do == PrepareAction.Script;

    /// <summary>One line for the step list: "Copy {{Staging}}/**/x.msi to {{Binaries}}".</summary>
    public string Summary
    {
        get
        {
            var text = Do switch
            {
                PrepareAction.Expand => $"Expand {Source} into {To}",
                PrepareAction.Copy => $"Copy {Source} to {To}",
                PrepareAction.Move => $"Move {Source} to {To}",
                PrepareAction.Delete => $"Delete {Path}",
                PrepareAction.Rename => $"Rename {Path} to {NewName}",
                PrepareAction.SetJson => $"Set {JsonPath} = {ValueText}{(string.IsNullOrWhiteSpace(File) ? "" : $" in {File}")}",
                PrepareAction.ReplaceText => $"Replace /{Find}/ in {File}",
                PrepareAction.SetIcon => $"Set the icon from {Path}{(string.IsNullOrWhiteSpace(IconName) ? "" : $" as {IconName}")}{(Force ? "" : " (keep an existing icon)")}",
                PrepareAction.Script => string.IsNullOrWhiteSpace(File) ? "Run an inline script" : $"Run {File}",
                _ => Do.ToString(),
            };
            if (!string.IsNullOrWhiteSpace(Comment)) text += $"  ({Comment})";
            if (!Required) text += "  [optional]";
            return text;
        }
    }

    public string Hint => Do switch
    {
        PrepareAction.Expand => "Expands a zip, cab or 7z. Source is usually {{Installer}}; To is usually {{Staging}}.",
        PrepareAction.Copy => "Copies the file(s) matching Source (* and ** allowed) into the folder To, e.g. {{Staging}}/**/setup.msi to {{Binaries}}.",
        PrepareAction.Move => "Like Copy, but the source is removed.",
        PrepareAction.Delete => "Deletes the file(s) matching Path in the new bundle, e.g. B/*.zip.",
        PrepareAction.Rename => "Renames the one file matching Path to NewName (placeholders allowed).",
        PrepareAction.SetJson => "Sets one value in File (default Script/Config.json) by dotted path, e.g. Script.IntunePackager.Packages[0].InstallCommand. Value is JSON: true, 60, or text.",
        PrepareAction.ReplaceText => "Replaces the regular expression Find with Replace in File, e.g. TRANSFORMS=\\S+ in Script/InstallScript.ps1.",
        PrepareAction.SetIcon => "Copies a PNG or JPEG into the bundle's Icon folder and names it in Config.json (the app's icon and each Intune package's). Path is usually {{Icon}}, the image the run resolved from the Catalog; a run does this on its own when the bundle has no icon, so a step is only needed to force another file.",
        PrepareAction.Script => "Runs PowerShell in the bundle folder with $AlwaysBlue holding Installer, Staging, Bundle, Binaries, Previous, Version, DotVersion, Name, Company.",
        _ => "",
    };

    public static StepRow From(PrepareStep s) => new()
    {
        Do = s.Do,
        Source = s.Source ?? "", To = s.To ?? "", Path = s.Path ?? "", NewName = s.NewName ?? "",
        File = s.File ?? "", JsonPath = s.JsonPath ?? "", Find = s.Find ?? "", Replace = s.Replace ?? "",
        Inline = s.Inline ?? "", Required = s.Required, Comment = s.Comment ?? "",
        IconName = s.Name ?? "", Force = s.Force,
        ValueText = s.Value is { } v ? (v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.GetRawText()) : "",
    };

    public PrepareStep ToStep() => new()
    {
        Do = Do,
        Source = NullIfEmpty(Source), To = NullIfEmpty(To), Path = NullIfEmpty(Path), NewName = NullIfEmpty(NewName),
        File = NullIfEmpty(File), JsonPath = NullIfEmpty(JsonPath), Find = NullIfEmpty(Find),
        Replace = Do == PrepareAction.ReplaceText ? Replace : NullIfEmpty(Replace),
        Inline = NullIfEmpty(Inline), Required = Required, Comment = NullIfEmpty(Comment),
        Name = Do == PrepareAction.SetIcon ? NullIfEmpty(IconName) : null, Force = Do != PrepareAction.SetIcon || Force,
        Value = Do == PrepareAction.SetJson ? ParseValue(ValueText) : null,
    };

    /// <summary>JSON literals (true, 60, "text", {...}) stay JSON; anything else is a string.</summary>
    internal static JsonElement ParseValue(string text)
    {
        var t = text.Trim();
        if (t.Length > 0)
        {
            try { using var doc = JsonDocument.Parse(t); return doc.RootElement.Clone(); }
            catch (JsonException) { }
        }
        return JsonSerializer.SerializeToElement(text);
    }

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
