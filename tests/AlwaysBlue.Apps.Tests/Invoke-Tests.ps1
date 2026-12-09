<#
    .SYNOPSIS
        Imports the AlwaysBlue.Apps module, runs the Pester tests in this folder and runs PSScriptAnalyzer over the module.

    .EXAMPLE
        powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests\AlwaysBlue.Apps.Tests\Invoke-Tests.ps1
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
$ModulePath = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($PSScriptRoot, "..", "..", "modules", "AlwaysBlue.Apps"))
$ManifestPath = [System.IO.Path]::Combine($ModulePath, "AlwaysBlue.Apps.psd1")
$Failed = $false

Write-Host "Module path: $ModulePath"
Import-Module -Name $ManifestPath -Force -ErrorAction "Stop"

#region Pester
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
    $Configuration.TestResult.OutputPath = [System.IO.Path]::Combine([System.IO.Path]::GetTempPath(), "AlwaysBlue.Apps.TestResults.xml")

    $Result = Invoke-Pester -Configuration $Configuration
    Write-Host ""
    Write-Host ("Pester: {0} passed, {1} failed, {2} skipped, {3} inconclusive, {4} not run" -f $Result.PassedCount, $Result.FailedCount, $Result.SkippedCount, $Result.InconclusiveCount, $Result.NotRunCount)
    if ($Result.FailedCount -gt 0) {
        $Failed = $true
    }
}
#endregion

#region PSScriptAnalyzer
if (-not $SkipAnalyzer) {
    Import-Module -Name "PSScriptAnalyzer" -Force -ErrorAction "Stop"
    Write-Host "PSScriptAnalyzer version: $((Get-Module -Name 'PSScriptAnalyzer').Version)"

    # Settings use a relative CustomRulePath (.rules/LowercaseKeyword.psm1), so run from the module root
    Push-Location -Path $ModulePath
    try {
        $Settings = [System.IO.Path]::Combine($ModulePath, ".rules", "PSScriptAnalyzerSettings.psd1")
        $Files = Get-ChildItem -Path $ModulePath -Recurse -Include "*.ps1", "*.psm1", "*.psd1" -File |
            Where-Object { $_.FullName -notlike "*\.rules\*" }
        $Findings = @()
        foreach ($File in $Files) {
            $Findings += @(Invoke-ScriptAnalyzer -Path $File.FullName -Settings $Settings -Severity "Error", "Warning" -ErrorAction "Stop")
        }
    }
    finally {
        Pop-Location
    }

    Write-Host ""
    if ($Findings.Count -gt 0) {
        $Findings | Format-Table -Property "Severity", "RuleName", "ScriptName", "Line", "Message" -AutoSize -Wrap | Out-String -Width 200 | Write-Host
        Write-Host ("PSScriptAnalyzer: {0} finding(s) ({1} error(s), {2} warning(s)) across {3} file(s)" -f $Findings.Count, @($Findings | Where-Object { $_.Severity -eq "Error" }).Count, @($Findings | Where-Object { $_.Severity -eq "Warning" }).Count, $Files.Count)
        $Failed = $true
    }
    else {
        Write-Host ("PSScriptAnalyzer: 0 findings across {0} file(s)" -f $Files.Count)
    }
}
#endregion

if ($Failed) {
    Write-Host "RESULT: FAILED"
    exit 1
}
else {
    Write-Host "RESULT: PASSED"
    exit 0
}
