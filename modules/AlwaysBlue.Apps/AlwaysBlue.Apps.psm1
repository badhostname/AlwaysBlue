<#
    .SYNOPSIS
        AlwaysBlue.Apps script to initiate the module.
        Module layout and loader are based on the Evergreen module (MIT, Aaron Parker).
#>
[Diagnostics.CodeAnalysis.SuppressMessageAttribute("PSReviewUnusedParameter", "", Justification = "Required for argument completion.")]
[CmdletBinding(SupportsShouldProcess = $false)]
param ()

# The OS name for the user agent string is read on first use (Get-AlwaysBlueUserAgent), not here: a CIM query
# costs about a second on every import.
$script:OSName = $null

# Get public and private function definition files
$PublicRoot = Join-Path -Path $PSScriptRoot -ChildPath "Public"
$PrivateRoot = Join-Path -Path $PSScriptRoot -ChildPath "Private"
$SharedRoot = Join-Path -Path $PSScriptRoot -ChildPath "Shared"
$Public = @( Get-ChildItem -Path (Join-Path -Path $PublicRoot -ChildPath "*.ps1") -ErrorAction "Stop" )
$Private = @( Get-ChildItem -Path (Join-Path -Path $PrivateRoot -ChildPath "*.ps1") -ErrorAction "Stop" )
$Shared = @( Get-ChildItem -Path (Join-Path -Path $SharedRoot -ChildPath "*.ps1") -ErrorAction "Stop" )

# Load the files as ONE script block. Windows PowerShell pays a fixed cost for every file it dot-sources: the
# Pipeline module's 87 files took 4.4 s one by one and 0.2 s as one block. using lines move to the top, where
# PowerShell wants them. $env:ALWAYSBLUE_MODULE_FILES = "1" dot-sources file by file instead, so an error or the
# debugger names the file.
$Files = @($Public + $Private + $Shared)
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
# Get module strings
$script:resourceStrings = Get-ModuleResource

# Apps and Manifests ship inside the module (or are read from $env:ALWAYSBLUE_APPS_PATH). No network access at import.
$script:AppsPath = Get-AlwaysBlueAppsPath
if (-not (Test-Path -Path (Join-Path -Path $script:AppsPath -ChildPath "Apps")) -or -not (Test-Path -Path (Join-Path -Path $script:AppsPath -ChildPath "Manifests"))) {
    Write-Warning -Message "AlwaysBlue.Apps: the 'Apps' and 'Manifests' folders were not found under: $script:AppsPath."
}

# Register the argument completer for the -Name parameter
$Commands = "Get-AlwaysBlueApp", "Find-AlwaysBlueApp", "Export-AlwaysBlueManifest"
Register-ArgumentCompleter -CommandName $Commands -ParameterName "Name" -ScriptBlock {
    param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
    (Get-ChildItem -Path "$(Join-Path -Path (Get-AlwaysBlueAppsPath) -ChildPath 'Manifests')\$wordToComplete*.json" -ErrorAction "SilentlyContinue").BaseName
}

# Export the public functions and aliases
Export-ModuleMember -Function $Public.BaseName -Alias *
