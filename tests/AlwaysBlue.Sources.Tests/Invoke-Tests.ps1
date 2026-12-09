<#
    .SYNOPSIS
        Imports every source module (modules\AlwaysBlue.Sources.*: winget, Chocolatey) and AlwaysBlue.Pipeline (for Select-AlwaysBlueCandidate), runs the Pester tests in this folder and runs PSScriptAnalyzer over each source module.

    .EXAMPLE
        powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests\AlwaysBlue.Sources.Tests\Invoke-Tests.ps1
#>
[CmdletBinding()]
param (
    [Parameter(Mandatory = $false)]
    [System.Management.Automation.SwitchParameter] $SkipAnalyzer,

    [Parameter(Mandatory = $false)]
    [System.Management.Automation.SwitchParameter] $SkipTests
)

$ErrorActionPreference = "Stop"
. ([System.IO.Path]::Combine($PSScriptRoot, "..", "Shared", "Use-LongTempPath.ps1"))
$ModulesRoot = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($PSScriptRoot, "..", "..", "modules"))
$SourceModules = @(Get-ChildItem -Path $ModulesRoot -Directory -Filter "AlwaysBlue.Sources.*" | Sort-Object -Property Name)
$Failed = $false

foreach ($Module in $SourceModules) {
    Write-Host "Module path: $($Module.FullName)"
    Import-Module -Name ([System.IO.Path]::Combine($Module.FullName, "$($Module.Name).psd1")) -Force -ErrorAction "Stop"
}
Import-Module -Name ([System.IO.Path]::Combine($ModulesRoot, "AlwaysBlue.Pipeline", "AlwaysBlue.Pipeline.psd1")) -Force -ErrorAction "Stop"

if (-not $SkipTests) {
    Import-Module -Name "Pester" -MinimumVersion "5.0.0" -MaximumVersion "5.99.99" -Force -ErrorAction "Stop"
    Write-Host "Pester version: $((Get-Module -Name 'Pester').Version)"
    $Configuration = New-PesterConfiguration
    $Configuration.Run.Path = $PSScriptRoot
    $Configuration.Run.PassThru = $true
    $Configuration.Run.Exit = $false
    $Configuration.Output.Verbosity = "Detailed"
    $Configuration.TestResult.Enabled = $true
    $Configuration.TestResult.OutputFormat = "NUnitXml"
    $Configuration.TestResult.OutputPath = [System.IO.Path]::Combine([System.IO.Path]::GetTempPath(), "AlwaysBlue.Sources.TestResults.xml")
    $Result = Invoke-Pester -Configuration $Configuration
    Write-Host ""
    Write-Host ("Pester: {0} passed, {1} failed, {2} skipped, {3} inconclusive, {4} not run" -f $Result.PassedCount, $Result.FailedCount, $Result.SkippedCount, $Result.InconclusiveCount, $Result.NotRunCount)
    if ($Result.FailedCount -gt 0) { $Failed = $true }
}

if (-not $SkipAnalyzer) {
    Import-Module -Name "PSScriptAnalyzer" -Force -ErrorAction "Stop"
    Write-Host "PSScriptAnalyzer version: $((Get-Module -Name 'PSScriptAnalyzer').Version)"
    $Findings = @()
    $Files = @()
    foreach ($Module in $SourceModules) {
        $ModulePath = $Module.FullName
        Push-Location -Path $ModulePath
        try {
            $Settings = [System.IO.Path]::Combine($ModulePath, ".rules", "PSScriptAnalyzerSettings.psd1")
            $ModuleFiles = @(Get-ChildItem -Path $ModulePath -Recurse -Include "*.ps1", "*.psm1", "*.psd1" -File | Where-Object { $_.FullName -notlike "*\.rules\*" })
            $Files += $ModuleFiles
            foreach ($File in $ModuleFiles) {
                $Findings += @(Invoke-ScriptAnalyzer -Path $File.FullName -Settings $Settings -Severity "Error", "Warning" -ErrorAction "Stop")
            }
        }
        finally { Pop-Location }
    }
    Write-Host ""
    if ($Findings.Count -gt 0) {
        $Findings | Format-Table -Property "Severity", "RuleName", "ScriptName", "Line", "Message" -AutoSize -Wrap | Out-String -Width 200 | Write-Host
        Write-Host ("PSScriptAnalyzer: {0} finding(s) across {1} file(s)" -f $Findings.Count, $Files.Count)
        $Failed = $true
    }
    else { Write-Host ("PSScriptAnalyzer: 0 findings across {0} file(s)" -f $Files.Count) }
}

if ($Failed) { Write-Host "RESULT: FAILED"; exit 1 } else { Write-Host "RESULT: PASSED"; exit 0 }
