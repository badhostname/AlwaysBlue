// AlwaysBlue.Core: a run keeps the AppState it loaded at its start and saves it minutes later. A technician may
// have written the same file meanwhile (an evaluation from the GUI or `evaluate`). The run owns everything it
// changes; the technician owns the evaluation fields, which a run never sets. The save keeps both.
namespace AlwaysBlue.State;

public static class StateMerge
{
    /// <summary>
    /// The run's state with the technician-owned fields of <paramref name="disk"/> (what the file holds now) carried
    /// over: each version's AssignedTo, AssignedAt, EvaluationStatus and EvaluationNotes. A version the run forgot
    /// about stays forgotten. LastReminderUtc is the later of the two (the run's Notify sets it).
    /// </summary>
    public static AppState RunOverTechnician(AppState run, AppState disk)
    {
        foreach (var (version, mine) in run.Versions)
        {
            if (!disk.Versions.TryGetValue(version, out var theirs)) continue;
            mine.AssignedTo = theirs.AssignedTo;
            mine.AssignedAt = theirs.AssignedAt;
            mine.EvaluationStatus = theirs.EvaluationStatus;
            mine.EvaluationNotes = theirs.EvaluationNotes;
            if (theirs.LastReminderUtc is { } t && (mine.LastReminderUtc is null || t > mine.LastReminderUtc)) mine.LastReminderUtc = t;
        }
        return run;
    }
}
