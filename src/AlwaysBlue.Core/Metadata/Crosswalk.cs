// AlwaysBlue.Core: the crosswalk - which winget package each Catalog app is
// (Evergreen's GoogleChrome is winget's Google.Chrome). It gives an Evergreen
// app the description, homepage and icon its manifest lacks. Suggestions come
// from the winget index by name; a technician confirms them in the Catalog
// view. Confirmed answers live in <catalog>\_crosswalk.json, beside the app
// policies and never inside Evergreen's files.
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AlwaysBlue.Metadata;

/// <summary>A confirmed answer: the winget Package ID, or null when the app has no winget package.</summary>
public sealed record CrosswalkEntry(string? WinGet, DateTimeOffset? Confirmed);

public sealed class CrosswalkStore
{
    public const string FileName = "_crosswalk.json";

    public CrosswalkStore(string catalogPath) => Path = System.IO.Path.Combine(catalogPath, FileName);

    public string Path { get; }

    /// <summary>"Evergreen/GoogleChrome": the key of an app (its source and app ID).</summary>
    public static string Key(string source, string app) => source + "/" + app;

    /// <summary>Every confirmed answer by app key. A missing or unreadable file is no answers.</summary>
    public IReadOnlyDictionary<string, CrosswalkEntry> Read()
    {
        var map = new Dictionary<string, CrosswalkEntry>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(Path)) return map;
        var root = JsonNode.Parse(File.ReadAllText(Path), documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        if (root?["Apps"] is not JsonObject apps) return map;
        foreach (var (key, value) in apps)
        {
            if (value is not JsonObject o) continue;
            var id = o["WinGet"]?.GetValue<string>();
            DateTimeOffset? at = DateTimeOffset.TryParse(o["Confirmed"]?.GetValue<string>(), out var t) ? t : null;
            map[key] = new CrosswalkEntry(string.IsNullOrWhiteSpace(id) ? null : id.Trim(), at);
        }
        return map;
    }

    /// <summary>Records a technician's answer: a Package ID, or null for "no winget package". Other apps' answers are kept.</summary>
    public void Confirm(string source, string app, string? winGetId) => Update(Key(source, app), new JsonObject
    {
        ["WinGet"] = string.IsNullOrWhiteSpace(winGetId) ? null : winGetId.Trim(),
        ["Confirmed"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
    });

    /// <summary>Forgets an answer, so the app is suggested again.</summary>
    public void Forget(string source, string app) => Update(Key(source, app), null);

    // Sorted, LF, whole-file writes under one lock: CatalogAnswers (DetailsStore.cs), shared with _metadata.json.
    private void Update(string key, JsonObject? value) => CatalogAnswers.Update(Path,
        "Which winget package each Catalog app is, as confirmed in the Catalog view. WinGet null: the app has no winget package. AlwaysBlue reads descriptions and icons through it; runs do not use it.",
        key, value);
}

/// <summary>A winget package that may be the app, with how sure the name match is (100 = the Package ID itself).</summary>
public sealed record CrosswalkSuggestion(WinGetPackage Package, int Score, string Reason);

/// <summary>Where an app's winget package comes from.</summary>
public enum CrosswalkState
{
    /// <summary>The app is a winget package itself.</summary>
    Self,
    /// <summary>A technician confirmed this package.</summary>
    Confirmed,
    /// <summary>A technician confirmed there is no winget package.</summary>
    ConfirmedNone,
    /// <summary>One clear name match, not confirmed yet; descriptions and icons already use it.</summary>
    Suggested,
    /// <summary>No clear match: possible packages are listed, nothing is used.</summary>
    Unknown,
}

/// <summary>An app's winget package (null when none is known) and the suggestions behind it.</summary>
public sealed record CrosswalkMatch(string? WinGetId, CrosswalkState State, IReadOnlyList<CrosswalkSuggestion> Suggestions)
{
    public bool IsConfirmed => State is CrosswalkState.Confirmed or CrosswalkState.ConfirmedNone or CrosswalkState.Self;
}

/// <summary>
/// Suggests winget packages for an app by name, using the index's IDs, names, monikers and winget's own normalised
/// names. A match on the Package ID or name scores 90 and up; a suggestion counts as clear (used before it is
/// confirmed) at 90 or more with no other package within 5 points.
/// </summary>
public sealed class CrosswalkSuggester
{
    public const int ClearScore = 90;

    /// <summary>Words that mark a side variant of a package (Google.Chrome.Beta); the app has to name them too.</summary>
    private static readonly string[] VariantWords =
    {
        "beta", "dev", "canary", "nightly", "preview", "insiders", "insider", "alpha", "rc", "portable", "eap", "test",
        "unstable", "next", "edge", "lite", "cli", "sdk", "arm64", "x86", "x64", "msix", "exe", "zip", "user", "machine",
        "legacy", "classic", "esr", "lts", "ptb", "debug", "inno", "msi", "appx", "nsis", "wix", "store", "offline",
        "online", "weekly", "daily", "snapshot", "prerelease", "experimental",
    };

    /// <summary>A winget locale variant segment (Mozilla.Thunderbird.af, Mozilla.Firefox.en-GB).</summary>
    private static readonly System.Text.RegularExpressions.Regex LocaleSegment = new("^[a-z]{2,3}(-[A-Za-z]{2,4})?$", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Words too common to suggest a package on their own.</summary>
    private const int CommonWord = 150;

    private readonly Dictionary<string, List<(WinGetPackage Package, int Score, string Reason)>> _byKey = new(StringComparer.Ordinal);
    private readonly List<(WinGetPackage Package, string Name)> _names = new();
    private readonly Dictionary<string, List<WinGetPackage>> _byWord = new(StringComparer.Ordinal);
    private readonly Dictionary<WinGetPackage, HashSet<string>> _words = new(ReferenceEqualityComparer.Instance);

    public CrosswalkSuggester(WinGetIndex index)
    {
        foreach (var p in index.Packages)
        {
            Add(Normalize(p.Id), p, 100, "Package ID matches");
            var tail = p.Id.IndexOf('.') is var dot and > 0 ? p.Id[(dot + 1)..] : null;
            var name = Normalize(p.Name);
            Add(name, p, 95, "Name matches");
            foreach (var n in p.NormalizedNames) Add(Normalize(StripParens(n)), p, 92, "Name matches");
            if (p.Moniker is not null) Add(Normalize(p.Moniker), p, 85, "Moniker matches");
            // Publisher plus the ID's tail: "Mozilla" + "Firefox" for the Evergreen key MozillaFirefox.
            if (tail is not null)
                foreach (var pub in p.Publishers) Add(Normalize(pub) + Normalize(tail), p, 93, "Publisher and name match");
            if (name.Length >= 4) _names.Add((p, name));

            var words = Words(p.Id.Replace('.', ' ') + " " + p.Name);
            _words[p] = words;
            foreach (var w in words)
            {
                if (!_byWord.TryGetValue(w, out var list)) _byWord[w] = list = new();
                list.Add(p);
            }
        }

        void Add(string key, WinGetPackage p, int score, string reason)
        {
            if (key.Length < 2) return;
            if (!_byKey.TryGetValue(key, out var list)) _byKey[key] = list = new();
            list.Add((p, score, reason));
        }
    }

    /// <summary>Lower case, letters and digits only: "Google Chrome Enterprise" is "googlechromeenterprise".</summary>
    public static string Normalize(string s)
    {
        Span<char> buffer = s.Length <= 256 ? stackalloc char[s.Length] : new char[s.Length];
        var n = 0;
        foreach (var c in s)
            if (char.IsLetterOrDigit(c) || c == '+') buffer[n++] = char.ToLowerInvariant(c);
        return new string(buffer[..n]);
    }

    private static string StripParens(string s)
    {
        var i = s.IndexOf('(');
        return i > 0 ? s[..i] : s;
    }

    /// <summary>The words of a name, split at spaces, punctuation and lower-to-upper case changes ("RustDeskClient" is rust, desk, client), two letters or more.</summary>
    internal static HashSet<string> Words(string s)
    {
        var words = new HashSet<string>(StringComparer.Ordinal);
        var current = new System.Text.StringBuilder();
        void Flush()
        {
            if (current.Length >= 2) words.Add(current.ToString().ToLowerInvariant());
            current.Clear();
        }
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (!char.IsLetterOrDigit(c)) { Flush(); continue; }
            if (current.Length > 0)
            {
                var prev = s[i - 1];
                var split = (char.IsLower(prev) && char.IsUpper(c))
                            || (char.IsLetter(prev) && char.IsDigit(c)) || (char.IsDigit(prev) && char.IsLetter(c))
                            || (char.IsUpper(prev) && char.IsUpper(c) && i + 1 < s.Length && char.IsLower(s[i + 1]));
                if (split) Flush();
            }
            current.Append(c);
        }
        Flush();
        return words;
    }

    /// <summary>The packages that may be the app (its app ID, such as GoogleChrome, and its display name), best first.</summary>
    public IReadOnlyList<CrosswalkSuggestion> Suggest(string app, string? name, int max = 5)
    {
        var best = new Dictionary<string, CrosswalkSuggestion>(StringComparer.OrdinalIgnoreCase);
        var keys = new List<string> { Normalize(app) };
        if (!string.IsNullOrWhiteSpace(name)) keys.Add(Normalize(name));
        var wanted = string.Concat(keys);

        foreach (var key in keys.Where(k => k.Length >= 2).Distinct())
        {
            if (_byKey.TryGetValue(key, out var hits))
                foreach (var (p, score, reason) in hits) Offer(p, score, reason);
            // Evergreen names often add a word ("Google Chrome Enterprise"): a package name that starts the key,
            // when the shorter one is at least half the longer (so "micro" never suggests itself for every Microsoft app).
            if (key.Length >= 5)
                foreach (var (p, n) in _names)
                {
                    if (n.Length < 6 || n == key || Math.Min(n.Length, key.Length) * 2 < Math.Max(n.Length, key.Length)) continue;
                    if (key.StartsWith(n, StringComparison.Ordinal) || n.StartsWith(key, StringComparison.Ordinal))
                        Offer(p, 70 - Math.Min(20, Math.Abs(key.Length - n.Length)), "Name starts the same");
                }
        }

        // Shared words ("AdoptiumTemurin17" and EclipseAdoptium.Temurin.17.JDK): offered for a technician to
        // confirm, never clear on their own (at most 85).
        var appWords = Words(app);
        if (!string.IsNullOrWhiteSpace(name)) appWords.UnionWith(Words(name));
        var shared = new Dictionary<WinGetPackage, (int Count, int Rarest)>(ReferenceEqualityComparer.Instance);
        foreach (var w in appWords)
        {
            if (!_byWord.TryGetValue(w, out var hits) || hits.Count > CommonWord || w.All(char.IsDigit)) continue;
            foreach (var p in hits)
            {
                var (c, r) = shared.GetValueOrDefault(p, (0, int.MaxValue));
                shared[p] = (c + 1, Math.Min(r, hits.Count));
            }
        }
        foreach (var (p, (count, rarest)) in shared)
        {
            // One shared word is a hint only when few packages have it ("toolkit" is everywhere, "temurin" is not).
            if (count == 1 && rarest > 25) continue;
            // Digits count when they agree (Temurin 17 is not Temurin 21).
            var pw = _words[p];
            var digitsAgree = appWords.Where(w => w.All(char.IsDigit)).All(pw.Contains) && pw.Where(w => w.All(char.IsDigit)).All(appWords.Contains);
            var score = 40 + 45 * count / Math.Max(appWords.Count(w => !w.All(char.IsDigit)), pw.Count(w => !w.All(char.IsDigit)));
            if (!digitsAgree) score -= 15;
            if (count >= 1 && score >= 55) Offer(p, Math.Min(score, 85), "Words match");
        }

        return best.Values
            .OrderByDescending(s => s.Score).ThenBy(s => s.Package.Id.Length).ThenBy(s => s.Package.Id, StringComparer.OrdinalIgnoreCase)
            .Take(max).ToList();

        void Offer(WinGetPackage p, int score, string reason)
        {
            var segments = p.Id.Split('.');
            // A side variant the app does not ask for ranks below the main package.
            foreach (var seg in segments.Skip(1))
            {
                var s = seg.ToLowerInvariant();
                if (VariantWords.Contains(s) && !wanted.Contains(s, StringComparison.Ordinal)) { score -= 20; break; }
            }
            if (segments.Length > 2 && LocaleSegment.IsMatch(segments[^1])) score -= 20;
            score -= Math.Max(0, segments.Length - 2) * 2;
            if (!best.TryGetValue(p.Id, out var current) || current.Score < score)
                best[p.Id] = new CrosswalkSuggestion(p, score, reason);
        }
    }

    /// <summary>The suggestion clear enough to use before it is confirmed: 90 or more, with no other package within 5 points.</summary>
    public static CrosswalkSuggestion? Clear(IReadOnlyList<CrosswalkSuggestion> suggestions)
    {
        if (suggestions.Count == 0 || suggestions[0].Score < ClearScore) return null;
        if (suggestions.Count > 1 && suggestions[1].Score > suggestions[0].Score - 5) return null;
        return suggestions[0];
    }

    /// <summary>The app's winget package: confirmed, else a clear suggestion, else none (with what was found).</summary>
    public CrosswalkMatch Match(string source, string app, string? name, IReadOnlyDictionary<string, CrosswalkEntry> confirmed)
    {
        if (string.Equals(source, "WinGet", StringComparison.OrdinalIgnoreCase))
            return new CrosswalkMatch(app, CrosswalkState.Self, Array.Empty<CrosswalkSuggestion>());
        var suggestions = Suggest(app, name);
        if (confirmed.TryGetValue(CrosswalkStore.Key(source, app), out var entry))
            return new CrosswalkMatch(entry.WinGet, entry.WinGet is null ? CrosswalkState.ConfirmedNone : CrosswalkState.Confirmed, suggestions);
        var clear = Clear(suggestions);
        return clear is not null
            ? new CrosswalkMatch(clear.Package.Id, CrosswalkState.Suggested, suggestions)
            : new CrosswalkMatch(null, CrosswalkState.Unknown, suggestions);
    }
}
