function ConvertTo-AlwaysBlueWrappTokenEntry {
    <#
        .SYNOPSIS
            The $Global:WrappTokenMap[tenantId] entry Wrapp.Packager's Use-WrappTenantToken expects for a token
            Get-AlwaysBlueGraphToken acquired: AccessToken, ExpiresOnUtc, Scopes, ClientId, RefreshHandle (none: our tokens
            are not MSAL-refreshable, Wrapp falls back to its own refresh if a pass outlives the token).
    #>
    [OutputType([System.Collections.Hashtable])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.Management.Automation.PSObject] $Token
    )

    @{
        AccessToken   = [System.String]$Token.AccessToken
        ExpiresOnUtc  = $Token.ExpiresOn
        Scopes        = $Token.Scopes
        ClientId      = [System.String]$Token.ClientId
        RefreshHandle = $null
    }
}
