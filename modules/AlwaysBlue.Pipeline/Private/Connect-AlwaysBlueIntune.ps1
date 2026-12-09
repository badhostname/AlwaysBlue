function Connect-AlwaysBlueIntune {
    <#
        .SYNOPSIS
            Makes sure the IntuneWin32App cmdlets can talk to one tenant, reusing Wrapp's connection model rather than a second
            Graph client. In order: a valid session already present for that tenant (Connect-WrappIntune / Connect-MSIntuneGraph
            by the caller) is reused; an injected $Global:WrappTokenMap entry is promoted; a tenant whose AuthFlow AlwaysBlue
            runs itself (ClientSecret, ManagedIdentity) gets a token from Get-AlwaysBlueGraphToken; anything else
            (ClientCert, Interactive, DeviceCode) is Connect-WrappIntune's.

            Returns $true when this call set the session up (the caller clears it with Clear-AlwaysBlueWrappToken when done),
            $false when an existing session was reused.
    #>
    [OutputType([System.Boolean])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $TenantId,

        [Parameter(Mandatory = $false)]
        [System.Object[]] $Tenants,

        [Parameter(Mandatory = $false)]
        [System.Collections.IDictionary] $Secrets,

        [Parameter(Mandatory = $false)]
        [System.String] $DpapiPath
    )

    if (-not (Get-Command -Name "Get-IntuneWin32App" -ErrorAction "SilentlyContinue")) {
        Import-Module -Name "IntuneWin32App" -ErrorAction "SilentlyContinue"
        if (-not (Get-Command -Name "Get-IntuneWin32App" -ErrorAction "SilentlyContinue")) {
            $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9004" -Message "IntuneWin32App is not available: import it first (Wrapp vendors it under modules\IntuneWin32App)" -Category "NotInstalled"))
        }
    }

    $current = Get-Variable -Scope "Global" -Name "AccessTokenTenantID" -ValueOnly -ErrorAction "SilentlyContinue"
    if ($current -and ([System.String]$current) -eq $TenantId -and (Get-Command -Name "Test-AccessToken" -ErrorAction "SilentlyContinue") -and (Test-AccessToken)) {
        Write-AlwaysBlueLog -Message "Tenant $TenantId - reusing the signed-in session"
        return $false
    }

    $map = Get-Variable -Scope "Global" -Name "WrappTokenMap" -ValueOnly -ErrorAction "SilentlyContinue"
    if ($map -is [System.Collections.IDictionary] -and $map.Contains($TenantId) -and $null -ne $map[$TenantId]) {
        $entry = $map[$TenantId]
        Set-AlwaysBlueWrappToken -TenantId $TenantId -Token ([PSCustomObject]@{ AccessToken = $entry.AccessToken; ExpiresOn = $entry.ExpiresOnUtc; Scopes = $entry.Scopes; ClientId = $entry.ClientId })
        Write-AlwaysBlueLog -Message "Tenant $TenantId - using the injected token"
        return $true
    }

    $tenant = Get-AlwaysBlueTenantConfig -Tenants $Tenants -TenantId $TenantId
    if ($null -eq $tenant) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9001" -Message "tenant $TenantId is not signed in and not in -Tenants: pass the tenant's configuration (Key, AuthFlow, ClientId, CertThumbprint or ClientSecret reference) or sign in with Connect-WrappIntune first" -Category "InvalidData" -TargetObject $TenantId))
    }
    $flow = [System.String]$tenant.AuthFlow
    if ($flow -in @("ClientSecret", "ManagedIdentity")) {
        $token = Get-AlwaysBlueTenantToken -Tenant $tenant -Secrets $Secrets -DpapiPath $DpapiPath
        Set-AlwaysBlueWrappToken -TenantId $TenantId -Token $token
        return $true
    }

    if (-not (Get-Command -Name "Connect-WrappIntune" -ErrorAction "SilentlyContinue")) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9004" -Message "Connect-WrappIntune is not available: import Wrapp.Packager first (tenant $TenantId, AuthFlow $flow)" -Category "NotInstalled"))
    }
    $connect = @{ TenantID = $TenantId }
    if (-not [System.String]::IsNullOrWhiteSpace($flow)) { $connect["AuthFlow"] = $flow }
    $clientId = [System.String]$tenant.ClientId
    if (-not [System.String]::IsNullOrWhiteSpace($clientId)) { $connect["ClientID"] = $clientId }
    $thumbprint = [System.String]$tenant.CertThumbprint
    if (-not [System.String]::IsNullOrWhiteSpace($thumbprint)) { $connect["CertThumbprint"] = $thumbprint }
    Write-AlwaysBlueLog -Message "Tenant $TenantId - signing in through Wrapp.Packager ($(if ($flow) { $flow } else { 'Interactive' }))"
    $null = Connect-WrappIntune @connect
    return $true
}
