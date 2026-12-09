<#
.SYNOPSIS
    Points this clone's git hooks at .githooks (the formatting pre-commit check).

.DESCRIPTION
    Sets `git config core.hooksPath .githooks` for this repository only. The
    pre-commit hook runs scripts/Invoke-Format.ps1 -Check when a staged file is
    C#, so a commit never fails the CI format gate. Undo with
    `git config --unset core.hooksPath`.

.EXAMPLE
    powershell -File scripts/Install-GitHooks.ps1
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
Push-Location $root
try {
    & git config core.hooksPath .githooks
    if ($LASTEXITCODE -ne 0) { throw 'git config failed.' }
    Write-Host "Git hooks now run from $(Join-Path $root '.githooks')."
}
finally {
    Pop-Location
}
