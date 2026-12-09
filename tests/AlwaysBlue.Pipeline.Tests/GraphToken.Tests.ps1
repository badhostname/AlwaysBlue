BeforeAll {
    . (Join-Path $PSScriptRoot "Fixture.ps1")
    $script:tenant = "11111111-1111-1111-1111-111111111111"
    $script:clientId = "22222222-2222-2222-2222-222222222222"
    $script:endpoint = "https://login.microsoftonline.com/$($script:tenant)/oauth2/v2.0/token"

    function ConvertFrom-Base64Url ([string] $Value) {
        $s = $Value.Replace("-", "+").Replace("_", "/")
        switch ($s.Length % 4) { 2 { $s += "==" } 3 { $s += "=" } }
        [System.Convert]::FromBase64String($s)
    }
    function ConvertFrom-Base64UrlText ([string] $Value) { [System.Text.Encoding]::UTF8.GetString((ConvertFrom-Base64Url $Value)) }
}

Describe "Get-AlwaysBlueGraphToken" {
    AfterEach {
        Remove-Variable -Name "AbTestRequest" -Scope Global -ErrorAction SilentlyContinue
        Remove-Item -Path "env:IDENTITY_ENDPOINT", "env:IDENTITY_HEADER" -ErrorAction SilentlyContinue
    }

    It "ClientSecret: posts client credentials to the tenant's v2.0 token endpoint and returns the token, never the secret" {
        Mock Invoke-RestMethod -ModuleName "AlwaysBlue.Pipeline" {
            # A copy: the cmdlet clears its own body (the secret) as soon as the request is done.
            Set-Variable -Name "AbTestRequest" -Scope Global -Value @{ Uri = ([uri]$Uri).AbsoluteUri; Method = [string]$Method; Body = $Body.Clone(); ContentType = $ContentType }
            [PSCustomObject]@{ access_token = "tok-secret-flow"; expires_in = 3599; token_type = "Bearer" }
        }
        $t = Get-AlwaysBlueGraphToken -TenantId $script:tenant -AuthFlow ClientSecret -ClientId $script:clientId -ClientSecret (ConvertTo-SecureString "s3cret-value" -AsPlainText -Force) -InformationVariable info 6>$null
        $t.AccessToken | Should -Be "tok-secret-flow"
        $t.AuthFlow | Should -Be "ClientSecret"
        $t.TenantId | Should -Be $script:tenant
        $t.ClientId | Should -Be $script:clientId
        $t.Scopes | Should -Contain "https://graph.microsoft.com/.default"
        $t.ExpiresOn | Should -BeOfType [System.DateTime]
        $t.ExpiresOn.Kind | Should -Be ([System.DateTimeKind]::Utc)
        ($t.ExpiresOn - [System.DateTime]::UtcNow).TotalMinutes | Should -BeGreaterThan 55
        $r = Get-Variable -Name "AbTestRequest" -Scope Global -ValueOnly
        $r.Uri | Should -Be $script:endpoint
        $r.Method | Should -Be "Post"
        $r.ContentType | Should -Be "application/x-www-form-urlencoded"
        $r.Body.grant_type | Should -Be "client_credentials"
        $r.Body.client_id | Should -Be $script:clientId
        $r.Body.scope | Should -Be "https://graph.microsoft.com/.default"
        $r.Body.client_secret | Should -Be "s3cret-value"   # what the endpoint received; the cmdlet clears its own copy
        ($t | ConvertTo-Json -Depth 5) | Should -Not -Match "s3cret"
        ($info -join "`n") | Should -Not -Match "s3cret"
        ($info -join "`n") | Should -Match "token acquired for tenant $($script:tenant) via ClientSecret"
    }

    It "ClientSecret: a refused request is AB9006 with the endpoint's answer and without the secret" {
        Mock Invoke-RestMethod -ModuleName "AlwaysBlue.Pipeline" { throw [System.Net.WebException]::new("The remote server returned an error: (401) Unauthorized.") }
        $call = { Get-AlwaysBlueGraphToken -TenantId $script:tenant -AuthFlow ClientSecret -ClientId $script:clientId -ClientSecret (ConvertTo-SecureString "s3cret-value" -AsPlainText -Force) }
        $call | Should -Throw -ErrorId "AB9006*"
        try { & $call } catch { $_.Exception.Message | Should -Match "401"; $_.Exception.Message | Should -Match "login.microsoftonline.com"; $_.Exception.Message | Should -Not -Match "s3cret" }
        { Get-AlwaysBlueGraphToken -TenantId $script:tenant -AuthFlow ClientSecret -ClientId $script:clientId } | Should -Throw -ErrorId "AB9003*"
        { Get-AlwaysBlueGraphToken -TenantId $script:tenant -AuthFlow ClientSecret -ClientSecret (ConvertTo-SecureString "x" -AsPlainText -Force) } | Should -Throw -ErrorId "AB9001*"
    }

    It "ClientCert: presents an RS256 JWT (x5t header, aud/iss/sub/exp claims) that the certificate's public key verifies" {
        $request = [System.Security.Cryptography.X509Certificates.CertificateRequest]::new("CN=AlwaysBlue test", [System.Security.Cryptography.RSA]::Create(2048), [System.Security.Cryptography.HashAlgorithmName]::SHA256, [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
        $cert = $request.CreateSelfSigned([System.DateTimeOffset]::UtcNow.AddMinutes(-5), [System.DateTimeOffset]::UtcNow.AddHours(1))
        Mock Invoke-RestMethod -ModuleName "AlwaysBlue.Pipeline" {
            Set-Variable -Name "AbTestRequest" -Scope Global -Value @{ Uri = ([uri]$Uri).AbsoluteUri; Body = $Body.Clone() }
            [PSCustomObject]@{ access_token = "tok-cert-flow"; expires_in = 3599; token_type = "Bearer" }
        }
        $t = Get-AlwaysBlueGraphToken -TenantId $script:tenant -AuthFlow ClientCert -ClientId $script:clientId -Certificate $cert 6>$null
        $t.AccessToken | Should -Be "tok-cert-flow"
        $r = Get-Variable -Name "AbTestRequest" -Scope Global -ValueOnly
        $r.Uri | Should -Be $script:endpoint
        $r.Body.grant_type | Should -Be "client_credentials"
        $r.Body.client_assertion_type | Should -Be "urn:ietf:params:oauth:client-assertion-type:jwt-bearer"
        $r.Body.Keys | Should -Not -Contain "client_secret"

        $parts = $r.Body.client_assertion.Split(".")
        $parts.Count | Should -Be 3
        $header = ConvertFrom-Base64UrlText $parts[0] | ConvertFrom-Json
        $header.alg | Should -Be "RS256"
        $header.typ | Should -Be "JWT"
        $header.x5t | Should -Be ([System.Convert]::ToBase64String($cert.GetCertHash()).TrimEnd("=").Replace("+", "-").Replace("/", "_"))
        $claims = ConvertFrom-Base64UrlText $parts[1] | ConvertFrom-Json
        $claims.aud | Should -Be $script:endpoint
        $claims.iss | Should -Be $script:clientId
        $claims.sub | Should -Be $script:clientId
        $claims.jti | Should -Not -BeNullOrEmpty
        $now = [System.DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
        $claims.nbf | Should -BeLessOrEqual $now
        $claims.exp | Should -BeGreaterThan $now
        ($claims.exp - $claims.nbf) | Should -BeLessOrEqual 660

        $public = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPublicKey($cert)
        $signed = [System.Text.Encoding]::UTF8.GetBytes("$($parts[0]).$($parts[1])")
        $public.VerifyData($signed, (ConvertFrom-Base64Url $parts[2]), [System.Security.Cryptography.HashAlgorithmName]::SHA256, [System.Security.Cryptography.RSASignaturePadding]::Pkcs1) | Should -BeTrue
    }

    It "ClientCert: a thumbprint that is in neither store is AB9006" {
        { Get-AlwaysBlueGraphToken -TenantId $script:tenant -AuthFlow ClientCert -ClientId $script:clientId -CertThumbprint ("A" * 40) } | Should -Throw -ErrorId "AB9006*"
        { Get-AlwaysBlueGraphToken -TenantId $script:tenant -AuthFlow ClientCert -ClientId $script:clientId } | Should -Throw -ErrorId "AB9001*"
    }

    It "ManagedIdentity: IMDS with the Metadata header by default, the IDENTITY_ENDPOINT pair when set" {
        Mock Invoke-RestMethod -ModuleName "AlwaysBlue.Pipeline" {
            Set-Variable -Name "AbTestRequest" -Scope Global -Value @{ Uri = ([uri]$Uri).AbsoluteUri; Method = [string]$Method; Headers = $Headers; Body = $Body }
            [PSCustomObject]@{ access_token = "tok-mi"; expires_on = "1800000000"; client_id = "33333333-3333-3333-3333-333333333333"; resource = "https://graph.microsoft.com" }
        }
        $t = Get-AlwaysBlueGraphToken -TenantId $script:tenant -AuthFlow ManagedIdentity 6>$null
        $t.AccessToken | Should -Be "tok-mi"
        $t.ClientId | Should -Be "33333333-3333-3333-3333-333333333333"
        $t.ExpiresOn | Should -Be ([System.DateTimeOffset]::FromUnixTimeSeconds(1800000000).UtcDateTime)
        $r = Get-Variable -Name "AbTestRequest" -Scope Global -ValueOnly
        $r.Method | Should -Be "Get"
        $r.Uri | Should -Match "^http://169\.254\.169\.254/metadata/identity/oauth2/token\?api-version=2018-02-01&resource=https%3A%2F%2Fgraph\.microsoft\.com$"
        $r.Headers["Metadata"] | Should -Be "true"
        $r.Body | Should -BeNullOrEmpty

        $env:IDENTITY_ENDPOINT = "http://127.0.0.1:40342/metadata/identity/oauth2/token"
        $env:IDENTITY_HEADER = "hdr-123"
        $t2 = Get-AlwaysBlueGraphToken -TenantId $script:tenant -AuthFlow ManagedIdentity -ClientId "44444444-4444-4444-4444-444444444444" 6>$null
        $t2.AccessToken | Should -Be "tok-mi"
        $r = Get-Variable -Name "AbTestRequest" -Scope Global -ValueOnly
        $r.Uri | Should -Match "^http://127\.0\.0\.1:40342/metadata/identity/oauth2/token\?api-version=2019-08-01&resource=https%3A%2F%2Fgraph\.microsoft\.com&client_id=44444444-4444-4444-4444-444444444444$"
        $r.Headers["X-IDENTITY-HEADER"] | Should -Be "hdr-123"
    }
}

Describe "Wrapp token contract" {
    AfterEach { InModuleScope "AlwaysBlue.Pipeline" { Clear-AlwaysBlueWrappToken -TenantIds "t1" } }

    It "builds the WrappTokenMap entry Use-WrappTenantToken expects and promotes it the way it does" {
        InModuleScope "AlwaysBlue.Pipeline" {
            $expires = [System.DateTime]::UtcNow.AddMinutes(50)
            $token = [PSCustomObject]@{ AccessToken = "tok"; ExpiresOn = $expires; Scopes = @("https://graph.microsoft.com/.default"); ClientId = "cid" }
            $entry = ConvertTo-AlwaysBlueWrappTokenEntry -Token $token
            @($entry.Keys | Sort-Object) | Should -Be @("AccessToken", "ClientId", "ExpiresOnUtc", "RefreshHandle", "Scopes")
            $entry.AccessToken | Should -Be "tok"
            $entry.ExpiresOnUtc | Should -Be $expires
            $entry.RefreshHandle | Should -BeNullOrEmpty

            Set-AlwaysBlueWrappToken -TenantId "t1" -Token $token
            (Get-Variable -Scope Global -Name AccessTokenTenantID -ValueOnly) | Should -Be "t1"
            (Get-Variable -Scope Global -Name AuthenticationHeader -ValueOnly)["Authorization"] | Should -Be "Bearer tok"
            (Get-Variable -Scope Global -Name AuthenticationHeader -ValueOnly)["Content-Type"] | Should -Be "application/json"
            $at = Get-Variable -Scope Global -Name AccessToken -ValueOnly
            $at.access_token | Should -Be "tok"
            $at.ExpiresOn | Should -Be $expires
            $at.token_type | Should -Be "Bearer"
            $at.client_id | Should -Be "cid"

            Set-Variable -Scope Global -Name WrappTokenMap -Value @{ t1 = $entry; other = @{ AccessToken = "gui" } }
            Clear-AlwaysBlueWrappToken -TenantIds "t1"
            (Get-Variable -Scope Global -Name AccessToken -ValueOnly -ErrorAction SilentlyContinue) | Should -BeNullOrEmpty
            $map = Get-Variable -Scope Global -Name WrappTokenMap -ValueOnly
            $map.Contains("t1") | Should -BeFalse
            $map.Contains("other") | Should -BeTrue   # someone else's entry survives
            Remove-Variable -Scope Global -Name WrappTokenMap
        }
    }
}
