function Get-AlwaysBlueRoutedPackage {
    <#
        .SYNOPSIS
            The packages Invoke-WrappPackaging would publish: enabled (IsEnabled not false), in PackageNames when given, with a route
            (TenantId or SiteCode) inside Filter when given. Mirrors Wrapp.Packager's Group-PackagesByTarget.
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding()]
    param (
        [Parameter(Mandatory = $false)]
        [System.Object[]] $Packages,

        [Parameter(Mandatory = $true)]
        [ValidateSet("TenantId", "SiteCode")]
        [System.String] $RouteKey,

        [Parameter(Mandatory = $false)]
        [System.String[]] $Filter,

        [Parameter(Mandatory = $false)]
        [System.String[]] $PackageNames
    )

    foreach ($p in @($Packages)) {
        if ($null -eq $p) { continue }
        if ($null -ne $p.PSObject.Properties["IsEnabled"] -and $p.IsEnabled -eq $false) { continue }
        if ($PackageNames -and $PackageNames.Count -gt 0 -and $p.AppName -notin $PackageNames) { continue }
        $route = if ($null -ne $p.PSObject.Properties[$RouteKey]) { [System.String]$p.$RouteKey } else { "" }
        if ([System.String]::IsNullOrWhiteSpace($route)) { continue }
        if ($Filter -and $Filter.Count -gt 0 -and $route -notin $Filter) { continue }
        [PSCustomObject]@{ Name = [System.String]$p.AppName; Route = $route }
    }
}
