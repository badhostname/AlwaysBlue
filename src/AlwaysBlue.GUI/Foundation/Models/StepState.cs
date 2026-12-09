// Ported from Unwrapped: src/Unwrapped.GUI/Foundation/Models/StepState.cs - keep near-verbatim; port fixes by diff.
// Ported from Wrapp: src/Wrapp.GUI/Models/PackageProgress.cs (the StepState
// enum only - the packaging progress models around it were not taken).
namespace AlwaysBlue.Models;

public enum StepState
{
    Pending,
    Running,
    Succeeded,
    Failed,
    Skipped
}
