<#
.SYNOPSIS
    The checks to run before handing a change back: build, formatting, and the
    test suites the change touches.

.DESCRIPTION
    Runs, in order, stopping at the first failure:
      1. dotnet build AlwaysBlue.slnx (warnings are listed, errors fail)
      2. scripts/Invoke-Format.ps1 -Check, and the self-tests of the scripts
         the skills use (Find-HelpTextIssues.ps1 -SelfTest)
      3. the chosen suites: Core (xUnit), GUI (xUnit, off-screen renders and the
         help-key contract), Apps, Pipeline and Sources (Pester +
         PSScriptAnalyzer, Windows PowerShell 5.1)

    With no -Suite, the suites are picked from what changed under src/, tests/
    and modules/ since the last commit (every suite when the repository has no
    commit yet, or when nothing could be worked out).

    The script does not change files. It is the same set of checks CI runs,
    minus the PowerShell 7 pass and the health check.

.EXAMPLE
    powershell -File scripts/Test-Change.ps1                 # suites for what changed
    powershell -File scripts/Test-Change.ps1 -Suite All
    powershell -File scripts/Test-Change.ps1 -Suite GUI,Core
#>
[CmdletBinding()]
param(
    # Auto, All, Core, GUI, Apps, Pipeline, Sources; several as a comma list ("GUI,Core").
    [string[]] $Suite = @('Auto')
)

$ErrorActionPreference = 'Stop'
# powershell -File passes "GUI,Core" as one string: split it here.
$Suite = @($Suite | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
$known = 'Auto', 'All', 'Core', 'GUI', 'Apps', 'Pipeline', 'Sources'
foreach ($s in $Suite) {
    if ($known -notcontains $s) { throw "Unknown suite '$s'. Use one or more of: $($known -join ', ')." }
}
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$results = New-Object System.Collections.Generic.List[object]

function Step([string] $Name, [scriptblock] $Body) {
    Write-Host ''
    Write-Host "== $Name" -ForegroundColor Cyan
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    & $Body
    $ok = ($LASTEXITCODE -eq 0)
    $results.Add([pscustomobject]@{ Step = $Name; Result = $(if ($ok) { 'passed' } else { 'FAILED' }); Seconds = [int]$watch.Elapsed.TotalSeconds })
    if (-not $ok) { Summary; exit 1 }
}

function Summary {
    Write-Host ''
    $results | Format-Table -AutoSize | Out-String | Write-Host
}

function ChangedSuites {
    Push-Location $root
    try {
        # No commit yet: every suite. Windows PowerShell turns git's stderr into an error under 'Stop', so ask quietly.
        $ErrorActionPreference = 'Continue'
        & git rev-parse --quiet --verify HEAD 2>&1 | Out-Null
        $ErrorActionPreference = 'Stop'
        if ($LASTEXITCODE -ne 0) { return @('Core', 'GUI', 'Apps', 'Pipeline', 'Sources') }
        $paths = @(& git diff --name-only HEAD) + @(& git ls-files --others --exclude-standard)
    }
    finally { Pop-Location }

    $picked = New-Object System.Collections.Generic.HashSet[string]
    foreach ($p in $paths) {
        switch -Regex ($p) {
            '^src/AlwaysBlue\.Core/|^tests/AlwaysBlue\.Core\.Tests/' { [void]$picked.Add('Core'); [void]$picked.Add('GUI') }
            '^src/AlwaysBlue\.GUI/|^tests/AlwaysBlue\.GUI\.Tests/' { [void]$picked.Add('GUI') }
            '^src/AlwaysBlue\.Host/' { [void]$picked.Add('Core') }
            '^modules/AlwaysBlue\.Apps/|^tests/AlwaysBlue\.Apps\.Tests/' { [void]$picked.Add('Apps') }
            '^modules/AlwaysBlue\.Pipeline/|^tests/AlwaysBlue\.Pipeline\.Tests/|^templates/' { [void]$picked.Add('Pipeline'); [void]$picked.Add('Core'); [void]$picked.Add('Sources') }
            '^modules/AlwaysBlue\.Sources\.|^tests/AlwaysBlue\.Sources\.Tests/' { [void]$picked.Add('Sources'); [void]$picked.Add('Core') }
            '^catalog/|^schemas/' { [void]$picked.Add('Core'); [void]$picked.Add('GUI') }
        }
    }
    if ($picked.Count -eq 0) { return @('Core', 'GUI', 'Apps', 'Pipeline', 'Sources') }
    return @($picked)
}

if ($Suite -contains 'All') { $run = @('Core', 'GUI', 'Apps', 'Pipeline', 'Sources') }
elseif ($Suite -contains 'Auto') { $run = ChangedSuites }
else { $run = $Suite }
Write-Host ("Suites: {0}" -f ($run -join ', '))

Push-Location $root
try {
    Step 'Build' { dotnet build AlwaysBlue.slnx -nologo -v q }
    Step 'Formatting' { powershell -NoProfile -File (Join-Path $root 'scripts\Invoke-Format.ps1') -Check }
    Step 'Script self-tests' { powershell -NoProfile -File (Join-Path $root 'scripts\Find-HelpTextIssues.ps1') -SelfTest }
    if ($run -contains 'Core') { Step 'Core tests' { dotnet test tests/AlwaysBlue.Core.Tests --no-build -nologo } }
    if ($run -contains 'GUI') { Step 'GUI tests' { dotnet test tests/AlwaysBlue.GUI.Tests --no-build -nologo } }
    if ($run -contains 'Apps') { Step 'Apps Pester' { powershell -NoProfile -File (Join-Path $root 'tests\AlwaysBlue.Apps.Tests\Invoke-Tests.ps1') } }
    if ($run -contains 'Pipeline') { Step 'Pipeline Pester' { powershell -NoProfile -File (Join-Path $root 'tests\AlwaysBlue.Pipeline.Tests\Invoke-Tests.ps1') } }
    if ($run -contains 'Sources') { Step 'Sources Pester' { powershell -NoProfile -File (Join-Path $root 'tests\AlwaysBlue.Sources.Tests\Invoke-Tests.ps1') } }
}
finally { Pop-Location }

Summary
Write-Host 'All checks passed.' -ForegroundColor Green
