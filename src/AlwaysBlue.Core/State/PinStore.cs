// AlwaysBlue.Core: pins - a technician holding an app's updates back without
// editing its policy (UniGetUI's ignored-updates database). Kept in
// <DataRoot>\State\pins.json so the service and the GUI share them. One list of
// rules per app:
//   *             ignore every update until the pin is removed
//   <version>     skip that version (a newer one is still taken)
//   <yyyy-MM-dd   take nothing before that date (pause until)
using System.Globalization;
using System.Text.Json;

namespace AlwaysBlue.State;

public sealed class PinRule
{
    /// <summary>"*", a version, or "&lt;yyyy-MM-dd".</summary>
    public string Rule { get; set; } = "";
    public DateTimeOffset SetUtc { get; set; }
    /// <summary>Who set it (the account name), for the badge's tooltip.</summary>
    public string? By { get; set; }
    public string? Note { get; set; }
}

/// <summary>What an app's pins mean at a moment: frozen, paused until a date, or these versions skipped.</summary>
public sealed record PinVerdict(bool Frozen, DateTimeOffset? PausedUntil, IReadOnlyList<string> SkippedVersions)
{
    public static readonly PinVerdict None = new(false, null, Array.Empty<string>());

    /// <summary>Nothing runs for the app now (frozen, or paused until a later date).</summary>
    public bool Holds(DateTimeOffset nowUtc) => Frozen || (PausedUntil is { } until && until > nowUtc);

    /// <summary>Any pin is in effect (the Apps list's Pinned badge).</summary>
    public bool Any(DateTimeOffset nowUtc) => Holds(nowUtc) || SkippedVersions.Count > 0;

    /// <summary>Plain words: "Updates ignored", "Paused until 2026-11-15", "Skips 26.05".</summary>
    public string Describe(DateTimeOffset nowUtc)
        => Frozen ? "Updates ignored until the pin is removed"
         : PausedUntil is { } until && until > nowUtc ? $"Paused until {until.ToLocalTime():yyyy-MM-dd}"
         : SkippedVersions.Count > 0 ? "Skips " + string.Join(", ", SkippedVersions)
         : "";
}

public static class PinRules
{
    public const string All = "*";

    /// <summary>"*", a "&lt;yyyy-MM-dd" date or a version: a rule the store accepts.</summary>
    public static bool IsValid(string rule)
    {
        var r = rule.Trim();
        if (r.Length == 0 || r.Length > 128) return false;
        if (r == All) return true;
        if (r.StartsWith('<')) return TryDate(r, out _);
        return !r.Any(char.IsWhiteSpace);
    }

    public static string PauseUntil(DateOnly date) => "<" + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static bool TryDate(string rule, out DateTimeOffset until)
    {
        until = default;
        if (!DateOnly.TryParseExact(rule.TrimStart('<').Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return false;
        // The pause lasts until the start of that day, local time.
        until = new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), TimeZoneInfo.Local.GetUtcOffset(d.ToDateTime(TimeOnly.MinValue))).ToUniversalTime();
        return true;
    }

    public static PinVerdict Evaluate(IEnumerable<PinRule>? rules)
    {
        if (rules is null) return PinVerdict.None;
        var frozen = false;
        DateTimeOffset? until = null;
        var versions = new List<string>();
        foreach (var r in rules)
        {
            var rule = r.Rule.Trim();
            if (rule == All) frozen = true;
            else if (rule.StartsWith('<')) { if (TryDate(rule, out var d) && (until is null || d > until)) until = d; }
            else if (rule.Length > 0) versions.Add(rule);
        }
        return frozen || until is not null || versions.Count > 0 ? new PinVerdict(frozen, until, versions) : PinVerdict.None;
    }

    /// <summary>The skipped versions as Select-AlwaysBlueCandidate -Ignore entries (it matches a version exactly, ignoring case; "157.*" is a prefix).</summary>
    public static IEnumerable<string> IgnorePatterns(PinVerdict verdict) => verdict.SkippedVersions;
}

public sealed class PinStore
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public PinStore(string statePath) => Path = System.IO.Path.Combine(statePath, "pins.json");

    public string Path { get; }

    /// <summary>Every app's rules, by app policy name. A missing or unreadable file is no pins.</summary>
    public IReadOnlyDictionary<string, List<PinRule>> ReadAll()
    {
        lock (Gate) return Load();
    }

    public IReadOnlyList<PinRule> Get(string app)
        => ReadAll().TryGetValue(app, out var rules) ? rules : Array.Empty<PinRule>();

    public PinVerdict Verdict(string app) => PinRules.Evaluate(Get(app));

    /// <summary>Adds a rule ("*", a version, "&lt;yyyy-MM-dd"); the same rule twice is one rule.</summary>
    public void Add(string app, string rule, string? note = null)
    {
        if (!PinRules.IsValid(rule)) throw new ArgumentException($"'{rule}' is not a pin: use *, a version, or <yyyy-MM-dd", nameof(rule));
        Update(map =>
        {
            if (!map.TryGetValue(app, out var rules)) map[app] = rules = new List<PinRule>();
            if (rules.Any(r => string.Equals(r.Rule.Trim(), rule.Trim(), StringComparison.OrdinalIgnoreCase))) return;
            // A newer pause replaces the old one.
            if (rule.TrimStart().StartsWith('<')) rules.RemoveAll(r => r.Rule.TrimStart().StartsWith('<'));
            rules.Add(new PinRule { Rule = rule.Trim(), SetUtc = DateTimeOffset.UtcNow, By = Environment.UserName, Note = note });
        });
    }

    /// <summary>Removes one rule, or every rule of the app when <paramref name="rule"/> is null.</summary>
    public void Remove(string app, string? rule = null) => Update(map =>
    {
        if (!map.TryGetValue(app, out var rules)) return;
        if (rule is null) rules.Clear();
        else rules.RemoveAll(r => string.Equals(r.Rule.Trim(), rule.Trim(), StringComparison.OrdinalIgnoreCase));
        if (rules.Count == 0) map.Remove(app);
    });

    private void Update(Action<Dictionary<string, List<PinRule>>> change)
    {
        lock (Gate)
        {
            var map = Load();
            change(map);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            AtomicFile.WriteAllText(Path, JsonSerializer.Serialize(map, Json).Replace("\r\n", "\n"));
        }
    }

    private Dictionary<string, List<PinRule>> Load()
    {
        try
        {
            if (!File.Exists(Path)) return new(StringComparer.OrdinalIgnoreCase);
            var read = JsonSerializer.Deserialize<Dictionary<string, List<PinRule>>>(File.ReadAllText(Path));
            return read is null ? new(StringComparer.OrdinalIgnoreCase) : new(read, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }
}
