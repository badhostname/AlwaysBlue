function Get-AlwaysBlueAppsPath {
    <#
        .SYNOPSIS
            Returns the path that contains the 'Apps' and 'Manifests' folders.
            Uses $env:ALWAYSBLUE_APPS_PATH when set and valid; otherwise the module's own folder.
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param ()

    if (Test-Path -Path "Env:ALWAYSBLUE_APPS_PATH") {
        if (Test-Path -Path ${Env:ALWAYSBLUE_APPS_PATH} -PathType "Container") {
            return (Resolve-Path -Path ${Env:ALWAYSBLUE_APPS_PATH}).Path
        }
        else {
            Write-Warning -Message "Environment variable 'ALWAYSBLUE_APPS_PATH' is set but does not point to a valid path. Using the module folder."
        }
    }

    # Default to the module directory, which ships the Apps and Manifests folders
    $ModuleBase = $MyInvocation.MyCommand.Module.ModuleBase
    if ([System.String]::IsNullOrEmpty($ModuleBase)) {
        $ModuleBase = if ($MyInvocation.MyCommand.Module) { $MyInvocation.MyCommand.Module.ModuleBase } else { Split-Path -Path $PSScriptRoot -Parent }
    }
    return $ModuleBase
}
