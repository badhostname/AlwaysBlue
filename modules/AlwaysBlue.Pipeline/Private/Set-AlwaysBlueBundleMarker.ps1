function Set-AlwaysBlueBundleMarker {
    <#
        .SYNOPSIS
            Writes a bundle's Script\AlwaysBlue.json back (UTF-8 without BOM, atomic), keeping every key the marker already had.
    #>
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true, Position = 0)]
        [System.String] $Bundle,

        [Parameter(Mandatory = $true, Position = 1)]
        [System.Object] $Marker
    )

    $path = Join-Path -Path (Join-Path -Path $Bundle -ChildPath "Script") -ChildPath "AlwaysBlue.json"
    Write-AlwaysBlueJsonFile -Path $path -InputObject $Marker
}
