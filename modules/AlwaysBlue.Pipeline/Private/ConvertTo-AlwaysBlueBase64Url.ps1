function ConvertTo-AlwaysBlueBase64Url {
    <#
        .SYNOPSIS
            Base64url (RFC 7515) of a byte array or a UTF-8 string, without padding: what the segments of a JWT are made of.
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.Object] $InputObject
    )

    $bytes = if ($InputObject -is [System.Byte[]]) { [System.Byte[]]$InputObject } else { [System.Text.Encoding]::UTF8.GetBytes([System.String]$InputObject) }
    [System.Convert]::ToBase64String($bytes).TrimEnd("=").Replace("+", "-").Replace("/", "_")
}
