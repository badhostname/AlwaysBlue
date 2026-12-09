<#
    .SYNOPSIS
        AlwaysBlue.Sources.Chocolatey loader: dot-sources Public/ and Private/. No network access at import.
#>
[CmdletBinding(SupportsShouldProcess = $false)]
param ()

$Public = @( Get-ChildItem -Path (Join-Path -Path $PSScriptRoot -ChildPath "Public\*.ps1") -ErrorAction "Stop" )
$Private = @( Get-ChildItem -Path (Join-Path -Path $PSScriptRoot -ChildPath "Private\*.ps1") -ErrorAction "Stop" )

# Load the files as ONE script block. Windows PowerShell pays a fixed cost for every file it dot-sources: the
# Pipeline module's 87 files took 4.4 s one by one and 0.2 s as one block. using lines move to the top, where
# PowerShell wants them. $env:ALWAYSBLUE_MODULE_FILES = "1" dot-sources file by file instead, so an error or the
# debugger names the file.
$Files = @($Public + $Private)
if ($env:ALWAYSBLUE_MODULE_FILES -eq "1") {
    foreach ($Import in $Files) { . $Import.FullName }
}
else {
    $Usings = [System.Text.StringBuilder]::new()
    $Body = [System.Text.StringBuilder]::new()
    foreach ($Import in $Files) {
        foreach ($Line in [System.IO.File]::ReadAllLines($Import.FullName)) {
            if ($Line -match '^\s*using\s+(namespace|assembly|module)\s') { [void]$Usings.AppendLine($Line) } else { [void]$Body.AppendLine($Line) }
        }
    }
    . ([System.Management.Automation.ScriptBlock]::Create($Usings.ToString() + $Body.ToString()))
}
$script:ChocolateyHttpClient = $null

Export-ModuleMember -Function $Public.BaseName
