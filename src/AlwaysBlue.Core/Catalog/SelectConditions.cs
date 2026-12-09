using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace AlwaysBlue.Catalog;

/// <summary>
/// One condition of a policy's filter beyond Select's "is": <c>Version less than 2.0</c>, <c>Type is one of msi, exe</c>,
/// <c>InstallerName starts with DCDSetup</c>. The operators and their rules are the list filter's (FilterOps), so a
/// technician reads the same words in both places. Every condition must hold (and). A condition with nothing to
/// compare with (an empty value) counts as "any", as an empty Select value does.
/// </summary>
public sealed class SelectCondition
{
    public string Property { get; set; } = string.Empty;

    /// <summary>One of <see cref="SelectFilter.Ops"/>: eq, ne, contains, startsWith, endsWith, matches, in, notIn, gt, ge, lt, le, exists, notExists.</summary>
    public string Op { get; set; } = "eq";

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Value { get; set; }

    /// <summary>For in / notIn: the values, any of which matches. A comma or semicolon list in Value also works.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Values { get; set; }

    public SelectCondition() { }

    public SelectCondition(string property, string op, string? value = null)
    {
        Property = property;
        Op = op;
        Value = value;
    }
}

/// <summary>
/// The one C# reading of a policy's filter (Select plus Where), for the previews in Add to Apps and the policy editor.
/// Runs read it in PowerShell (Select-AlwaysBlueCandidate, Test-AlwaysBlueSelectCondition); both are checked against
/// the same table of cases (tests/Shared/select-conditions.json).
/// </summary>
public static class SelectFilter
{
    /// <summary>The operators, in the order the editor offers them, with the list filter's words.</summary>
    public static readonly IReadOnlyList<(string Op, string Label)> Ops = new[]
    {
        ("eq", "is"),
        ("ne", "is not"),
        ("in", "is one of"),
        ("notIn", "is none of"),
        ("contains", "contains"),
        ("startsWith", "starts with"),
        ("endsWith", "ends with"),
        ("matches", "matches (regex)"),
        ("gt", "greater than"),
        ("ge", "at least"),
        ("lt", "less than"),
        ("le", "at most"),
        ("exists", "has a value"),
        ("notExists", "is empty"),
    };

    public static bool IsKnown(string? op) => Ops.Any(o => o.Op == op);
    public static string Label(string op) => Ops.FirstOrDefault(o => o.Op == op).Label ?? op;
    public static bool IsUnary(string? op) => op is "exists" or "notExists";
    public static bool IsMultiValue(string? op) => op is "in" or "notIn";

    /// <summary>The values of an in / notIn condition: Values, else Value split on commas and semicolons.</summary>
    public static IReadOnlyList<string> ValueList(SelectCondition c)
        => (c.Values is { Count: > 0 } list ? (IEnumerable<string>)list : (c.Value ?? "").Split(',', ';'))
            .Select(v => v.Trim()).Where(v => v.Length > 0).ToList();

    /// <summary>A condition with nothing to compare with counts as "any".</summary>
    public static bool IsInert(SelectCondition c)
        => string.IsNullOrWhiteSpace(c.Property)
           || (!IsUnary(c.Op) && (IsMultiValue(c.Op) ? ValueList(c).Count == 0 : string.IsNullOrWhiteSpace(c.Value)));

    /// <summary>Whether a candidate (its properties by name) passes Select (each value exact, empty = any) and every Where condition.</summary>
    public static bool Matches(IReadOnlyDictionary<string, string?> properties, IReadOnlyDictionary<string, string?>? select, IEnumerable<SelectCondition>? where)
    {
        string? Get(string key) => properties.TryGetValue(key, out var v) ? v : null;
        if (select is not null)
            foreach (var (key, wanted) in select)
            {
                if (string.IsNullOrWhiteSpace(wanted)) continue;
                if (!string.Equals(Get(key)?.Trim(), wanted.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
            }
        if (where is not null)
            foreach (var c in where)
                if (!IsInert(c) && !Test(Get(c.Property.Trim()), c)) return false;
        return true;
    }

    /// <summary>Whether a value (blank = no value) passes the condition. Text compares case-insensitively.</summary>
    public static bool Test(string? actual, SelectCondition c)
    {
        actual = string.IsNullOrWhiteSpace(actual) ? null : actual.Trim();
        var expected = c.Value?.Trim();
        switch (c.Op)
        {
            case "exists": return actual is not null;
            case "notExists": return actual is null;
        }
        if (actual is null) return c.Op is "ne" or "notIn";
        switch (c.Op)
        {
            case "eq": return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
            case "ne": return !string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
            case "contains": return expected is not null && actual.Contains(expected, StringComparison.OrdinalIgnoreCase);
            case "startsWith": return expected is not null && actual.StartsWith(expected, StringComparison.OrdinalIgnoreCase);
            case "endsWith": return expected is not null && actual.EndsWith(expected, StringComparison.OrdinalIgnoreCase);
            case "matches": return expected is not null && RegexMatches(actual, expected);
            case "in":
            case "notIn":
                var hit = ValueList(c).Contains(actual, StringComparer.OrdinalIgnoreCase);
                return c.Op == "in" ? hit : !hit;
            case "gt": return expected is not null && Order(actual, expected) > 0;
            case "ge": return expected is not null && Order(actual, expected) >= 0;
            case "lt": return expected is not null && Order(actual, expected) < 0;
            case "le": return expected is not null && Order(actual, expected) <= 0;
            default: throw new InvalidOperationException($"Unknown filter operator '{c.Op}' (use {string.Join(", ", Ops.Select(o => o.Op))}).");
        }
    }

    /// <summary><c>Version less than "2.0"</c>; <c>Type is one of ("msi", "exe")</c>; <c>ProductCode has a value</c>.</summary>
    public static string Describe(SelectCondition c)
    {
        var op = Label(c.Op);
        if (IsUnary(c.Op)) return $"{c.Property} {op}";
        if (IsMultiValue(c.Op)) return $"{c.Property} {op} ({string.Join(", ", ValueList(c).Select(v => $"\"{v}\""))})";
        return $"{c.Property} {op} \"{c.Value}\"";
    }

    private static readonly Regex DottedVersion = new(@"^[vV]?\d+(\.\d+)+([-_.]\w+)*$", RegexOptions.Compiled);

    /// <summary>
    /// The list filter's order: dotted values part by part, as versions (1.10 after 1.9), then numbers numerically
    /// (invariant culture), else text, case-insensitively (yyyy-MM-dd dates sort in time order as text).
    /// </summary>
    public static int Order(string a, string b)
    {
        if (DottedVersion.IsMatch(a) && DottedVersion.IsMatch(b)) return VersionText.Compare(a, b);
        if (double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var da)
            && double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out var db))
            return da.CompareTo(db);
        return Math.Sign(string.Compare(a, b, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The Where conditions as hashtables for Select-AlwaysBlueCandidate -Where; null when there are none.</summary>
    public static System.Collections.Hashtable[]? ToPowerShell(IEnumerable<SelectCondition>? where)
    {
        var list = (where ?? Enumerable.Empty<SelectCondition>()).Where(c => !IsInert(c)).Select(c =>
        {
            var h = new System.Collections.Hashtable(StringComparer.OrdinalIgnoreCase) { ["Property"] = c.Property.Trim(), ["Op"] = c.Op, ["Value"] = c.Value };
            if (IsMultiValue(c.Op)) h["Values"] = ValueList(c).ToArray();
            return h;
        }).ToArray();
        return list.Length > 0 ? list : null;
    }

    /// <summary>Whether a pattern compiles as a .NET regex (the validation's question).</summary>
    public static bool IsValidRegex(string pattern, out string? error)
    {
        try { _ = new Regex(pattern); error = null; return true; }
        catch (ArgumentException ex) { error = ex.Message; return false; }
    }

    // Case-insensitive, unanchored, with a timeout so a pathological pattern cannot hang a preview; a pattern that
    // does not compile matches nothing (the policy's validation reports it).
    private static bool RegexMatches(string actual, string pattern)
    {
        try { return Regex.IsMatch(actual, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250)); }
        catch (ArgumentException) { return false; }
        catch (RegexMatchTimeoutException) { return false; }
    }
}

/// <summary>Dotted versions part by part ("10.0" after "9.9"; a missing part is 0), non-numeric parts ordinally.</summary>
public static class VersionText
{
    public static int Compare(string? x, string? y)
    {
        var a = (x ?? "").TrimStart('v', 'V').Split('.', '-', '_');
        var b = (y ?? "").TrimStart('v', 'V').Split('.', '-', '_');
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var sa = i < a.Length ? a[i] : "0";
            var sb = i < b.Length ? b[i] : "0";
            var c = long.TryParse(sa, out var na) && long.TryParse(sb, out var nb) ? na.CompareTo(nb) : string.CompareOrdinal(sa, sb);
            if (c != 0) return Math.Sign(c);
        }
        return 0;
    }
}
