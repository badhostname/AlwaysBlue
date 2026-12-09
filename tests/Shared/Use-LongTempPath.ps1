<#
    .SYNOPSIS
        Sets TEMP and TMP to their long form for the test run.

    .DESCRIPTION
        A GitHub runner's TEMP is an 8.3 short path (C:\Users\RUNNER~1\...),
        while the code under test returns long ones (C:\Users\runneradmin\...),
        so a test that builds its expected path from $env:TEMP failed there
        only. Dot-sourced by each suite's Invoke-Tests.ps1 before Pester runs.
#>
if (-not ("AlwaysBlueTests.LongPath" -as [type])) {
    Add-Type -Namespace "AlwaysBlueTests" -Name "LongPath" -MemberDefinition @'
[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
public static extern uint GetLongPathName(string shortPath, System.Text.StringBuilder longPath, uint size);
'@
}
foreach ($Name in "TEMP", "TMP") {
    $Value = [System.Environment]::GetEnvironmentVariable($Name)
    if ([System.String]::IsNullOrEmpty($Value) -or -not (Test-Path -LiteralPath $Value)) { continue }
    $Buffer = New-Object -TypeName "System.Text.StringBuilder" -ArgumentList 1024
    $Length = [AlwaysBlueTests.LongPath]::GetLongPathName($Value, $Buffer, [uint32] $Buffer.Capacity)
    if ($Length -gt 0 -and $Length -lt $Buffer.Capacity -and $Buffer.ToString() -ne $Value) {
        Write-Host "${Name}: $Value -> $($Buffer.ToString())"
        [System.Environment]::SetEnvironmentVariable($Name, $Buffer.ToString())
    }
}
