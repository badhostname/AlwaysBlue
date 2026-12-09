function New-AlwaysBlueClientAssertion {
    <#
        .SYNOPSIS
            The signed JWT an app registration presents instead of a secret (OAuth 2.0 client credentials with a certificate):
            header alg RS256 / typ JWT / x5t (SHA-1 certificate hash), claims aud (the token endpoint), iss = sub = the client id,
            jti, nbf, iat, exp; signed with the certificate's RSA private key, SHA-256, PKCS#1 v1.5.
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $TenantId,

        [Parameter(Mandatory = $true)]
        [System.String] $ClientId,

        [Parameter(Mandatory = $true)]
        [System.Security.Cryptography.X509Certificates.X509Certificate2] $Certificate,

        [Parameter(Mandatory = $false)]
        [System.String] $Audience,

        [Parameter(Mandatory = $false)]
        [System.Int32] $LifetimeMinutes = 10
    )

    if ([System.String]::IsNullOrWhiteSpace($Audience)) { $Audience = "https://login.microsoftonline.com/$TenantId/oauth2/v2.0/token" }
    $now = [System.DateTimeOffset]::UtcNow
    $header = [ordered]@{
        alg = "RS256"
        typ = "JWT"
        x5t = ConvertTo-AlwaysBlueBase64Url -InputObject $Certificate.GetCertHash()
    }
    $claims = [ordered]@{
        aud = $Audience
        iss = $ClientId
        sub = $ClientId
        jti = [System.Guid]::NewGuid().ToString()
        nbf = $now.AddMinutes(-1).ToUnixTimeSeconds()
        iat = $now.ToUnixTimeSeconds()
        exp = $now.AddMinutes($LifetimeMinutes).ToUnixTimeSeconds()
    }
    $unsigned = "{0}.{1}" -f (ConvertTo-AlwaysBlueBase64Url -InputObject ($header | ConvertTo-Json -Compress)), (ConvertTo-AlwaysBlueBase64Url -InputObject ($claims | ConvertTo-Json -Compress))

    $rsa = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($Certificate)
    if ($null -eq $rsa) { throw "certificate $($Certificate.Thumbprint) has no usable RSA private key" }
    try {
        $signature = $rsa.SignData([System.Text.Encoding]::UTF8.GetBytes($unsigned), [System.Security.Cryptography.HashAlgorithmName]::SHA256, [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
    }
    finally {
        $rsa.Dispose()
    }
    "{0}.{1}" -f $unsigned, (ConvertTo-AlwaysBlueBase64Url -InputObject $signature)
}
