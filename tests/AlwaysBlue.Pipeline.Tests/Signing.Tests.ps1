BeforeAll {
    . (Join-Path $PSScriptRoot "Fixture.ps1")
    # A throw-away self-signed code-signing certificate in CurrentUser\My, removed afterwards. Its chain is not trusted here, so a
    # signature's status is never "Valid"; what matters is that the file carries a signature block by this certificate.
    $script:cert = $null
    try {
        $script:cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject "CN=AlwaysBlue Pester (delete me)" -CertStoreLocation "Cert:\CurrentUser\My" -NotAfter ([datetime]::Now.AddDays(1)) -KeyExportPolicy NonExportable -ErrorAction Stop
    }
    catch { $script:cert = $null }
}

AfterAll {
    if ($null -ne $script:cert) { Remove-Item -LiteralPath "Cert:\CurrentUser\My\$($script:cert.Thumbprint)" -Force -ErrorAction SilentlyContinue }
}

Describe "Set-AlwaysBlueScriptSignature" {
    BeforeEach { $script:root = New-TempRoot }
    AfterEach { Remove-Item $script:root -Recurse -Force -ErrorAction SilentlyContinue }

    It "fails with AB9005 when no store has the certificate" {
        $bundle = New-FixtureBundle -Root (Join-Path $script:root "b")
        { Set-AlwaysBlueScriptSignature -Bundle $bundle -Thumbprint ("0" * 40) } | Should -Throw -ErrorId "AB9005*" -ExpectedMessage "*not found*"
        { Set-AlwaysBlueScriptSignature -Bundle $bundle -Thumbprint "not-a-thumbprint" } | Should -Throw
    }

    Context "with a self-signed code-signing certificate" {
        # The certificate is made in BeforeAll (run time), so the skip has to be decided here, not at discovery.
        BeforeEach { if ($null -eq $script:cert) { Set-ItResult -Skipped -Because "New-SelfSignedCertificate could not create a code-signing certificate in CurrentUser\My" } }

        It "signs Script\*.ps1 and a PSADT bundle's Invoke-AppDeployToolkit.ps1 (SHA256) and reports every file" {
            $bundle = New-FixtureBundle -Root (Join-Path $script:root "b")
            [System.IO.File]::WriteAllText((Join-Path $bundle "Invoke-AppDeployToolkit.ps1"), "Write-Host 'psadt'`r`n", [System.Text.UTF8Encoding]::new($false))
            $r = Set-AlwaysBlueScriptSignature -Bundle $bundle -Thumbprint $script:cert.Thumbprint 6>$null
            $r.Status | Should -Be "Succeeded"
            $r.Signed | Should -Be @("Script\DetectScript.ps1", "Script\InstallScript.ps1", "Invoke-AppDeployToolkit.ps1")
            @($r.Failed).Count | Should -Be 0
            $r.Store | Should -Be "CurrentUser\My"
            $r.Thumbprint | Should -Be $script:cert.Thumbprint
            foreach ($f in $r.Signed) {
                $text = Get-Content (Join-Path $bundle $f) -Raw
                $text | Should -Match "# SIG # Begin signature block"
                $text | Should -Match "# SIG # End signature block"
                $sig = Get-AuthenticodeSignature -FilePath (Join-Path $bundle $f)
                $sig.SignerCertificate.Thumbprint | Should -Be $script:cert.Thumbprint
                $sig.Status | Should -Not -Be "NotSigned"
                $sig.Status | Should -Not -Be "HashMismatch"
            }
            # Config.json and the marker are not scripts and stay untouched.
            (Get-Content (Join-Path $bundle "Script\Config.json") -Raw) | Should -Not -Match "SIG #"
            # The placeholder scan still works on a signed script (the block holds no {{name}}).
            (Test-AlwaysBlueBundle -Path $bundle).AllPlaceholders | Should -Contain "MSIFile"
        }

        It "Invoke-AlwaysBluePrepare signs as its last step, after the marker, and records it" {
            $template = New-FixtureBundle -Root (Join-Path $script:root "template")
            $installer = Join-Path $script:root "7z2501-x64.msi"
            [System.IO.File]::WriteAllText($installer, "new installer bytes", [System.Text.UTF8Encoding]::new($false))
            $packaging = '{ "InstallArgs": "/qn", "Prepare": { "PlaceInstaller": true, "Steps": [] } }' | ConvertFrom-Json
            $dest = Join-Path $script:root "25_01"
            $r = Invoke-AlwaysBluePrepare -Packaging $packaging -Installer $installer -DotVersion "25.01" -Source $template -Destination $dest -Name "7-Zip" -Company "Igor Pavlov" -StagingPath (Join-Path $script:root "staging") -SigningThumbprint $script:cert.Thumbprint 6>$null 3>$null
            $r.Status | Should -Be "Succeeded"
            $r.Signed | Should -Contain "Script\InstallScript.ps1"
            $script = Get-Content (Join-Path $dest "Script\InstallScript.ps1") -Raw
            $script | Should -Match "7z2501-x64\.msi"                    # filled first ...
            $script | Should -Match "# SIG # Begin signature block"       # ... then signed
            (Get-AuthenticodeSignature -FilePath (Join-Path $dest "Script\InstallScript.ps1")).SignerCertificate.Thumbprint | Should -Be $script:cert.Thumbprint
            Join-Path $dest "Script\AlwaysBlue.json" | Should -Exist
        }

        It "Invoke-AlwaysBluePrepare fails with AB9005 when the certificate is missing" {
            $template = New-FixtureBundle -Root (Join-Path $script:root "template")
            $installer = Join-Path $script:root "7z2501-x64.msi"
            [System.IO.File]::WriteAllText($installer, "new installer bytes", [System.Text.UTF8Encoding]::new($false))
            $packaging = '{ "Prepare": { "PlaceInstaller": true, "Steps": [] } }' | ConvertFrom-Json
            { Invoke-AlwaysBluePrepare -Packaging $packaging -Installer $installer -DotVersion "25.01" -Source $template -Destination (Join-Path $script:root "25_01") -Name "7-Zip" -Company "Igor Pavlov" -StagingPath (Join-Path $script:root "staging") -SigningThumbprint ("A" * 40) 6>$null 3>$null } |
                Should -Throw -ErrorId "AB9005*"
        }
    }
}
