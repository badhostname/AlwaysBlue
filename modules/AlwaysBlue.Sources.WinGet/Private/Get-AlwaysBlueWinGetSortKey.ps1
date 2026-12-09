function Get-AlwaysBlueWinGetSortKey {
    <#
        .SYNOPSIS
            A string that sorts version folder names in version order: each run of digits is padded to 12 places,
            so 8.10 sorts above 8.9 and 8.9.6.1 above 8.9.6.
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true, Position = 0)]
        [System.String] $Name
    )

    $key = [System.Text.RegularExpressions.Regex]::Replace($Name.ToLowerInvariant(), '\d+', {
            param($m)
            $digits = $m.Value.TrimStart("0")
            if ($digits.Length -eq 0) { $digits = "0" }
            $digits.PadLeft(12, "0")
        })
    return $key
}
