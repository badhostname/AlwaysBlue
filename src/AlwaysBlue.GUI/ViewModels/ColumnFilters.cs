// Ported from Unwrapped: src/Unwrapped.GUI/Engine/ViewDefinition.cs (ViewFilter), Engine/ViewEngine.cs (Compare, the
// regex cache, the and/or grouping) and Engine/ColumnValueTally.cs - keep near-verbatim; port fixes by diff.
// AlwaysBlue changes: conditions run over in-memory rows (a column is a Func<T, string?>), not over cached JSON;
// operators carry plain words for technicians ("is one of"); gt/ge/lt/le compare dotted versions part by part
// (10.0 after 9.9) and numbers with the invariant culture; a blank cell counts as no value. The conditions in force
// are remembered per list in ViewPrefs. Unit-tested in tests/AlwaysBlue.GUI.Tests/ColumnFilterTests.cs.
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using AlwaysBlue.Services;

namespace AlwaysBlue.ViewModels;

/// <summary>
/// One condition. <paramref name="Join"/> says how it joins the condition BEFORE it: "and" (default, also null) or
/// "or". Conditions read top to bottom and "and" binds tighter than "or": a and b or c = (a and b) or c. The first
/// condition's Join is ignored.
/// </summary>
public sealed record ColumnCondition(
    [property: JsonPropertyName("column")] string Column,
    [property: JsonPropertyName("op")] string Op,
    [property: JsonPropertyName("value")] string? Value = null,
    [property: JsonPropertyName("join")] string? Join = null,
    [property: JsonPropertyName("values")] IReadOnlyList<string>? Values = null)
{
    [JsonIgnore] public bool IsOr => string.Equals(Join, "or", StringComparison.OrdinalIgnoreCase);

    /// <summary>The ops that take no value.</summary>
    public static bool IsUnary(string op) => op is "exists" or "notExists";

    /// <summary>The ops that read <see cref="Values"/>: one condition against the values ticked from the column itself, matching ANY of them.</summary>
    public static bool IsMultiValue(string op) => op is "in" or "notIn";

    [JsonIgnore] public IReadOnlyList<string> ValueList => Values ?? Array.Empty<string>();

    /// <summary>The values as a lookup set, built once per condition, never per row.</summary>
    public IReadOnlySet<string> ValueSet() => new HashSet<string>(ValueList, StringComparer.OrdinalIgnoreCase);

    /// <summary>The conditions as a sentence: <c>Source is "winget" and Name contains "chrome"</c>.</summary>
    public static string Describe(IReadOnlyList<ColumnCondition> conditions, Func<string, string> label)
    {
        var parts = new List<string>();
        for (var i = 0; i < conditions.Count; i++)
        {
            var c = conditions[i];
            if (i > 0) parts.Add(c.IsOr ? "or" : "and");
            parts.Add(Phrase(c, label));
        }
        return string.Join(" ", parts);
    }

    private static string Phrase(ColumnCondition c, Func<string, string> label)
    {
        var op = FilterOps.Label(c.Op);
        if (IsUnary(c.Op)) return $"{label(c.Column)} {op}";
        if (IsMultiValue(c.Op)) return $"{label(c.Column)} {op} ({string.Join(", ", c.ValueList.Select(v => $"\"{v}\""))})";
        return $"{label(c.Column)} {op} \"{c.Value}\"";
    }
}

/// <summary>The operators a condition can use, with the words the dialog and the pills show.</summary>
public static class FilterOps
{
    public static readonly IReadOnlyList<Choice<string>> All = new[]
    {
        new Choice<string>("contains", "contains"),
        new Choice<string>("eq", "is"),
        new Choice<string>("ne", "is not"),
        new Choice<string>("in", "is one of"),
        new Choice<string>("notIn", "is none of"),
        new Choice<string>("startsWith", "starts with"),
        new Choice<string>("endsWith", "ends with"),
        new Choice<string>("matches", "matches (regex)"),
        new Choice<string>("gt", "greater than"),
        new Choice<string>("ge", "at least"),
        new Choice<string>("lt", "less than"),
        new Choice<string>("le", "at most"),
        new Choice<string>("exists", "has a value"),
        new Choice<string>("notExists", "is empty"),
    };

    public static string Label(string op) => All.FirstOrDefault(o => o.Value == op)?.Label ?? op;

    /// <summary>
    /// Whether <paramref name="actual"/> (a cell; blank = no value) passes <paramref name="op"/>. Text compares
    /// case-insensitively; gt/ge/lt/le compare numbers numerically, dotted versions part by part, and anything else
    /// ordinally (chronological for the yyyy-MM-dd HH:mm cells the lists give dates as).
    /// </summary>
    public static bool Compare(string? actual, string op, string? expected, IReadOnlySet<string>? values = null)
    {
        if (string.IsNullOrWhiteSpace(actual)) actual = null;
        switch (op)
        {
            case "exists": return actual is not null;
            case "notExists": return actual is null;
        }
        if (actual is null) return op == "notIn" || op == "ne";

        switch (op)
        {
            case "eq": return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
            case "ne": return !string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
            case "contains": return expected is not null && actual.Contains(expected, StringComparison.OrdinalIgnoreCase);
            case "startsWith": return expected is not null && actual.StartsWith(expected, StringComparison.OrdinalIgnoreCase);
            case "endsWith": return expected is not null && actual.EndsWith(expected, StringComparison.OrdinalIgnoreCase);
            case "matches": return expected is not null && RegexMatches(actual, expected);
            case "in":
            case "notIn":
                var hit = values is not null && values.Contains(actual);
                return op == "in" ? hit : !hit;
            case "gt":
            case "lt":
            case "ge":
            case "le":
                if (string.IsNullOrWhiteSpace(expected)) return false;
                var cmp = Order(actual, expected.Trim());
                return op switch
                {
                    "gt" => cmp > 0,
                    "lt" => cmp < 0,
                    "ge" => cmp >= 0,
                    _ => cmp <= 0,
                };
            default:
                throw new InvalidOperationException($"Unknown filter op '{op}' (use {string.Join(", ", All.Select(o => o.Value))}).");
        }
    }

    private static readonly Regex DottedVersion = new(@"^[vV]?\d+(\.\d+)+([-_.]\w+)*$", RegexOptions.Compiled);

    /// <summary>
    /// Dotted values part by part, as versions (1.10 after 1.9: the lists hold versions, not decimals), then whole
    /// numbers numerically, else text (yyyy-MM-dd HH:mm dates sort in time order as text).
    /// </summary>
    internal static int Order(string a, string b)
    {
        if (DottedVersion.IsMatch(a) && DottedVersion.IsMatch(b)) return VersionTextComparer.Instance.Compare(a, b);
        if (double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var da)
            && double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out var db))
            return da.CompareTo(db);
        return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
    }

    // One compiled regex per pattern, case-insensitive, unanchored, with a timeout so a pathological pattern cannot
    // hang the list. A pattern that does not compile matches nothing rather than throwing mid-filter.
    private static readonly Dictionary<string, Regex?> RegexCache = new(StringComparer.Ordinal);

    private static bool RegexMatches(string actual, string pattern)
    {
        Regex? regex;
        lock (RegexCache)
        {
            if (!RegexCache.TryGetValue(pattern, out regex))
            {
                try { regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250)); }
                catch (ArgumentException) { regex = null; }
                if (RegexCache.Count > 64) RegexCache.Clear();
                RegexCache[pattern] = regex;
            }
        }
        if (regex is null) return false;
        try { return regex.IsMatch(actual); }
        catch (RegexMatchTimeoutException) { return false; }
    }
}

/// <summary>One value of a column, with how many rows carry it.</summary>
public sealed record ColumnValue(string Value, int Count);

public static class ColumnValueTally
{
    /// <summary>
    /// The distinct values among <paramref name="cells"/>, alphabetical, with counts. Blank cells are skipped ("has a
    /// value" / "is empty" are for those); values compare case-insensitively, keeping the first spelling seen, as the
    /// is one of / is none of operators compare them.
    /// </summary>
    public static IReadOnlyList<ColumnValue> From(IEnumerable<string?> cells)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var cell in cells)
        {
            if (string.IsNullOrWhiteSpace(cell)) continue;
            var v = cell.Trim();
            counts[v] = counts.TryGetValue(v, out var n) ? n + 1 : 1;
        }
        return counts.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Select(kv => new ColumnValue(kv.Key, kv.Value)).ToList();
    }
}

/// <summary>A filterable column of a list: its key (kept in the remembered conditions), its header and its cell text.</summary>
public sealed record ListColumn<T>(string Key, string Header, Func<T, string?> Cell);

/// <summary>One pill of the active-filter strip.</summary>
public sealed record FilterChip(string Column, string Op, string? Value, string? Join)
{
    public string? QuotedValue => Value is null ? null : $"\"{Value}\"";
}

/// <summary>
/// The column conditions of one list: which columns can be filtered, the conditions in force, and the strip's pills.
/// Matches(row) runs every condition group (and binds tighter than or); a list with no conditions matches everything.
/// </summary>
public sealed partial class ColumnFilter<T> : ObservableObject
{
    private readonly string? _prefsKey;
    private List<List<(ListColumn<T> Column, ColumnCondition Condition, IReadOnlySet<string>? Values)>> _groups = new();

    public ColumnFilter(IReadOnlyList<ListColumn<T>> columns, string? prefsKey = null)
    {
        Columns = columns;
        _prefsKey = prefsKey;
        if (prefsKey is not null && ViewPrefs.Get(prefsKey) is { Length: > 0 } json)
        {
            try { Set(JsonSerializer.Deserialize<List<ColumnCondition>>(json) ?? new(), remember: false); }
            catch (JsonException) { /* a damaged entry is simply forgotten */ }
        }
    }

    public IReadOnlyList<ListColumn<T>> Columns { get; }

    /// <summary>The conditions in force (empty = none); the dialog reopens on them.</summary>
    public IReadOnlyList<ColumnCondition> Conditions { get; private set; } = Array.Empty<ColumnCondition>();

    /// <summary>The pills of the strip above the list.</summary>
    public ObservableCollection<FilterChip> Chips { get; } = new();

    /// <summary>The conditions as one sentence (the strip's tooltip), or null when there are none.</summary>
    [ObservableProperty] private string? _text;

    /// <summary>The number of conditions for the button's badge, or null for none.</summary>
    [ObservableProperty] private string? _badgeText;

    public bool IsActive => Conditions.Count > 0;

    /// <summary>Raised after the conditions changed (the list filters again).</summary>
    public event Action? Changed;

    public string HeaderOf(string key) => Columns.FirstOrDefault(c => c.Key == key)?.Header ?? key;

    /// <summary>Puts <paramref name="conditions"/> in force; those naming an unknown column, or with nothing to compare, are dropped.</summary>
    public void Set(IReadOnlyList<ColumnCondition> conditions, bool remember = true)
    {
        var kept = new List<ColumnCondition>();
        var groups = new List<List<(ListColumn<T>, ColumnCondition, IReadOnlySet<string>?)>>();
        foreach (var c in conditions)
        {
            if (Columns.FirstOrDefault(col => col.Key == c.Column) is not { } column) continue;
            if (FilterOps.All.All(o => o.Value != c.Op)) continue;
            if (ColumnCondition.IsMultiValue(c.Op) ? c.ValueList.Count == 0 : !ColumnCondition.IsUnary(c.Op) && string.IsNullOrEmpty(c.Value)) continue;
            var condition = kept.Count == 0 ? c with { Join = null } : c;
            kept.Add(condition);
            if (groups.Count == 0 || condition.IsOr) groups.Add(new());
            groups[^1].Add((column, condition, ColumnCondition.IsMultiValue(condition.Op) ? condition.ValueSet() : null));
        }
        Conditions = kept;
        _groups = groups;
        Chips.Clear();
        for (var i = 0; i < kept.Count; i++)
        {
            var c = kept[i];
            Chips.Add(new FilterChip(HeaderOf(c.Column), FilterOps.Label(c.Op), ChipValue(c), i == 0 ? null : c.IsOr ? "or" : "and"));
        }
        Text = kept.Count == 0 ? null : ColumnCondition.Describe(kept, HeaderOf);
        BadgeText = kept.Count == 0 ? null : kept.Count.ToString(CultureInfo.InvariantCulture);
        OnPropertyChanged(nameof(Conditions));
        OnPropertyChanged(nameof(IsActive));
        if (remember && _prefsKey is not null) ViewPrefs.Set(_prefsKey, JsonSerializer.Serialize(kept));
        Changed?.Invoke();
    }

    public void Clear() => Set(Array.Empty<ColumnCondition>());

    /// <summary>A set of ticked values stays one pill: up to two read in full, more read as a count.</summary>
    private static string? ChipValue(ColumnCondition c)
    {
        if (ColumnCondition.IsUnary(c.Op)) return null;
        if (!ColumnCondition.IsMultiValue(c.Op)) return c.Value;
        return c.ValueList.Count <= 2 ? string.Join(", ", c.ValueList) : $"{c.ValueList.Count} values";
    }

    /// <summary>Whether a row passes: any group of and-joined conditions passing entirely (no conditions: every row).</summary>
    public bool Matches(T row)
    {
        if (_groups.Count == 0) return true;
        foreach (var group in _groups)
        {
            var all = true;
            foreach (var (column, condition, values) in group)
            {
                if (!FilterOps.Compare(column.Cell(row), condition.Op, condition.Value, values)) { all = false; break; }
            }
            if (all) return true;
        }
        return false;
    }

    /// <summary>The values a column holds across <paramref name="rows"/> (all of them, not only those shown), for the "is one of" picker.</summary>
    public IReadOnlyList<ColumnValue> Distinct(IEnumerable<T> rows, string key)
        => Columns.FirstOrDefault(c => c.Key == key) is { } column ? ColumnValueTally.From(rows.Select(column.Cell)) : Array.Empty<ColumnValue>();
}
