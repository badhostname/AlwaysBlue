// AlwaysBlue.Core: durations in words for technicians, ISO 8601 in the files. "PT30M" reads "30 minutes";
// "30 minutes", "30 min", "1 h 30 min", "2 days" and "PT30M" all read back as PT30M. Used by the GUI's
// schedule boxes (check every, random delay, late runs) and by ScheduleEvaluator.Describe.
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;

namespace AlwaysBlue.Scheduling;

public static partial class DurationWords
{
    /// <summary>"PT30M" -> "30 minutes", "P1DT6H" -> "1 day 6 hours", "" -> "". Text that is not a duration comes back as it is.</summary>
    public static string ToWords(string? iso)
    {
        var t = (iso ?? "").Trim();
        if (t.Length == 0) return "";
        return ScheduleEvaluator.TryDuration(t, out var span) ? ToWords(span) : t;
    }

    /// <summary>A span in words: weeks only when exact, then days, hours, minutes and seconds that are not zero.</summary>
    public static string ToWords(TimeSpan span)
    {
        if (span <= TimeSpan.Zero) return "none";
        var parts = new List<string>();
        var days = span.Days;
        if (days >= 7 && days % 7 == 0 && span.Hours == 0 && span.Minutes == 0 && span.Seconds == 0)
            return Unit(days / 7, "week");
        if (days > 0) parts.Add(Unit(days, "day"));
        if (span.Hours > 0) parts.Add(Unit(span.Hours, "hour"));
        if (span.Minutes > 0) parts.Add(Unit(span.Minutes, "minute"));
        if (span.Seconds > 0) parts.Add(Unit(span.Seconds, "second"));
        return string.Join(" ", parts);

        static string Unit(int n, string word) => $"{n} {word}{(n == 1 ? "" : "s")}";
    }

    [GeneratedRegex(@"^\s*(?:(?<n>\d+(?:[.,]\d+)?)\s*(?<u>weeks?|wks?|w|days?|d|hours?|hrs?|h|minutes?|mins?|m|seconds?|secs?|s)\s*(?:,|and)?\s*)+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WordsPattern();

    /// <summary>
    /// Reads a duration typed in words or as ISO 8601. Empty, "none", "no delay" and "0" are no duration (Iso empty).
    /// False, with Iso empty, when the text is neither.
    /// </summary>
    public static bool TryParse(string? text, out string iso)
    {
        iso = "";
        var t = (text ?? "").Trim();
        if (t.Length == 0 || t is "0" || t.Equals("none", StringComparison.OrdinalIgnoreCase) || t.Equals("no delay", StringComparison.OrdinalIgnoreCase))
            return true;
        if (t.StartsWith('P') || t.StartsWith('p'))
        {
            if (!ScheduleEvaluator.TryDuration(t.ToUpperInvariant(), out var parsed) || parsed < TimeSpan.Zero) return false;
            iso = XmlConvert.ToString(parsed);
            return true;
        }
        var m = WordsPattern().Match(t);
        if (!m.Success) return false;
        var total = TimeSpan.Zero;
        var numbers = m.Groups["n"].Captures;
        var units = m.Groups["u"].Captures;
        for (var i = 0; i < numbers.Count; i++)
        {
            var n = double.Parse(numbers[i].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
            var u = units[i].Value.ToLowerInvariant();
            total += u[0] switch
            {
                'w' => TimeSpan.FromDays(7 * n),
                'd' => TimeSpan.FromDays(n),
                'h' => TimeSpan.FromHours(n),
                's' => TimeSpan.FromSeconds(n),
                _ => TimeSpan.FromMinutes(n),
            };
        }
        total = TimeSpan.FromSeconds(Math.Round(total.TotalSeconds));
        iso = total > TimeSpan.Zero ? XmlConvert.ToString(total) : "";
        return true;
    }
}
