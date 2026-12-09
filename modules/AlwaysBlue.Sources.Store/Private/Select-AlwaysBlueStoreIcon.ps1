function Select-AlwaysBlueStoreIcon {
    <#
        .SYNOPSIS
            The listing image Intune should show: a square logo or tile, the smallest at least 300 px wide (else the
            largest), as a URL; $null when the listing has none.
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $false)]
        [AllowNull()]
        [System.Object[]] $Images
    )

    $square = @($Images | Where-Object {
            $null -ne $_ -and $_.Url -and ([System.String]$_.ImageType) -in @("logo", "tile", "BoxArt") -and
            [System.Int32]$_.Width -gt 0 -and [System.Int32]$_.Width -eq [System.Int32]$_.Height -and ([System.String]$_.Url) -match '^https://'
        })
    if ($square.Count -eq 0) { return $null }
    $bigEnough = @($square | Where-Object { [System.Int32]$_.Width -ge 300 } | Sort-Object -Property { [System.Int32]$_.Width })
    $pick = if ($bigEnough.Count -gt 0) { $bigEnough[0] } else { $square | Sort-Object -Property { [System.Int32]$_.Width } -Descending | Select-Object -First 1 }
    [System.String]$pick.Url
}
