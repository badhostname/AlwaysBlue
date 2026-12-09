// AlwaysBlue.Core: per-app rotation. The host ticks often; each app decides
// whether it is due from its own Schedule block and its state. Pure: the same
// spec, state and time always give the same answer (tests drive it with fixed times).
//
// Interval: due when NextCheckUtc has passed (Every after the last check).
// Daily / Weekly: one slot per (allowed) day at At. A slot is due once, from its
// time until Grace later, unless the app already ran in it or the schedule was
// set after it (ConfiguredAt: editing a schedule never fires a slot). A failed
// slot is tried twice more, 15 minutes apart; then the app waits for its next slot.
// An integrity (AB3) or validation (AB4) failure is not retried: it fails the same
// way every time until a person fixes it, so the app waits for its next slot at once.
using System.Globalization;
using System.Xml;
using AlwaysBlue.Catalog;
using AlwaysBlue.Pipeline;
using AlwaysBlue.State;

namespace AlwaysBlue.Scheduling;

/// <summary>Whether an app is due now, why, and the slot it would run for (Daily and Weekly).</summary>
public sealed record ScheduleDecision(bool Due, string Reason, DateTimeOffset? Slot = null);

public static class ScheduleEvaluator
{
    private static readonly string[] DayNames = { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };

    /// <summary>Tries after a failure in one slot: the first try plus this many (UniGetUI's two).</summary>
    public const int RetriesPerSlot = 2;

    /// <summary>The wait between a failure and its retry.</summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(15);

    /// <summary>How late a missed slot may still run when the schedule does not say.</summary>
    public static readonly TimeSpan DefaultGrace = TimeSpan.FromHours(6);

    /// <summary>The slot time of Daily and Weekly schedules that do not set At.</summary>
    public static readonly TimeOnly DefaultAt = new(3, 0);

    public static bool IsBlackoutToken(string token)
        => TryDay(token, out _) || DateOnly.TryParseExact(token, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    public static bool IsDayToken(string token) => TryDay(token, out _);

    private static bool TryDay(string token, out DayOfWeek day)
    {
        day = DayOfWeek.Monday;
        if (string.IsNullOrWhiteSpace(token) || token.Trim().Length < 3) return false;
        var t = token.Trim()[..3];
        var idx = Array.FindIndex(DayNames, d => d.Equals(t, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return false;
        day = idx == 6 ? DayOfWeek.Sunday : (DayOfWeek)(idx + 1);
        return true;
    }

    /// <summary>True on a blackout weekday or date (local time).</summary>
    public static bool IsBlackout(ScheduleSpec spec, DateTimeOffset nowLocal)
    {
        foreach (var token in spec.Blackout)
        {
            if (TryDay(token, out var day) && nowLocal.DayOfWeek == day) return true;
            if (DateOnly.TryParseExact(token, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                && DateOnly.FromDateTime(nowLocal.DateTime) == date) return true;
        }
        return false;
    }

    public static bool IsDue(ScheduleSpec spec, AppState state, DateTimeOffset nowUtc, bool force = false)
        => Evaluate(spec, state, nowUtc, force, TimeZoneInfo.Local).Due;

    /// <summary>Whether the app is due at <paramref name="nowUtc"/>, with the reason in plain words.</summary>
    public static ScheduleDecision Evaluate(ScheduleSpec spec, AppState state, DateTimeOffset nowUtc, bool force = false, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        if (force) return new ScheduleDecision(true, "Run now");
        if (IsBlackout(spec, TimeZoneInfo.ConvertTime(nowUtc, zone))) return new ScheduleDecision(false, "A blackout day");

        if (spec.Frequency == ScheduleFrequency.Interval)
        {
            if (state.NextCheckUtc is null) return new ScheduleDecision(true, "Never checked");
            return state.NextCheckUtc.Value <= nowUtc
                ? new ScheduleDecision(true, "Its interval has passed", state.NextCheckUtc)
                : new ScheduleDecision(false, $"Next check {state.NextCheckUtc.Value.ToLocalTime():yyyy-MM-dd HH:mm}");
        }

        var slot = LastSlot(spec, nowUtc, zone);
        if (slot is null) return new ScheduleDecision(false, "No slot in the last week");
        var s = slot.Value;
        if (state.LastRunUtc is { } ran && ran >= s) return new ScheduleDecision(false, "Already ran in this slot", s);
        if (spec.ConfiguredAt is { } set && set >= s) return new ScheduleDecision(false, "The schedule was set after this slot", s);
        if (nowUtc - s > GraceOf(spec)) return new ScheduleDecision(false, "This slot was missed by more than its grace", s);
        if (state.RetrySlotUtc == s && state.SlotFailures > 0)
        {
            if (!RetriedInSlot(state.LastFailure?.Code))
                return new ScheduleDecision(false, $"Failed with {FailureWords(state.LastFailure!.Code)} [{state.LastFailure.Code}], which a retry would not fix; waits for the next slot", s);
            if (state.SlotFailures > RetriesPerSlot) return new ScheduleDecision(false, $"Failed {state.SlotFailures} times in this slot; waits for the next", s);
            if (state.LastFailure is { } f && nowUtc - f.Utc < RetryDelay) return new ScheduleDecision(false, "Waiting to retry", s);
            return new ScheduleDecision(true, $"Retry {state.SlotFailures} of {RetriesPerSlot}", s);
        }
        return new ScheduleDecision(true, nowUtc - s > TimeSpan.FromMinutes(5) ? "A missed slot, inside its grace" : "Its slot has come", s);
    }

    /// <summary>The grace of a Daily or Weekly schedule.</summary>
    public static TimeSpan GraceOf(ScheduleSpec spec)
        => TryDuration(spec.Grace, out var g) && g >= TimeSpan.Zero ? g : DefaultGrace;

    /// <summary>The time slots fall at.</summary>
    public static TimeOnly SlotTime(ScheduleSpec spec)
        => spec.At is not null && TimeOnly.TryParseExact(spec.At, "HH:mm", out var at) ? at : DefaultAt;

    /// <summary>Whether a slot falls on this local day (every day for Daily; Days, or Monday, for Weekly).</summary>
    public static bool IsSlotDay(ScheduleSpec spec, DayOfWeek day)
    {
        if (spec.Frequency != ScheduleFrequency.Weekly) return true;
        var days = spec.Days.Select(d => TryDay(d, out var x) ? (DayOfWeek?)x : null).Where(d => d is not null).ToList();
        return days.Count == 0 ? day == DayOfWeek.Monday : days.Contains(day);
    }

    /// <summary>The latest Daily or Weekly slot at or before now (looking back eight days), or null.</summary>
    public static DateTimeOffset? LastSlot(ScheduleSpec spec, DateTimeOffset nowUtc, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var at = SlotTime(spec);
        var local = TimeZoneInfo.ConvertTime(nowUtc, zone);
        for (var back = 0; back <= 8; back++)
        {
            var day = local.Date.AddDays(-back);
            if (!IsSlotDay(spec, day.DayOfWeek)) continue;
            var slot = ToUtc(day + at.ToTimeSpan(), zone);
            if (slot <= nowUtc) return slot;
        }
        return null;
    }

    /// <summary>The first Daily or Weekly slot after now.</summary>
    public static DateTimeOffset NextSlot(ScheduleSpec spec, DateTimeOffset nowUtc, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var at = SlotTime(spec);
        var local = TimeZoneInfo.ConvertTime(nowUtc, zone);
        for (var ahead = 0; ahead <= 8; ahead++)
        {
            var day = local.Date.AddDays(ahead);
            if (!IsSlotDay(spec, day.DayOfWeek)) continue;
            var slot = ToUtc(day + at.ToTimeSpan(), zone);
            if (slot > nowUtc) return slot;
        }
        return nowUtc + TimeSpan.FromDays(7);
    }

    private static DateTimeOffset ToUtc(DateTime localWallClock, TimeZoneInfo zone)
    {
        var unspecified = DateTime.SpecifyKind(localWallClock, DateTimeKind.Unspecified);
        // A wall-clock time skipped by a daylight-saving change moves an hour on.
        if (zone.IsInvalidTime(unspecified)) unspecified = unspecified.AddHours(1);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(unspecified, zone), TimeSpan.Zero);
    }

    /// <summary>
    /// The next check after a run that did not fail: Interval adds Every (moved to At when set, plus a random share
    /// of Jitter); Daily and Weekly take the next slot.
    /// </summary>
    public static DateTimeOffset NextCheck(ScheduleSpec spec, DateTimeOffset nowUtc, Random? random = null, TimeZoneInfo? zone = null)
    {
        if (spec.Frequency != ScheduleFrequency.Interval) return NextSlot(spec, nowUtc, zone);

        var every = TryDuration(spec.Every, out var e) && e > TimeSpan.Zero ? e : TimeSpan.FromDays(1);
        var next = nowUtc + every;

        if (spec.At is not null && TimeOnly.TryParseExact(spec.At, "HH:mm", out var at))
        {
            var local = next.ToLocalTime();
            var candidate = new DateTimeOffset(local.Year, local.Month, local.Day, at.Hour, at.Minute, 0, local.Offset);
            // Snap to the preferred time on the same local day as the computed next check,
            // but never earlier than the minimum spacing when Every is shorter than a day.
            if (every >= TimeSpan.FromDays(1) || candidate >= nowUtc + every)
                next = candidate.ToUniversalTime();
        }

        if (spec.Jitter is not null && TryDuration(spec.Jitter, out var jitter) && jitter > TimeSpan.Zero)
        {
            var rnd = random ?? Random.Shared;
            next += TimeSpan.FromTicks((long)(rnd.NextDouble() * jitter.Ticks));
        }

        return next;
    }

    /// <summary>
    /// Whether a failure with this AB code is tried again in its slot. Integrity (AB3: hash, signature, installer
    /// version; the download is quarantined) and validation (AB4: the policy or the bundle is wrong) failures are not:
    /// they fail the same way on every try until a person fixes them, and an integrity retry downloads the installer
    /// again. Transient, provider, publish, fatal and unknown failures are.
    /// </summary>
    public static bool RetriedInSlot(string? code)
        => ErrorCodes.ClassOf(code) is not (ErrorClass.Integrity or ErrorClass.Validation);

    private static string FailureWords(string? code)
        => ErrorCodes.ClassOf(code) == ErrorClass.Integrity ? "an integrity error" : "a validation error";

    /// <summary>
    /// Records a failed scheduled run in the state: counts it against its slot (or its interval due time), and sets
    /// the next check to the retry 15 minutes on while retries are left, else to the next regular check. The failure
    /// is <see cref="AppState.LastFailure"/> (the caller records it first): an integrity or validation failure
    /// (<see cref="RetriedInSlot"/>) gets no retries, so the next check is the next regular one at once; the slot and
    /// the count are still recorded, so the status shows the failure.
    /// </summary>
    public static void RecordFailure(ScheduleSpec spec, AppState state, DateTimeOffset? slot, DateTimeOffset nowUtc)
    {
        // Interval: the due time moves with each retry, so the chain keeps the first one.
        var key = spec.Frequency == ScheduleFrequency.Interval && state.RetrySlotUtc is { } chain && state.SlotFailures > 0
            ? chain
            : slot ?? nowUtc;
        if (state.RetrySlotUtc == key) state.SlotFailures++;
        else { state.RetrySlotUtc = key; state.SlotFailures = 1; }
        var retry = state.SlotFailures <= RetriesPerSlot && RetriedInSlot(state.LastFailure?.Code);
        state.NextCheckUtc = retry ? nowUtc + RetryDelay : NextCheck(spec, nowUtc);
        // Interval: the retries count against the same due time until they run out (or are not wanted).
        if (spec.Frequency == ScheduleFrequency.Interval && !retry) state.RetrySlotUtc = null;
    }

    /// <summary>
    /// When an app that is not due now is next looked at: its NextCheckUtc, or for Daily and Weekly the next slot
    /// when that is unset or past. Null for an Interval app never checked.
    /// </summary>
    public static DateTimeOffset? UpcomingCheck(ScheduleSpec spec, AppState state, DateTimeOffset nowUtc, TimeZoneInfo? zone = null)
    {
        if (spec.Frequency == ScheduleFrequency.Interval) return state.NextCheckUtc;
        return state.NextCheckUtc is { } next && next > nowUtc ? next : NextSlot(spec, nowUtc, zone);
    }

    /// <summary>Clears the retry count after a run that did not fail.</summary>
    public static void RecordSuccess(AppState state, DateTimeOffset nowUtc)
    {
        state.LastSuccessUtc = nowUtc;
        state.RetrySlotUtc = null;
        state.SlotFailures = 0;
    }

    /// <summary>Plain words for a schedule ("Every day at 03:00", "Mon, Thu at 22:30", "Every 1 day").</summary>
    public static string Describe(ScheduleSpec spec)
    {
        var at = SlotTime(spec).ToString("HH:mm", CultureInfo.InvariantCulture);
        return spec.Frequency switch
        {
            ScheduleFrequency.Daily => $"Every day at {at}",
            ScheduleFrequency.Weekly => $"{(spec.Days.Count == 0 ? "Mon" : string.Join(", ", spec.Days.Where(IsDayToken).Select(d => d.Trim()[..3])))} at {at}",
            _ => TryDuration(spec.Every, out var e) ? $"Every {DescribeSpan(e)}" + (spec.At is null ? "" : $", near {spec.At}") : $"Every {spec.Every}",
        };
    }

    private static string DescribeSpan(TimeSpan t) => DurationWords.ToWords(t);

    /// <summary>True when publishing is allowed right now under the maintenance window (none = always).</summary>
    public static bool InMaintenanceWindow(ScheduleSpec spec, DateTimeOffset nowLocal)
    {
        var w = spec.MaintenanceWindow;
        if (w is null) return true;
        if (w.Days.Count > 0 && !w.Days.Any(d => TryDay(d, out var day) && day == nowLocal.DayOfWeek)) return false;
        if (!TimeOnly.TryParseExact(w.Start, "HH:mm", out var start) || !TimeOnly.TryParseExact(w.End, "HH:mm", out var end)) return true;
        var t = TimeOnly.FromDateTime(nowLocal.DateTime);
        return start <= end ? (t >= start && t <= end) : (t >= start || t <= end);
    }

    public static bool TryDuration(string? value, out TimeSpan result)
    {
        result = TimeSpan.Zero;
        if (string.IsNullOrWhiteSpace(value)) return false;
        try { result = XmlConvert.ToTimeSpan(value); return true; }
        catch (FormatException) { return false; }
    }
}
