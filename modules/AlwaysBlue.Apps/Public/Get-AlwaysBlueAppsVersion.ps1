function Get-AlwaysBlueAppsVersion {
    <#
        .SYNOPSIS
            Returns the AlwaysBlue.Apps module version, the apps path in use and the number of application manifests found.
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param ()

    $AppsPath = Get-AlwaysBlueAppsPath
    $ManifestPath = Join-Path -Path $AppsPath -ChildPath "Manifests"
    $Manifests = @(Get-ChildItem -Path $ManifestPath -Filter "*.json" -ErrorAction "SilentlyContinue")

    $PSObject = [PSCustomObject] @{
        ModuleVersion = Get-ModuleVersion
        AppsPath      = $AppsPath
        Manifests     = $Manifests.Count
    }
    Write-Output -InputObject $PSObject
}
