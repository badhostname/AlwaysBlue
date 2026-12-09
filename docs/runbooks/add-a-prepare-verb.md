# Add a Prepare verb

Goal: a new kind of step technicians can list under a policy's Prepare steps.
The nine verbs today are Expand, Copy, Move, Delete, Rename, SetJson,
ReplaceText, SetIcon (copy a PNG or JPEG into `Icon\` and name it as the
bundle's icon; `{{Icon}}` is the image the run resolved for the app) and
Script. A `Script` step with inline PowerShell covers most one-offs; add a
verb when the same thing is needed by several apps.

## How a step runs

`Invoke-AlwaysBluePrepareStep` reads the step's `Do` and calls the function
`Invoke-AlwaysBluePrepareStep<Do>` from
`modules\AlwaysBlue.Pipeline\Private\Steps\`. Every verb has the same signature:

```powershell
function Invoke-AlwaysBluePrepareStepMyVerb {
    [CmdletBinding(SupportsShouldProcess = $false)]
    param ($Step, $Context, $Values, $Label)
    ...
}
```

- `$Step` is the step object from the policy; read fields with
  `Get-AlwaysBlueStepValue -Step $Step -Name "Source"`.
- `$Context` is a hashtable of paths: `Installer`, `Staging`, `Bundle`,
  `Binaries`, `Previous`.
- `$Values` holds the placeholder values; expand text with
  `Expand-AlwaysBluePlaceholder -InputObject $text -Values $Values` and
  resolve a path with `Resolve-AlwaysBluePreparePath -Path $text -Root
  $Context["Bundle"] -Values $Values` (relative sources are under the staging
  folder, relative targets under the bundle), then `Resolve-AlwaysBlueGlob`.
- When the source matches nothing call `Test-AlwaysBlueStepMissing -Step $Step
  -Label $Label -What $text`: it throws unless the step says `Required: false`.
- Log with `Write-AlwaysBlueLog -Message "Prepare ${Label}: ..."`. Throw on any
  other failure; the caller turns it into error AB4004 and stops the app.

## Steps

1. Copy `Invoke-AlwaysBluePrepareStepRename.ps1` to
   `Invoke-AlwaysBluePrepareStep<Verb>.ps1` and implement the verb. One
   function per file, named like the file, LF line endings, no BOM.
2. Add the verb to the `Do` enum in `schemas\catalog-entry.schema.json` and to
   the step-type choices in the GUI (`src\AlwaysBlue.GUI\ViewModels\Choices.cs`),
   with a short label and a help line in `Help\HelpContent.xaml`.
3. Add a test to `tests\AlwaysBlue.Pipeline.Tests\Prepare.Tests.ps1` using the
   fixture bundle, and a line to the `has one step file per verb` test in
   `Main.Tests.ps1`.
4. Run `powershell -File tests\AlwaysBlue.Pipeline.Tests\Invoke-Tests.ps1`
   (Pester plus the analyzer) and `dotnet test tests\AlwaysBlue.GUI.Tests`.

## Check

- A policy with the new verb saves without a validation error and the step
  runs in *Build package (no publish)* (the arrow beside *Run now*).
