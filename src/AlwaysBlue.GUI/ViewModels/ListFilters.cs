// AlwaysBlue: what the Catalog and Apps lists show, as plain objects the view models ask "does this row show?".
// One way to filter, Unwrapped's: conditions on any column (ColumnFilter, the Filter dialog) and a search box that
// looks in every column. The Catalog keeps its source bar (All, Evergreen, Custom, winget with counts). Kept apart
// from the views so every combination is unit-tested (tests/AlwaysBlue.GUI.Tests/ListFilterTests.cs).
using CommunityToolkit.Mvvm.ComponentModel;
using AlwaysBlue.Services;

namespace AlwaysBlue.ViewModels;

public static class SearchMatcher
{
    /// <summary>Every word of the search appears in at least one of the fields (any case); empty text matches everything.</summary>
    public static bool MatchesAny(string query, IEnumerable<string?> fields)
    {
        var q = query.Trim();
        if (q.Length == 0) return true;
        var values = fields.Where(f => !string.IsNullOrEmpty(f)).ToList();
        foreach (var term in q.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (!values.Any(v => v!.Contains(term, StringComparison.OrdinalIgnoreCase))) return false;
        return true;
    }
}
/// <summary>A value and the words a list shows for it.</summary>
public sealed record Choice<T>(T Value, string Label);

/// <summary>Which source the Catalog lists: the bar above the list.</summary>
public enum CatalogScope
{
    All,
    Evergreen,
    Custom,
    WinGet,
}

/// <summary>How many apps of each source match the search and the conditions.</summary>
public sealed record SourceCounts(int Evergreen, int Custom, int WinGet)
{
    public int All => Evergreen + Custom + WinGet;

    public int this[CatalogScope scope] => scope switch
    {
        CatalogScope.Evergreen => Evergreen,
        CatalogScope.Custom => Custom,
        CatalogScope.WinGet => WinGet,
        _ => All,
    };
}

/// <summary>One segment of the Catalog's source bar: the source, its words and how many apps match.</summary>
public sealed partial class ScopeOption : ObservableObject
{
    public ScopeOption(CatalogScope value, string label)
    {
        Value = value;
        Label = label;
    }

    public CatalogScope Value { get; }
    public string Label { get; }
    [ObservableProperty] private int _count;
}

/// <summary>The Catalog's source bar and column conditions.</summary>
public sealed partial class CatalogFilter : ObservableObject
{
    /// <param name="prefsKey">Where the column conditions are remembered (the view's ViewPrefs key); null keeps them in memory (tests).</param>
    public CatalogFilter(string? prefsKey = null)
    {
        ByColumn = new ColumnFilter<ManifestEntry>(CatalogColumns, prefsKey);
        ByColumn.Changed += () => Changed?.Invoke();
    }

    /// <summary>The Catalog's filterable columns: the table's own, plus what the details pane knows.</summary>
    public static readonly IReadOnlyList<ListColumn<ManifestEntry>> CatalogColumns = new[]
    {
        new ListColumn<ManifestEntry>("name", "Display name", e => e.Name),
        new ListColumn<ManifestEntry>("id", "ID", e => e.Application),
        new ListColumn<ManifestEntry>("source", "Source", e => e.SourceLabel),
        new ListColumn<ManifestEntry>("inApps", "In Apps as", e => e.PolicyText),
        new ListColumn<ManifestEntry>("link", "Link", e => e.Link),
        new ListColumn<ManifestEntry>("fragile", "Fragile", e => e.Fragile ? "yes" : "no"),
        new ListColumn<ManifestEntry>("latest", "Latest in winget", e => e.LatestVersion),
    };

    /// <summary>Conditions on any column ("Source is one of winget, Evergreen", "Display name contains Adobe").</summary>
    public ColumnFilter<ManifestEntry> ByColumn { get; }

    /// <summary>The source the list shows (All by default; every source, winget packages included).</summary>
    [ObservableProperty] private CatalogScope _scope = CatalogScope.All;

    /// <summary>Raised after the source or a condition changed (the list filters again).</summary>
    public event Action? Changed;

    partial void OnScopeChanged(CatalogScope value) => Changed?.Invoke();

    /// <summary>The source an entry belongs to in the source bar.</summary>
    public static CatalogScope ScopeOf(ManifestEntry e) => e.Source switch
    {
        CatalogSource.EvergreenSource => CatalogScope.Evergreen,
        CatalogSource.WinGetSource => CatalogScope.WinGet,
        _ => CatalogScope.Custom,
    };

    /// <summary>Whether a row shows: in the chosen source, matching the conditions and the search.</summary>
    public bool Matches(ManifestEntry e, string search)
        => (Scope == CatalogScope.All || ScopeOf(e) == Scope) && MatchesAnySource(e, search);

    /// <summary>The conditions and the search (every word in some column), whatever the source: what the source bar counts.</summary>
    public bool MatchesAnySource(ManifestEntry e, string search)
        => ByColumn.Matches(e) && SearchMatcher.MatchesAny(search, CatalogColumns.Select(c => c.Cell(e)));

    /// <summary>How many entries of each source match the conditions and the search: the source bar's numbers.</summary>
    public SourceCounts Count(IEnumerable<ManifestEntry> entries, string search)
    {
        int evergreen = 0, custom = 0, winget = 0;
        foreach (var e in entries)
        {
            if (!MatchesAnySource(e, search)) continue;
            switch (ScopeOf(e))
            {
                case CatalogScope.Evergreen: evergreen++; break;
                case CatalogScope.WinGet: winget++; break;
                default: custom++; break;
            }
        }
        return new SourceCounts(evergreen, custom, winget);
    }
}

/// <summary>What the Apps list shows: the column conditions and a search over every column.</summary>
public sealed partial class AppsFilter : ObservableObject
{
    /// <summary>Every status an app can have, worst first.</summary>
    public static readonly string[] Statuses = { "Failed", "Degraded", "Invalid", "Pinned", "Never run", "New version", "Succeeded", "Paused", "Disabled" };

    /// <summary>The statuses that need a technician.</summary>
    public static readonly string[] AttentionStatuses = { "Failed", "Degraded", "Invalid" };

    /// <param name="prefsKey">Where the column conditions are remembered (the view's ViewPrefs key); null keeps them in memory (tests).</param>
    public AppsFilter(string? prefsKey = null)
    {
        ByColumn = new ColumnFilter<AppRow>(AppsColumns, prefsKey);
        ByColumn.Changed += () => Changed?.Invoke();
    }

    /// <summary>The Apps list's filterable columns: the table's own and the policy's main settings. Dates read yyyy-MM-dd HH:mm, so "at least" works on them.</summary>
    public static readonly IReadOnlyList<ListColumn<AppRow>> AppsColumns = new[]
    {
        new ListColumn<AppRow>("status", "Status", r => r.Status),
        new ListColumn<AppRow>("name", "App policy", r => r.Name),
        new ListColumn<AppRow>("displayName", "Display name", r => r.DisplayName),
        new ListColumn<AppRow>("source", "Source", r => r.Entry is null ? null : Sources.SourceKinds.For(r.Entry.Source.Provider).DisplayName),
        new ListColumn<AppRow>("appId", "App or Package ID", r => r.Entry?.Source.App),
        new ListColumn<AppRow>("company", "Company", r => r.Entry?.Company),
        new ListColumn<AppRow>("version", "Version", r => r.State?.CurrentVersion),
        new ListColumn<AppRow>("latest", "Latest found", r => r.State?.LastSeenVersion),
        new ListColumn<AppRow>("newVersion", "New version waiting", r => r.Entry is null ? null : r.HasNewVersion ? "yes" : "no"),
        new ListColumn<AppRow>("lastCheck", "Last check", r => Stamp(r.State?.LastCheckUtc)),
        new ListColumn<AppRow>("nextCheck", "Next check", r => Stamp(r.State?.NextCheckUtc)),
        new ListColumn<AppRow>("enabled", "Enabled", r => r.Entry is null ? null : r.Entry.Enabled ? "yes" : "no"),
        new ListColumn<AppRow>("schedule", "Schedule", r => r.Entry is null ? null : Scheduling.ScheduleEvaluator.Describe(r.Entry.Schedule)),
        new ListColumn<AppRow>("packaging", "Bundle starts from", r => r.Entry is null ? null : Choices.LabelOf(Choices.PackagingSource, r.Entry.Packaging.Source)),
        new ListColumn<AppRow>("template", "Template", r => r.Entry is null ? null : r.Entry.Packaging.Source == Catalog.PackagingSource.BuiltIn ? r.Entry.Packaging.Template : r.Entry.Packaging.TemplateBundle),
        new ListColumn<AppRow>("publish", "Publish to Intune", r => r.Entry is null ? null : r.Entry.Publish.Enabled ? "yes" : "no"),
        new ListColumn<AppRow>("evalGroup", "Evaluation group", r => r.Entry?.Assignment.EvaluationGroup),
        new ListColumn<AppRow>("lastError", "Last error code", r => r.State?.LastErrorCode),
    };

    private static string? Stamp(DateTimeOffset? utc) => utc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Conditions on any column ("Status is one of Failed, Degraded", "Next check at most 2026-10-30").</summary>
    public ColumnFilter<AppRow> ByColumn { get; }

    public event Action? Changed;

    /// <summary>Only the apps that need a technician: one condition, Status is one of Failed, Degraded, Invalid.</summary>
    public void NeedsAttention() => ByColumn.Set(new[] { new ColumnCondition("status", "in", Values: AttentionStatuses) });

    /// <summary>Only the apps whose last check found a newer version not taken yet (Home's "new versions not taken", the nav bubble).</summary>
    public void NewVersions() => ByColumn.Set(new[] { new ColumnCondition("newVersion", "eq", "yes") });

    /// <summary>Whether a row shows: it matches the conditions, and every word of the search appears in some column.</summary>
    public bool Matches(AppRow r, string search)
        => ByColumn.Matches(r) && SearchMatcher.MatchesAny(search, AppsColumns.Select(c => c.Cell(r)));
}

/// <summary>One checkbox with a count (the editor's weekdays).</summary>
public sealed partial class FilterOption : ObservableObject
{
    public FilterOption(string key, string label, bool isOn)
    {
        Key = key;
        Label = label;
        _isOn = isOn;
    }

    public string Key { get; }
    public string Label { get; }
    [ObservableProperty] private bool _isOn;
    /// <summary>How many rows have this value (shown beside the label).</summary>
    [ObservableProperty] private int _count;
}
