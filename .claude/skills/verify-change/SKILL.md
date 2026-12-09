---
name: verify-change
description: Run AlwaysBlue's pre-hand-back checks (build, C# formatting, script self-tests, and the xUnit and Pester suites affected by the change) and report the result. Use before saying work is done, when the user asks to run the tests, or to check that CI will pass.
---

# Verify a change

`scripts/Test-Change.ps1` runs the same checks CI runs on Windows PowerShell,
stopping at the first failure:

1. `dotnet build AlwaysBlue.slnx`
2. `scripts/Invoke-Format.ps1 -Check` (ported Unwrapped and Wrapp files are excluded)
3. `scripts/Find-HelpTextIssues.ps1 -SelfTest`
4. The suites for what changed: Core and GUI (xUnit; the GUI suite renders
   views off-screen and checks the help-key contract), Apps and Pipeline
   (Pester plus PSScriptAnalyzer)

## Usage

```powershell
powershell -File scripts/Test-Change.ps1                  # suites picked from changed paths
powershell -File scripts/Test-Change.ps1 -Suite All       # every suite (about 5 minutes)
powershell -File scripts/Test-Change.ps1 -Suite GUI,Core
```

With no commit in the repository yet, every suite runs.

## Workflow

1. Run the script. Do not run it in the background and move on; wait for the table.
2. If formatting fails, run `powershell -File scripts/Invoke-Format.ps1`,
   look at what changed, and run the check again.
3. If a test fails, read its output, fix the cause, and run again. Never
   skip, delete or weaken a test to get green; if a test is wrong, say why
   and ask.
4. When GUI views changed, open the PNGs the GUI tests wrote under
   `tests/AlwaysBlue.GUI.Tests/bin/Debug/net8.0-windows/renders/` and look at them.
5. Report the summary table (step, result, seconds) and anything skipped.

## Execution expectations

- The script never edits files. Formatting fixes come only from
  `Invoke-Format.ps1`, which leaves ported files alone.
- Pester suites take 1 to 3 minutes each; the Pipeline suite is the slowest.
- Tests that need Wrapp.Packager skip themselves when it is absent; say so if
  the change touches packaging.
