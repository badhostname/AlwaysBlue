// AlwaysBlue.Core: the evaluation record a technician keeps on a published
// version (who took it, where it stands, what they found). The `evaluate` CLI
// verb and the GUI both go through Evaluation.Apply so the rules live once.
namespace AlwaysBlue.State;

public enum EvaluationStatus { Pending, InProgress, Approved, Rejected }

public static class Evaluation
{
    /// <summary>
    /// Applies an `evaluate` request to a version. Assigning replaces the assignee list and
    /// moves a Pending version to InProgress unless a status is given; notes are appended with
    /// a time stamp and the author. Returns a one-line description of what changed.
    /// </summary>
    public static string Apply(VersionState vs, IReadOnlyList<string>? assign, EvaluationStatus? status, string? notes, string who, DateTimeOffset now)
    {
        var assignees = (assign ?? Array.Empty<string>()).Select(a => a.Trim()).Where(a => a.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (assignees.Count == 0 && status is null && string.IsNullOrWhiteSpace(notes))
            throw new ArgumentException("Nothing to change: give --assign, --status or --notes");

        var changes = new List<string>();
        if (assignees.Count > 0)
        {
            vs.AssignedTo = assignees;
            vs.AssignedAt = now;
            changes.Add($"assigned to {string.Join(", ", assignees)}");
            if (status is null && vs.EvaluationStatus is null or EvaluationStatus.Pending) status = EvaluationStatus.InProgress;
        }
        if (status is not null)
        {
            vs.EvaluationStatus = status;
            changes.Add($"status {status}");
        }
        if (!string.IsNullOrWhiteSpace(notes))
        {
            var line = $"{now:yyyy-MM-dd HH:mm} {who}: {notes.Trim()}";
            vs.EvaluationNotes = string.IsNullOrEmpty(vs.EvaluationNotes) ? line : vs.EvaluationNotes + Environment.NewLine + line;
            changes.Add("notes added");
        }
        return string.Join("; ", changes);
    }

    /// <summary>"me|a@x,b@x" -> UPNs; "me" becomes the caller's UPN (resolved once, only when asked for).</summary>
    public static IReadOnlyList<string> ParseAssignees(string? value, Func<string> me)
    {
        if (string.IsNullOrWhiteSpace(value)) return Array.Empty<string>();
        return value.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(v => v.Trim())
            .Where(v => v.Length > 0)
            .Select(v => v.Equals("me", StringComparison.OrdinalIgnoreCase) ? me() : v)
            .ToList();
    }

    /// <summary>The current user's UPN: `whoami /upn`, else USERNAME@USERDNSDOMAIN, else USERNAME.</summary>
    public static string CurrentUserPrincipalName()
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo("whoami", "/upn") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
                using var p = System.Diagnostics.Process.Start(psi);
                if (p is not null)
                {
                    var text = p.StandardOutput.ReadToEnd().Trim();
                    p.WaitForExit(5000);
                    if (p.ExitCode == 0 && text.Contains('@')) return text;
                }
            }
            catch (Exception) { }
        }
        var user = Environment.UserName;
        var domain = Environment.GetEnvironmentVariable("USERDNSDOMAIN");
        return string.IsNullOrWhiteSpace(domain) ? user : $"{user}@{domain.ToLowerInvariant()}";
    }
}
