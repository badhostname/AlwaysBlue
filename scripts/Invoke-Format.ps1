<#
.SYNOPSIS
    Applies (or with -Check, verifies) the C# whitespace rules in .editorconfig.

.DESCRIPTION
    Runs `dotnet format whitespace` over AlwaysBlue.slnx. Files ported from
    Unwrapped or Wrapp (a "Ported from ..." line in their first five lines)
    are left out: they stay near-verbatim so upstream fixes can be ported by
    diff, and reformatting them would break that.

    -Check fails (exit 1) when any file would change; CI and
    scripts/Test-Change.ps1 run it that way.

.EXAMPLE
    powershell -File scripts/Invoke-Format.ps1            # fix
    powershell -File scripts/Invoke-Format.ps1 -Check     # verify only
#>
[CmdletBinding()]
param(
    [switch] $Check
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)

# Ported files: kept as their upstream wrote them.
$ported = Get-ChildItem -Path (Join-Path $root 'src'), (Join-Path $root 'tests') -Recurse -Filter *.cs |
    Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' } |
    Where-Object { (Get-Content -LiteralPath $_.FullName -TotalCount 5) -match 'Ported from (Unwrapped|Wrapp)' } |
    ForEach-Object { $_.FullName.Substring($root.Length + 1) }

$formatArgs = @('format', 'whitespace', (Join-Path $root 'AlwaysBlue.slnx'), '--verbosity', 'minimal')
if ($Check) { $formatArgs += '--verify-no-changes' }
if ($ported) { $formatArgs += '--exclude'; $formatArgs += $ported }

Push-Location $root
try {
    & dotnet @formatArgs
    $code = $LASTEXITCODE
}
finally {
    Pop-Location
}

if ($code -ne 0) {
    if ($Check) { Write-Host 'Formatting: files need changes. Run scripts/Invoke-Format.ps1 to fix them.' -ForegroundColor Red }
    exit 1
}
Write-Host ('Formatting: clean ({0} ported files left as upstream wrote them).' -f @($ported).Count)
