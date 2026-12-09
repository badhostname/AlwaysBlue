function ConvertTo-AlwaysBlueUtcDateTime {
    <#
        .SYNOPSIS
            A Graph timestamp as a UTC DateTime: Windows PowerShell's ConvertFrom-Json leaves ISO 8601 strings as text,
            PowerShell 7's turns them into DateTime; both arrive here. $null when empty or unparsable.
    #>
    [OutputType([System.DateTime])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $false)]
        [AllowNull()]
        [System.Object] $Value
    )

    if ($null -eq $Value) { return $null }
    if ($Value -is [System.DateTime]) { return [System.DateTime]::SpecifyKind($Value.ToUniversalTime(), [System.DateTimeKind]::Utc) }
    if ($Value -is [System.DateTimeOffset]) { return $Value.UtcDateTime }
    $text = [System.String]$Value
    if ([System.String]::IsNullOrWhiteSpace($text)) { return $null }
    $parsed = [System.DateTimeOffset]::MinValue
    if ([System.DateTimeOffset]::TryParse($text, [System.Globalization.CultureInfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::AssumeUniversal, [ref]$parsed)) {
        return $parsed.UtcDateTime
    }
    return $null
}
