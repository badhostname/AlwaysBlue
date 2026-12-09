function Update-AlwaysBlueVersionString {
    <#
        .SYNOPSIS
            Wrapp's ReplaceVersion: replaces the old dotted version first (more specific), then the underscored one unless identical.
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $false, Position = 0)]
        [AllowNull()]
        [AllowEmptyString()]
        [System.String] $Text,

        [Parameter(Mandatory = $false)]
        [AllowEmptyString()]
        [System.String] $OldDot = "",

        [Parameter(Mandatory = $false)]
        [AllowEmptyString()]
        [System.String] $NewDot = "",

        [Parameter(Mandatory = $false)]
        [AllowEmptyString()]
        [System.String] $OldUnderscore = "",

        [Parameter(Mandatory = $false)]
        [AllowEmptyString()]
        [System.String] $NewUnderscore = ""
    )

    if ([System.String]::IsNullOrEmpty($Text)) { return "" }
    $result = $Text
    if (-not [System.String]::IsNullOrEmpty($OldDot) -and -not [System.String]::IsNullOrEmpty($NewDot)) {
        $result = $result.Replace($OldDot, $NewDot)
    }
    if (-not [System.String]::IsNullOrEmpty($OldUnderscore) -and -not [System.String]::IsNullOrEmpty($NewUnderscore) -and $OldUnderscore -ne $OldDot) {
        $result = $result.Replace($OldUnderscore, $NewUnderscore)
    }
    return $result
}
