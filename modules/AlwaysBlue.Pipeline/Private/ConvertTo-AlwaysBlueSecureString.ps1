function ConvertTo-AlwaysBlueSecureString {
    <#
        .SYNOPSIS
            A read-only SecureString built character by character from a string a provider handed back in the clear
            (an environment variable, a vault that returns strings). The caller drops its plain copy right after.
    #>
    [OutputType([System.Security.SecureString])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [AllowEmptyString()]
        [System.String] $Value
    )

    $secure = [System.Security.SecureString]::new()
    foreach ($c in $Value.ToCharArray()) { $secure.AppendChar($c) }
    $secure.MakeReadOnly()
    $secure
}
