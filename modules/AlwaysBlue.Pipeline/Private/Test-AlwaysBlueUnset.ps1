function Test-AlwaysBlueUnset {
    <#
        .SYNOPSIS
            True when a bundle value carries nothing yet: null, blank, or still a literal {{placeholder}} (a template's
            "Company": "{{Company}}"), so the caller's value is used instead of filling a token with itself.
    #>
    [OutputType([System.Boolean])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $false, Position = 0)]
        [System.Object] $Value
    )
    $s = [System.String]$Value
    return [System.String]::IsNullOrWhiteSpace($s) -or $s.Contains("{{")
}
