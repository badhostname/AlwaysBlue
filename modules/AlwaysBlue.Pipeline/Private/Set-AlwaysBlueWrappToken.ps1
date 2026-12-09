function Set-AlwaysBlueWrappToken {
    <#
        .SYNOPSIS
            Promotes a Graph token into the per-tenant globals IntuneWin32App and Wrapp.Packager consume ($Global:AccessToken,
            AuthenticationHeader, AccessTokenTenantID), the exact shape Wrapp's Use-WrappTenantToken produces (it is private to
            Wrapp, so the contract is mirrored here). ExpiresOn is a UTC DateTime, which Test-AccessToken round-trips as text.
    #>
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $TenantId,

        [Parameter(Mandatory = $true)]
        [System.Management.Automation.PSObject] $Token
    )

    $accessToken = [PSCustomObject]@{
        access_token = [System.String]$Token.AccessToken
        AccessToken  = [System.String]$Token.AccessToken
        ExpiresOn    = $Token.ExpiresOn
        Scopes       = $Token.Scopes
        token_type   = "Bearer"
        client_id    = [System.String]$Token.ClientId
    }
    $header = @{
        "Content-Type"  = "application/json"
        "Authorization" = "Bearer " + [System.String]$Token.AccessToken
        "ExpiresOn"     = $Token.ExpiresOn
    }
    Set-Variable -Scope "Global" -Name "AccessToken" -Value $accessToken
    Set-Variable -Scope "Global" -Name "AuthenticationHeader" -Value $header
    Set-Variable -Scope "Global" -Name "AccessTokenTenantID" -Value $TenantId
}
