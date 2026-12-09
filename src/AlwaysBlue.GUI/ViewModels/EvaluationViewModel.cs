// AlwaysBlue: the Evaluation form - the technician's side of a NewVersion
// mail. Where the version stands, who is looking at it, and notes; the
// editor writes it through AlwaysBlue.State.Evaluation.Apply, the same helper
// `AlwaysBlueService evaluate` uses, so the rules (assigning takes a Pending version
// to In progress, notes are stamped with the author) live once.
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AlwaysBlue.State;

namespace AlwaysBlue.ViewModels;

public sealed partial class EvaluationViewModel : ObservableObject
{
    public static readonly Choice[] StatusChoices = Choices.EvaluationStatus;

    public EvaluationViewModel(string appName, string version, EvaluationStatus? status, IEnumerable<string> assignedTo, string? notesSoFar)
    {
        AppName = appName;
        Version = version;
        _status = status ?? EvaluationStatus.Pending;
        _assignToText = string.Join(Environment.NewLine, assignedTo);
        NotesSoFar = notesSoFar ?? "";
    }

    public string AppName { get; }
    public string Version { get; }
    public string Headline => $"{AppName} {Version}";

    /// <summary>The notes recorded so far, newest last (read-only; new notes are appended).</summary>
    public string NotesSoFar { get; }
    public bool HasNotesSoFar => NotesSoFar.Length > 0;

    [ObservableProperty] private EvaluationStatus _status;

    /// <summary>UPNs, one per line; "me" stands for whoever is signed in.</summary>
    [ObservableProperty] private string _assignToText;

    [ObservableProperty] private string _notesText = "";
    [ObservableProperty] private string? _error;

    /// <summary>The note to record, or null when the box is empty.</summary>
    public string? Notes => string.IsNullOrWhiteSpace(NotesText) ? null : NotesText.Trim();

    /// <summary>The assignee lines with "me" resolved to the caller's UPN; empty keeps the current assignees.</summary>
    public IReadOnlyList<string> Assignees(string me)
        => Lines(AssignToText).Select(a => a.Equals("me", StringComparison.OrdinalIgnoreCase) ? me : a).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Null when the form is ready; otherwise what to fix.</summary>
    public string? Validate()
    {
        var bad = Lines(AssignToText).FirstOrDefault(a => !a.Equals("me", StringComparison.OrdinalIgnoreCase) && !a.Contains('@'));
        return bad is null ? null : $"Assign to: '{bad}' is not a user principal name (name@domain). Type one per line, or 'me'.";
    }

    [RelayCommand]
    private void AssignToMe()
    {
        var lines = Lines(AssignToText);
        if (lines.Any(a => a.Equals("me", StringComparison.OrdinalIgnoreCase))) return;
        lines.Add("me");
        AssignToText = string.Join(Environment.NewLine, lines);
    }

    private static List<string> Lines(string text)
        => (text ?? "").Split('\n').Select(s => s.Trim().TrimEnd('\r')).Where(s => s.Length > 0).ToList();
}
