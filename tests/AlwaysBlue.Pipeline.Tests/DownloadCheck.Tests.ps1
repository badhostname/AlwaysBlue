BeforeAll { . (Join-Path $PSScriptRoot "Fixture.ps1") }

Describe "Test-AlwaysBlueDownloadCheck (a policy's own checks on a download)" {
    BeforeEach {
        $script:root = New-TempRoot
        $script:staging = Join-Path $script:root "staging"
        $utf8 = [System.Text.UTF8Encoding]::new($false)
        # A bundle like Chrome Enterprise's: a zip with the installer and a VERSION file inside.
        $src = Join-Path $script:root "src"
        New-Item -ItemType Directory -Path (Join-Path $src "Installers") -Force | Out-Null
        [System.IO.File]::WriteAllText((Join-Path $src "VERSION.file"), "MAJOR=141`r`nMINOR=0`r`nBUILD=7390`r`nPATCH=66`r`nVersion: 141.0.7390.66`r`n", $utf8)
        Copy-Item "$env:SystemRoot\System32\notepad.exe" (Join-Path $src "Installers\setup.exe")
        [System.IO.File]::WriteAllText((Join-Path $src "Installers\inner.bin"), "inner bytes", $utf8)
        $script:zip = Join-Path $script:root "GoogleChromeEnterpriseBundle64.zip"
        Compress-Archive -Path (Join-Path $src "*") -DestinationPath $script:zip
        $script:innerHash = (Get-FileHash (Join-Path $src "Installers\inner.bin") -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    AfterEach { Remove-Item $script:root -Recurse -Force -ErrorAction SilentlyContinue }

    It "reads the version written inside the archive and passes when it is the discovered one" {
        $r = Test-AlwaysBlueDownloadCheck -Path $script:zip -Version "141.0.7390.66" -StagingPath $script:staging -Checks @(
            @{ Do = "TextVersion"; Archive = "*.zip"; In = "VERSION.file"; Pattern = 'Version: (\d+(\.\d+){3})' })
        $r.Status | Should -Be "Succeeded"
        $r.AdoptedVersion | Should -BeNullOrEmpty
        $r.Findings[0].Found | Should -Be "141.0.7390.66"
        $r.Findings[0].Outcome | Should -Be "Passed"
        # Extracted once per archive, into the staging folder.
        @(Get-ChildItem $script:staging -Directory -Filter "check-*").Count | Should -Be 1
    }
    It "fails, warns or adopts when the version inside differs, as OnMismatch says" {
        $check = @{ Do = "TextVersion"; Archive = "*.zip"; In = "VERSION.file" }
        $q = Join-Path $script:root "quarantine"
        { Test-AlwaysBlueDownloadCheck -Path $script:zip -Version "140.0.0.1" -StagingPath $script:staging -QuarantinePath $q -Checks @($check) } | Should -Throw -ErrorId "AB3008*"
        Test-Path $script:zip | Should -BeFalse
        Test-Path (Join-Path $q "GoogleChromeEnterpriseBundle64.zip") | Should -BeTrue
        Move-Item (Join-Path $q "GoogleChromeEnterpriseBundle64.zip") $script:zip

        $warn = Test-AlwaysBlueDownloadCheck -Path $script:zip -Version "140.0.0.1" -StagingPath $script:staging -Checks @($check + @{ OnMismatch = "Warn" }) -WarningVariable w 3>$null
        $warn.Findings[0].Outcome | Should -Be "Warned"
        $warn.AdoptedVersion | Should -BeNullOrEmpty
        ($w -join " ") | Should -Match "found version 141.0.7390.66"

        $adopt = Test-AlwaysBlueDownloadCheck -Path $script:zip -Version "2026-10-31" -Scheme Date -StagingPath $script:staging -Checks @($check + @{ OnMismatch = "Adopt" })
        $adopt.AdoptedVersion | Should -Be "141.0.7390.66"
        $adopt.Findings[0].Outcome | Should -Be "Adopted"
        $adopt.Detail | Should -BeLike "*141.0.7390.66 adopted"
    }
    It "reads a file's version resource, an inner file's hash and its signature, and a script's answer" {
        $r = Test-AlwaysBlueDownloadCheck -Path $script:zip -Version "0" -StagingPath $script:staging -Checks @(
            @{ Do = "FileVersion"; Archive = "*.zip"; In = "Installers/*.exe"; Property = "FileVersion"; OnMismatch = "Warn" }
            @{ Do = "Hash"; Archive = "*.zip"; In = "Installers/inner.bin"; Value = $script:innerHash.ToUpperInvariant() }
            @{ Do = "Signature"; Archive = "*.zip"; In = "Installers/setup.exe"; SignerSubjects = @("~Microsoft") }
            @{ Do = "Script"; Inline = 'if (-not (Test-Path $AlwaysBlue.Path)) { throw "no file" }; @{ Version = "9.9" }'; OnMismatch = "Adopt" }
        ) 3>$null
        $r.Findings.Count | Should -Be 4
        $r.Findings[0].Found | Should -Match '^\d+\.\d+'
        $r.Findings[1].Outcome | Should -Be "Passed"
        $r.Findings[2].Outcome | Should -Be "Passed"
        $r.AdoptedVersion | Should -Be "9.9"
    }
    It "fails a wrong inner hash, a wrong signer, a throwing script, and two checks that adopt different versions" {
        { Test-AlwaysBlueDownloadCheck -Path $script:zip -StagingPath $script:staging -Checks @(@{ Do = "Hash"; Archive = "*.zip"; In = "Installers/inner.bin"; Value = ("0" * 64) }) } | Should -Throw -ErrorId "AB3008*"
        { Test-AlwaysBlueDownloadCheck -Path $script:zip -StagingPath $script:staging -Checks @(@{ Do = "Signature"; Archive = "*.zip"; In = "Installers/setup.exe"; SignerSubjects = @("CN=Nobody") }) } | Should -Throw -ErrorId "AB3008*"
        { Test-AlwaysBlueDownloadCheck -Path $script:zip -StagingPath $script:staging -Checks @(@{ Do = "Script"; Inline = 'throw "vendor page says no"' }) } | Should -Throw "*vendor page says no*"
        { Test-AlwaysBlueDownloadCheck -Path $script:zip -Version "1" -StagingPath $script:staging -Checks @(
                @{ Do = "Script"; Inline = '"2.0"'; OnMismatch = "Adopt" }
                @{ Do = "Script"; Inline = '"3.0"'; OnMismatch = "Adopt" }) } | Should -Throw "*disagree*"
    }
    It "refuses an unknown verb or OnMismatch as a policy error, and a missing file as a failed check" {
        { Test-AlwaysBlueDownloadCheck -Path $script:zip -StagingPath $script:staging -Checks @(@{ Do = "Nope" }) } | Should -Throw -ErrorId "AB4001*"
        { Test-AlwaysBlueDownloadCheck -Path $script:zip -StagingPath $script:staging -Checks @(@{ Do = "Hash"; Value = "x"; OnMismatch = "Maybe" }) } | Should -Throw -ErrorId "AB4001*"
        { Test-AlwaysBlueDownloadCheck -Path $script:zip -StagingPath $script:staging -Checks @(@{ Do = "TextVersion"; Archive = "*.zip"; In = "missing.txt" }) } | Should -Throw -ErrorId "AB3008*"
        (Test-AlwaysBlueDownloadCheck -Path $script:zip -StagingPath $script:staging -Checks @()).Detail | Should -Be "no checks"
    }
}
