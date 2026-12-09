function Get-AlwaysBlueGraphToken {
    <#
        .SYNOPSIS
            Acquires a Microsoft Graph access token (https://graph.microsoft.com/.default) for an unattended flow, with nothing
            but Invoke-RestMethod and .NET: ClientSecret, ClientCert (RS256 client assertion) or ManagedIdentity. Windows
            PowerShell 5.1 and PowerShell 7.

        .DESCRIPTION
            Which flows AlwaysBlue runs itself, and why (the rest is Wrapp.Packager's):
            - ClientCert: Wrapp.Packager handles it natively from the bundle's IntuneTenant.<id>.CertThumbprint
              (Connect-WrappIntune looks the certificate up in CurrentUser\My and LocalMachine\My), so the publish stage leaves
              ClientCert to Wrapp. The flow is implemented here as well for Get-AlwaysBluePublishedApp / Undo-AlwaysBluePublish
              and for use from a console.
            - ClientSecret: Wrapp only accepts a client secret as plaintext in Config.json (Test-WrappConfig refuses an empty
              one), which AlwaysBlue never writes. The publish stage therefore resolves the "secret:<name>" reference, gets the
              token here and injects it through Wrapp's $Global:WrappTokenMap contract.
            - ManagedIdentity: Wrapp has no such flow. IMDS (http://169.254.169.254, api-version 2018-02-01) on an Azure VM, or
              the IDENTITY_ENDPOINT / IDENTITY_HEADER pair (api-version 2019-08-01) on Azure Arc, App Service and Functions;
              -ClientId selects a user-assigned identity.
            - Interactive and DeviceCode stay Wrapp's: not implemented here.

            The secret comes in as a SecureString, is unwrapped into the request body only for the call and the BSTR is
            zero-freed afterwards; it is never logged or returned. A refused request is AB9006 with Entra's error description.

        .OUTPUTS
            AccessToken, ExpiresOn (UTC DateTime), TenantId, AuthFlow, ClientId, Scopes, Resource.

        .EXAMPLE
            $t = Get-AlwaysBlueGraphToken -TenantId $tid -AuthFlow ClientSecret -ClientId $app -ClientSecret (Resolve-AlwaysBlueSecret -Reference 'secret:intune-prod')

        .EXAMPLE
            Get-AlwaysBlueGraphToken -TenantId $tid -AuthFlow ManagedIdentity
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $TenantId,

        [Parameter(Mandatory = $true)]
        [ValidateSet("ClientSecret", "ClientCert", "ManagedIdentity")]
        [System.String] $AuthFlow,

        [Parameter(Mandatory = $false)]
        [System.String] $ClientId,

        [Parameter(Mandatory = $false)]
        [System.Security.SecureString] $ClientSecret,

        [Parameter(Mandatory = $false)]
        [System.String] $CertThumbprint,

        [Parameter(Mandatory = $false)]
        [System.Security.Cryptography.X509Certificates.X509Certificate2] $Certificate,

        [Parameter(Mandatory = $false)]
        [System.String] $Resource = "https://graph.microsoft.com",

        [Parameter(Mandatory = $false)]
        [System.String] $Authority = "https://login.microsoftonline.com"
    )

    $resourceUri = $Resource.TrimEnd("/")
    $scope = "$resourceUri/.default"
    $tokenEndpoint = "$($Authority.TrimEnd('/'))/$TenantId/oauth2/v2.0/token"
    $response = $null
    $effectiveClientId = $ClientId

    switch ($AuthFlow) {
        "ClientSecret" {
            if ([System.String]::IsNullOrWhiteSpace($ClientId)) {
                $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9001" -Message "AuthFlow ClientSecret needs -ClientId (the app registration) for tenant $TenantId" -Category "InvalidArgument" -TargetObject $TenantId))
            }
            if ($null -eq $ClientSecret -or $ClientSecret.Length -eq 0) {
                $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9003" -Message "AuthFlow ClientSecret needs -ClientSecret as a SecureString (Resolve-AlwaysBlueSecret) for tenant $TenantId" -Category "InvalidArgument" -TargetObject $TenantId))
            }
            $bstr = [System.IntPtr]::Zero
            $body = $null
            try {
                $bstr = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($ClientSecret)
                $body = @{
                    client_id     = $ClientId
                    scope         = $scope
                    grant_type    = "client_credentials"
                    client_secret = [System.Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
                }
                $response = Invoke-AlwaysBlueTokenRequest -Uri $tokenEndpoint -Method "Post" -Body $body -TenantId $TenantId -AuthFlow $AuthFlow
            }
            finally {
                if ($bstr -ne [System.IntPtr]::Zero) { [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
                if ($null -ne $body) { $body["client_secret"] = $null; $body.Clear() }
            }
        }
        "ClientCert" {
            if ([System.String]::IsNullOrWhiteSpace($ClientId)) {
                $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9001" -Message "AuthFlow ClientCert needs -ClientId (the app registration) for tenant $TenantId" -Category "InvalidArgument" -TargetObject $TenantId))
            }
            $cert = $Certificate
            if ($null -eq $cert) {
                if ([System.String]::IsNullOrWhiteSpace($CertThumbprint)) {
                    $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9001" -Message "AuthFlow ClientCert needs -CertThumbprint or -Certificate for tenant $TenantId" -Category "InvalidArgument" -TargetObject $TenantId))
                }
                $wanted = $CertThumbprint.Trim()
                $cert = Get-ChildItem -Path @("Cert:\CurrentUser\My", "Cert:\LocalMachine\My") -ErrorAction "SilentlyContinue" | Where-Object { $_.Thumbprint -eq $wanted } | Select-Object -First 1
                if ($null -eq $cert) {
                    $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9006" -Message "certificate $wanted for tenant $TenantId was not found in CurrentUser\My or LocalMachine\My of this account" -Category "ObjectNotFound" -TargetObject $TenantId))
                }
            }
            if (-not $cert.HasPrivateKey) {
                $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9006" -Message "certificate $($cert.Thumbprint) for tenant $TenantId has no private key this account can use" -Category "PermissionDenied" -TargetObject $TenantId))
            }
            $assertion = New-AlwaysBlueClientAssertion -TenantId $TenantId -ClientId $ClientId -Certificate $cert -Audience $tokenEndpoint
            $body = @{
                client_id             = $ClientId
                scope                 = $scope
                grant_type            = "client_credentials"
                client_assertion_type = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer"
                client_assertion      = $assertion
            }
            $response = Invoke-AlwaysBlueTokenRequest -Uri $tokenEndpoint -Method "Post" -Body $body -TenantId $TenantId -AuthFlow $AuthFlow
        }
        "ManagedIdentity" {
            $endpoint = [System.Environment]::GetEnvironmentVariable("IDENTITY_ENDPOINT")
            $identityHeader = [System.Environment]::GetEnvironmentVariable("IDENTITY_HEADER")
            $encodedResource = [System.Uri]::EscapeDataString($resourceUri)
            if (-not [System.String]::IsNullOrWhiteSpace($endpoint) -and -not [System.String]::IsNullOrWhiteSpace($identityHeader)) {
                $uri = "$endpoint$(if ($endpoint.Contains('?')) { '&' } else { '?' })api-version=2019-08-01&resource=$encodedResource"
                $headers = @{ "X-IDENTITY-HEADER" = $identityHeader }
            }
            else {
                $uri = "http://169.254.169.254/metadata/identity/oauth2/token?api-version=2018-02-01&resource=$encodedResource"
                $headers = @{ "Metadata" = "true" }
            }
            if (-not [System.String]::IsNullOrWhiteSpace($ClientId)) { $uri += "&client_id=$([System.Uri]::EscapeDataString($ClientId))" }
            $response = Invoke-AlwaysBlueTokenRequest -Uri $uri -Method "Get" -Headers $headers -TenantId $TenantId -AuthFlow $AuthFlow
            if ($null -ne $response -and $null -ne $response.PSObject.Properties["client_id"] -and $response.client_id) { $effectiveClientId = [System.String]$response.client_id }
        }
    }

    if ($null -eq $response -or $null -eq $response.PSObject.Properties["access_token"] -or [System.String]::IsNullOrWhiteSpace([System.String]$response.access_token)) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9006" -Message "the token endpoint answered without an access_token for tenant $TenantId ($AuthFlow)" -Category "AuthenticationError" -TargetObject $TenantId))
    }
    $expiresOn = $null
    if ($null -ne $response.PSObject.Properties["expires_on"] -and $response.expires_on) {
        try { $expiresOn = [System.DateTimeOffset]::FromUnixTimeSeconds([System.Int64]$response.expires_on).UtcDateTime }
        catch { try { $expiresOn = [System.DateTime]::Parse([System.String]$response.expires_on, [System.Globalization.CultureInfo]::InvariantCulture).ToUniversalTime() } catch { $expiresOn = $null } }
    }
    if ($null -eq $expiresOn -and $null -ne $response.PSObject.Properties["expires_in"] -and $response.expires_in) {
        $expiresOn = [System.DateTime]::UtcNow.AddSeconds([System.Int32]$response.expires_in)
    }
    if ($null -eq $expiresOn) { $expiresOn = [System.DateTime]::UtcNow.AddMinutes(50) }
    $expiresOn = [System.DateTime]::SpecifyKind($expiresOn, [System.DateTimeKind]::Utc)

    Write-AlwaysBlueLog -Message ("Graph token acquired for tenant {0} via {1}{2}; expires {3:HH:mm} UTC" -f $TenantId, $AuthFlow, $(if ($effectiveClientId) { " (client $effectiveClientId)" } else { "" }), $expiresOn)
    [PSCustomObject]@{
        PSTypeName  = "AlwaysBlue.GraphToken"
        AccessToken = [System.String]$response.access_token
        ExpiresOn   = $expiresOn
        TenantId    = $TenantId
        AuthFlow    = $AuthFlow
        ClientId    = [System.String]$effectiveClientId
        Scopes      = [System.String[]]@($scope)
        Resource    = $resourceUri
    }
}
