BeforeAll { . (Join-Path $PSScriptRoot "Fixture.ps1") }

Describe "Test-AlwaysBlueDownload" {
    BeforeEach {
        $script:root = New-TempRoot
        $script:file = Join-Path $script:root "setup.bin"
        [System.IO.File]::WriteAllText($script:file, "installer bytes", [System.Text.UTF8Encoding]::new($false))
        $script:hash = (Get-FileHash -Path $script:file -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    AfterEach { Remove-Item $script:root -Recurse -Force -ErrorAction SilentlyContinue }

    It "passes with a matching hash and reports it lowercase" {
        $r = Test-AlwaysBlueDownload -Path $script:file -ExpectedSha256 $script:hash.ToUpperInvariant() -Authenticode None
        $r.Status | Should -Be "Succeeded"
        $r.Sha256 | Should -Be $script:hash
        $r.Size | Should -Be 15
    }
    It "quarantines and throws AB3002 on a hash mismatch" {
        $q = Join-Path $script:root "quarantine"
        { Test-AlwaysBlueDownload -Path $script:file -ExpectedSha256 ("0" * 64) -Authenticode None -QuarantinePath $q } | Should -Throw -ErrorId "AB3002*"
        Test-Path $script:file | Should -BeFalse
        Test-Path (Join-Path $q "setup.bin") | Should -BeTrue
    }
    It "requires a hash under the Required policy (AB3007)" {
        { Test-AlwaysBlueDownload -Path $script:file -Sha256Policy Required -Authenticode None } | Should -Throw -ErrorId "AB3007*"
    }
    It "compares against the pinned hash" {
        (Test-AlwaysBlueDownload -Path $script:file -Sha256Policy Pinned -KnownSha256 $script:hash -Authenticode None).Status | Should -Be "Succeeded"
        { Test-AlwaysBlueDownload -Path $script:file -Sha256Policy Pinned -KnownSha256 ("1" * 64) -Authenticode None } | Should -Throw -ErrorId "AB3002*"
    }
    It "refuses a file that differs from the hash recorded for the version, whatever the provider says (AB3002)" {
        (Test-AlwaysBlueDownload -Path $script:file -RecordedSha256 $script:hash -Authenticode None).Status | Should -Be "Succeeded"
        { Test-AlwaysBlueDownload -Path $script:file -ExpectedSha256 $script:hash -RecordedSha256 ("2" * 64) -ExpectedVersion "1.0" -Authenticode None } | Should -Throw -ErrorId "AB3002*"
        try { Test-AlwaysBlueDownload -Path $script:file -RecordedSha256 ("2" * 64) -ExpectedVersion "1.0" -Authenticode None }
        catch { $_.Exception.Message | Should -BeLike "*recorded when version 1.0 was first verified*" }
    }
    It "does not compare the provider's hash under Ignore, but the recorded one still counts" {
        (Test-AlwaysBlueDownload -Path $script:file -Sha256Policy Ignore -ExpectedSha256 ("3" * 64) -Authenticode None 3>$null).Status | Should -Be "Succeeded"
        { Test-AlwaysBlueDownload -Path $script:file -Sha256Policy Ignore -RecordedSha256 ("3" * 64) -Authenticode None } | Should -Throw -ErrorId "AB3002*"
    }
    It "lets the policy warn about or ignore an MSI whose ProductVersion the vendor never keeps in step (Chrome)" {
        $msi = Join-Path $script:root "chrome.msi"
        [System.IO.File]::WriteAllText($msi, "not really an msi", [System.Text.UTF8Encoding]::new($false))
        InModuleScope AlwaysBlue.Pipeline -Parameters @{ Msi = $msi } {
            param($Msi)
            Mock Get-AlwaysBlueMsiProperty { @{ ProductCode = "{GUID}"; ProductVersion = "70.6.2.0" } }
            { Test-AlwaysBlueDownload -Path $Msi -ExpectedVersion "141.0.7390.66" -Authenticode None } | Should -Throw -ErrorId "AB3005*"
            $warn = Test-AlwaysBlueDownload -Path $Msi -ExpectedVersion "141.0.7390.66" -Authenticode None -InstallerVersion Warn -WarningVariable w 3>$null
            $warn.Status | Should -Be "Succeeded"
            $warn.ProductCode | Should -Be "{GUID}"
            $warn.InstallerVersion | Should -Be "70.6.2.0"
            ($w -join " ") | Should -Match "does not match the discovered version"
            $ignore = Test-AlwaysBlueDownload -Path $Msi -ExpectedVersion "141.0.7390.66" -Authenticode None -InstallerVersion Ignore -WarningVariable w2 3>$null
            $ignore.Status | Should -Be "Succeeded"
            $ignore.ProductCode | Should -Be "{GUID}"
            @($w2).Count | Should -Be 0
        }
    }
    It "compares only the parts both versions have, so a missing trailing part is no difference" {
        $msi = Join-Path $script:root "app.msi"
        [System.IO.File]::WriteAllText($msi, "not really an msi", [System.Text.UTF8Encoding]::new($false))
        InModuleScope AlwaysBlue.Pipeline -Parameters @{ Msi = $msi } {
            param($Msi)
            Mock Get-AlwaysBlueMsiProperty { @{ ProductCode = "{GUID}"; ProductVersion = "141.0.7390" } }
            (Test-AlwaysBlueDownload -Path $Msi -ExpectedVersion "141.0.7390.66" -Authenticode None -InstallerVersion Required).Status | Should -Be "Succeeded"
            (Test-AlwaysBlueDownload -Path $Msi -ExpectedVersion "141.0" -Authenticode None -InstallerVersion Required).Status | Should -Be "Succeeded"
        }
    }
    It "checks an .exe's version resource too: only reported by Default, enforced by Required, silent under Ignore" {
        # notepad.exe carries this Windows build's version; 1.2.3 is not it.
        $exe = "$env:SystemRoot\System32\notepad.exe"
        $own = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
        $ownVersion = "$($own.FileMajorPart).$($own.FileMinorPart).$($own.FileBuildPart)"
        (Test-AlwaysBlueDownload -Path $exe -ExpectedVersion $ownVersion -Authenticode None -InstallerVersion Required).Status | Should -Be "Succeeded"

        $default = Test-AlwaysBlueDownload -Path $exe -ExpectedVersion "1.2.3" -Authenticode None -WarningVariable w 3>$null
        $default.Status | Should -Be "Succeeded"
        $default.InstallerVersion | Should -Not -BeNullOrEmpty
        $default.InstallerVersionFrom | Should -BeLike "file *Version"
        ($w -join " ") | Should -Match "notepad.exe carries version .* which does not match the discovered version 1.2.3"

        { Test-AlwaysBlueDownload -Path $exe -ExpectedVersion "1.2.3" -Authenticode None -InstallerVersion Required } | Should -Throw -ErrorId "AB3005*"
        (Test-AlwaysBlueDownload -Path $exe -ExpectedVersion "1.2.3" -Authenticode None -InstallerVersion Warn 3>$null).Status | Should -Be "Succeeded"
        $ignore = Test-AlwaysBlueDownload -Path $exe -ExpectedVersion "1.2.3" -Authenticode None -InstallerVersion Ignore -WarningVariable w2 3>$null
        $ignore.Status | Should -Be "Succeeded"
        @($w2).Count | Should -Be 0
    }
    It "reads an .msix package's version, and finds none in an .msp or a file without a version resource" {
        Add-Type -AssemblyName "System.IO.Compression.FileSystem"
        $staged = Join-Path $script:root "pkg"
        New-Item -ItemType Directory -Path $staged | Out-Null
        [System.IO.File]::WriteAllText((Join-Path $staged "AppxManifest.xml"), '<?xml version="1.0"?><Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"><Identity Name="Contoso.App" Publisher="CN=Contoso" Version="2.4.1.0"/></Package>')
        $msix = Join-Path $script:root "app.msix"
        [System.IO.Compression.ZipFile]::CreateFromDirectory($staged, $msix)
        { Test-AlwaysBlueDownload -Path $msix -ExpectedVersion "2.5.0" -Authenticode None -InstallerVersion Required } | Should -Throw -ErrorId "AB3005*"
        $r = Test-AlwaysBlueDownload -Path $msix -ExpectedVersion "2.4.1" -Authenticode None -InstallerVersion Required
        $r.InstallerVersion | Should -Be "2.4.1.0"
        $r.InstallerVersionFrom | Should -Be "package Identity version"

        foreach ($name in @("patch.msp", "noversion.exe")) {
            $f = Join-Path $script:root $name
            [System.IO.File]::WriteAllText($f, "MZ not really", [System.Text.UTF8Encoding]::new($false))
            $none = Test-AlwaysBlueDownload -Path $f -ExpectedVersion "9.9" -Authenticode None -InstallerVersion Required
            $none.Status | Should -Be "Succeeded"
            $none.InstallerVersion | Should -BeNullOrEmpty
        }
    }
    It "reads vendor version strings as dotted numbers and skips all-zero ones" {
        InModuleScope AlwaysBlue.Pipeline {
            $msi = Join-Path $TestDrive "x.msi"
            Set-Content -LiteralPath $msi -Value "x"
            foreach ($case in @(@("1, 2, 3, 4", "1.2.3.4"), @("8.7.4 (64-bit)", "8.7.4"), @("v2.1", "2.1"))) {
                $v = @(Get-AlwaysBlueInstallerVersion -Path $msi -MsiProperties @{ ProductVersion = $case[0] })
                $v[0].Version | Should -Be $case[1]
            }
            @(Get-AlwaysBlueInstallerVersion -Path $msi -MsiProperties @{ ProductVersion = "0.0.0.0" }).Count | Should -Be 0
        }
    }
    It "fails on a size mismatch (AB3001)" {
        { Test-AlwaysBlueDownload -Path $script:file -ExpectedSize 999 -Authenticode None } | Should -Throw -ErrorId "AB3001*"
    }
    It "verifies a Microsoft-signed file and its signer" {
        $r = Test-AlwaysBlueDownload -Path "$env:SystemRoot\System32\notepad.exe" -Authenticode Required -SignerSubjects "~Microsoft"
        $r.SignatureStatus | Should -Be "Valid"
        $r.Signer | Should -Match "Microsoft"
        $r.SignerThumbprint | Should -Not -BeNullOrEmpty
    }
    It "rejects a signer that is not accepted (AB3004) and only warns under Preferred" {
        { Test-AlwaysBlueDownload -Path "$env:SystemRoot\System32\notepad.exe" -Authenticode Required -SignerSubjects "CN=Someone Else" } | Should -Throw -ErrorId "AB3004*"
        (Test-AlwaysBlueDownload -Path "$env:SystemRoot\System32\notepad.exe" -Authenticode Preferred -SignerSubjects "CN=Someone Else" 3>$null).Status | Should -Be "Succeeded"
    }
    It "says so when Required cannot be checked on an archive, instead of passing silently" {
        $zip = Join-Path $script:root "bundle.zip"
        [System.IO.File]::WriteAllText($zip, "PK not really", [System.Text.UTF8Encoding]::new($false))
        $r = Test-AlwaysBlueDownload -Path $zip -Authenticode Required -WarningVariable warned 3>$null
        $r.Status | Should -Be "Succeeded"
        $r.SignatureStatus | Should -Be "NotSignable"
        ($warned -join " ") | Should -Match "carry no signature"
    }
    It "fails an unsigned exe under Required (AB3003)" {
        $exe = Join-Path $script:root "unsigned.exe"
        [System.IO.File]::WriteAllText($exe, "MZ not really", [System.Text.UTF8Encoding]::new($false))
        { Test-AlwaysBlueDownload -Path $exe -Authenticode Required } | Should -Throw -ErrorId "AB3003*"
    }
}

Describe "Download records (the file describes itself)" {
    BeforeEach {
        $script:root = New-TempRoot
        $script:file = Join-Path $script:root "7z2501-x64.msi"
        [System.IO.File]::WriteAllText($script:file, "installer bytes", [System.Text.UTF8Encoding]::new($false))
        $script:hash = (Get-FileHash -Path $script:file -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    AfterEach { Remove-Item $script:root -Recurse -Force -ErrorAction SilentlyContinue }

    It "writes the record beside the file and reads it back as matching" {
        $path = Write-AlwaysBlueDownloadRecord -Path $script:file -App "7zip" -AlwaysBlueId "a967430e-dc60-4c28-9122-8d40fcc55a1c" -Version "25.01" -DotVersion "25.01" `
            -Source "WinGet" -SourceApp "7zip.7zip" -Uri "https://www.7-zip.org/a/7z2501-x64.msi" -Sha256 $script:hash.ToUpperInvariant() -Size 15 `
            -Signer "CN=Igor Pavlov" -SignerThumbprint "ABC" -ProductCode "{23170F69-40C1-2702-2501-000001000000}" -RunId "20261102-140000-abc123"
        $path | Should -Be "$($script:file).alwaysblue.json"
        $raw = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
        $raw.Sha256 | Should -Be $script:hash
        $raw.Filename | Should -Be "7z2501-x64.msi"
        # The file's text, not the parsed value: PowerShell 7's ConvertFrom-Json turns the string into a DateTime.
        Get-Content -LiteralPath $path -Raw | Should -Match '"VerifiedUtc":\s*"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z"'
        $raw.PSObject.Properties["Host"].Value | Should -Be $env:COMPUTERNAME

        $r = Read-AlwaysBlueDownloadRecord -Path $script:file
        $r.Matches | Should -BeTrue
        $r.App | Should -Be "7zip"
        $r.Version | Should -Be "25.01"
        $r.FilePath | Should -Be $script:file
        (Read-AlwaysBlueDownloadRecord -Path $path).Matches | Should -BeTrue
    }
    It "says the file no longer matches once it changes, and holds no secret-looking field" {
        Write-AlwaysBlueDownloadRecord -Path $script:file -App "7zip" -Version "25.01" -Sha256 $script:hash -Size 15 | Out-Null
        [System.IO.File]::WriteAllText($script:file, "other bytes", [System.Text.UTF8Encoding]::new($false))
        (Read-AlwaysBlueDownloadRecord -Path $script:file).Matches | Should -BeFalse
        Remove-Item $script:file
        (Read-AlwaysBlueDownloadRecord -Path $script:file).Matches | Should -BeFalse
        @((Read-AlwaysBlueDownloadRecord -Path $script:file).PSObject.Properties.Name) | Should -Not -Contain "Secret"
    }
    It "returns nothing for a file without a record, or a record that does not parse" {
        Read-AlwaysBlueDownloadRecord -Path $script:file | Should -BeNullOrEmpty
        [System.IO.File]::WriteAllText("$($script:file).alwaysblue.json", "{ nope", [System.Text.UTF8Encoding]::new($false))
        Read-AlwaysBlueDownloadRecord -Path $script:file 3>$null | Should -BeNullOrEmpty
    }
}
