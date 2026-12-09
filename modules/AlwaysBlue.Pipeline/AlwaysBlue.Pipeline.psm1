<#
    .SYNOPSIS
        AlwaysBlue.Pipeline module loader: dot-sources Public/, Private/, Private/Steps/ and Private/Checks/.
        No network access at import.
#>
[CmdletBinding(SupportsShouldProcess = $false)]
param ()

$PublicRoot = Join-Path -Path $PSScriptRoot -ChildPath "Public"
$PrivateRoot = Join-Path -Path $PSScriptRoot -ChildPath "Private"
$StepsRoot = Join-Path -Path $PrivateRoot -ChildPath "Steps"
$Public = @( Get-ChildItem -Path (Join-Path -Path $PublicRoot -ChildPath "*.ps1") -ErrorAction "Stop" )
$Private = @( Get-ChildItem -Path (Join-Path -Path $PrivateRoot -ChildPath "*.ps1") -ErrorAction "Stop" )
$Steps = @( Get-ChildItem -Path (Join-Path -Path $StepsRoot -ChildPath "*.ps1") -ErrorAction "Stop" )
# Private/Checks: one file per Integrity.Checks verb (Invoke-AlwaysBlueCheck<Verb>), the Prepare steps' pattern.
$Checks = @( Get-ChildItem -Path (Join-Path -Path (Join-Path -Path $PrivateRoot -ChildPath "Checks") -ChildPath "*.ps1") -ErrorAction "Stop" )

# Load the files as ONE script block. Windows PowerShell pays a fixed cost for every file it dot-sources: the
# Pipeline module's 87 files took 4.4 s one by one and 0.2 s as one block. using lines move to the top, where
# PowerShell wants them. $env:ALWAYSBLUE_MODULE_FILES = "1" dot-sources file by file instead, so an error or the
# debugger names the file.
$Files = @($Public + $Private + $Steps + $Checks)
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
# Wrapp's twelve reserved placeholders (always replaced, even when empty) and AlwaysBlue's additions.
$script:WrappBuiltInNames = @("Company", "Name", "Version", "DotVersion", "Language", "EXEFile", "MSIFile", "GUID", "Date", "Author", "TagFolder", "LocalAppFolder")
$script:AlwaysBlueNames = @("SetupFile", "InstallArgs", "UninstallMatch", "UninstallArgs", "ProductCode", "Sha256", "EvalGroup", "AlwaysBlueId", "Installer", "Staging", "Bundle", "Binaries", "Previous", "Icon")
$script:PlaceholderPattern = '\{\{(?<name>[A-Za-z0-9_-]+)\}\}'
$script:ModuleRoot = $PSScriptRoot

Export-ModuleMember -Function $Public.BaseName
