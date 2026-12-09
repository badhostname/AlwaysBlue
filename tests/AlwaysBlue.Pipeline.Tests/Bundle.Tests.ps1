BeforeAll { . (Join-Path $PSScriptRoot "Fixture.ps1") }

Describe "New-AlwaysBlueBundle and Update-AlwaysBlueBundleVersion" {
    BeforeEach { $script:root = New-TempRoot }
    AfterEach { Remove-Item $script:root -Recurse -Force -ErrorAction SilentlyContinue }

    It "mirrors Wrapp's upgrade rules" {
        $source = New-FixtureBundle -Root (Join-Path $script:root "24_09")
        $installer = Join-Path $script:root "7z2501-x64.msi"
        Set-Content -Path $installer -Value "new installer bytes"
        $dest = Join-Path $script:root "25_01"

        $u = New-AlwaysBlueBundle -Source $source -Destination $dest -DotVersion "25.01" -Installer $installer -Keep "*.mst"
        $u.Status | Should -Be "Succeeded"
        $u.Removed | Should -Be @("7z2409-x64.msi")
        $u.Kept | Should -Be @("custom.mst")
        Test-Path (Join-Path $dest "B\7z2501-x64.msi") | Should -BeTrue
        Test-Path (Join-Path $dest "B\7z2409-x64.msi") | Should -BeFalse
        Test-Path (Join-Path $dest "Shortcuts\Install.lnk") | Should -BeTrue

        $r = Update-AlwaysBlueBundleVersion -Bundle $dest -DotVersion "25.01" -SetupFile "7z2501-x64.msi" -Placeholders @{ InstallArgs = "REBOOT=ReallySuppress"; EvalGroup = "AB-Eval-7zip" }
        $r.Status | Should -Be "Succeeded"
        $cfg = Get-Content (Join-Path $dest "Script\Config.json") -Raw | ConvertFrom-Json
        $cfg.App.DotVersion | Should -Be "25.01"
        $cfg.App.Version | Should -Be "25_01"
        $cfg.App.MSIFile | Should -Be "7z2501-x64.msi"
        $cfg.App.EXEFile | Should -Be ""
        $cfg.App.GUID | Should -Be "{23170F69-40C1-2702-2409-000001000000}"
        $pkg = $cfg.Script.IntunePackager.Packages[0]
        $pkg.AppName | Should -Be "Igor Pavlov 7-Zip 25.01"
        $pkg.AppVersion | Should -Be "25.01"
        $pkg.DetectionRules[0].ProductVersion | Should -Be "25.01"
        $pkg.Assignments[0].AppName | Should -Be "Igor Pavlov 7-Zip 25.01"
        $pkg.Assignments[0].GroupID | Should -Be "AB-Eval-7zip"
        $pkg.InstallCommand | Should -Be "msiexec /i 7z2501-x64.msi /qn"
        $sccm = $cfg.Script.SCCMPackager.Packages[0]
        $sccm.AppName | Should -Be "Igor Pavlov 7-Zip 25_01"
        $sccm.SoftwareVersion | Should -Be "25.01"
        $sccm.Deployments[0].AppName | Should -Be "Igor Pavlov 7-Zip 25_01"
        $cfg.Script.Install.Tag | Should -Be "7-Zip_25_01_Install"
        $cfg.Script.IntunePackager.Tag | Should -Be "7-Zip_25_01_IntunePackager"
        $cfg.Script.Detect.Tests[0].Value | Should -Be "25.01"
        $cfg.IntuneTenant."00000000-0000-0000-0000-000000000001".Assignments[0].AppName | Should -Be "Igor Pavlov 7-Zip 25.01"
        $cfg.SCCMSite.CB1.Deployments[0].AppName | Should -Be "Igor Pavlov 7-Zip 25_01"

        $script = Get-Content (Join-Path $dest "Script\InstallScript.ps1") -Raw
        $script | Should -Match "B\\7z2501-x64\.msi"
        $script | Should -Match "REBOOT=ReallySuppress"
        $script | Should -Match "version 25\.01"
    }

    It "flags names that carry an older version the upgrade will never touch" {
        $bundle = New-FixtureBundle -Root (Join-Path $script:root "24_09")
        (Test-AlwaysBlueBundle -Path $bundle).StaleVersions | Should -BeNullOrEmpty

        # Chrome's case: a hand upgrade from 138 to 139 missed the package name and its tenant assignment.
        $file = Join-Path $bundle "Script\Config.json"
        $cfg = Get-Content $file -Raw | ConvertFrom-Json
        $cfg.Script.IntunePackager.Packages[0].AppName = "Igor Pavlov 7-Zip 24.08"
        $cfg.IntuneTenant."00000000-0000-0000-0000-000000000001".Assignments[0].AppName = "Igor Pavlov 7-Zip 24.08"
        $cfg.Script.SCCMPackager.Packages[0].AppName = "{{Company}} {{Name}} {{DotVersion}}"
        [System.IO.File]::WriteAllText($file, ($cfg | ConvertTo-Json -Depth 20))

        $stale = @((Test-AlwaysBlueBundle -Path $bundle).StaleVersions)
        $stale.Field | Should -Be @("Script.IntunePackager.Packages[0].AppName", "IntuneTenant.<tenant>.Assignments[0].AppName")
        $stale[0].Found | Should -Be "24.08"
    }

    Context "git history" -Skip:($null -eq (Get-Command git -ErrorAction SilentlyContinue)) {
        It "makes the new bundle's Script folder a repository, the way the Wrapp GUI keeps history, and carries an existing one over" {
            $source = New-FixtureBundle -Root (Join-Path $script:root "24_09")
            $u = New-AlwaysBlueBundle -Source $source -Destination (Join-Path $script:root "25_01") -DotVersion "25.01" 6>$null
            $u.Repository | Should -Be (Join-Path $script:root "25_01\Script")
            Join-Path $script:root "25_01\Script\.git" | Should -Exist
            Join-Path $script:root "25_01\.git" | Should -Not -Exist
            (Get-Content (Join-Path $script:root "25_01\Script\.gitignore") -Raw) | Should -Match "\*\.log"
            # The source itself is left alone.
            Join-Path $source "Script\.git" | Should -Not -Exist

            # A first commit in that bundle, then the next version copies the history and continues it.
            $firstHead = InModuleScope AlwaysBlue.Pipeline -Parameters @{ bundle = (Join-Path $script:root "25_01") } {
                $head = Save-AlwaysBlueBundleCommit -Bundle $bundle -Message "AlwaysBlue: 7-Zip 25.01" 6>$null
                $head | Should -Match "^[0-9a-f]{40}$"
                (Get-AlwaysBlueGitHead -Path (Join-Path $bundle "Script")) | Should -Be $head
                (Save-AlwaysBlueBundleCommit -Bundle $bundle -Message "nothing new" 6>$null) | Should -Be $head   # nothing to commit: HEAD stays
                $head
            }
            $next = New-AlwaysBlueBundle -Source (Join-Path $script:root "25_01") -Destination (Join-Path $script:root "25_02") -DotVersion "25.02" 6>$null
            $next.Repository | Should -Be (Join-Path $script:root "25_02\Script")
            InModuleScope AlwaysBlue.Pipeline -Parameters @{ bundle = (Join-Path $script:root "25_02"); first = $firstHead } {
                (Get-AlwaysBlueGitHead -Path (Join-Path $bundle "Script")) | Should -Be $first
                $r = Invoke-AlwaysBlueGit -WorkingDirectory (Join-Path $bundle "Script") -Arguments @("log", "-1", "--format=%an <%ae>")
                $r.ExitCode | Should -Be 0
                $r.Output | Should -Be "AlwaysBlue <alwaysblue@localhost>"
            }
        }

        It "reads no history from a bundle that has none and survives git errors" {
            $bundle = New-FixtureBundle -Root (Join-Path $script:root "plain")
            InModuleScope AlwaysBlue.Pipeline -Parameters @{ bundle = $bundle } {
                Get-AlwaysBlueBundleRepository -Bundle $bundle | Should -BeNullOrEmpty
                Get-AlwaysBlueGitHead -Path $bundle | Should -BeNullOrEmpty
                Get-AlwaysBlueGitHead -Path $null | Should -BeNullOrEmpty
                Save-AlwaysBlueBundleCommit -Bundle $bundle -Message "x" | Should -BeNullOrEmpty
                $r = Invoke-AlwaysBlueGit -WorkingDirectory $bundle -Arguments @("rev-parse", "--verify", "--quiet", "HEAD")
                $r.ExitCode | Should -Not -Be 0
            }
        }
    }

    It "refuses an existing destination without -Force and a non-bundle source" {
        $source = New-FixtureBundle -Root (Join-Path $script:root "src")
        $dest = Join-Path $script:root "dest"
        New-Item -ItemType Directory -Path $dest | Out-Null
        { New-AlwaysBlueBundle -Source $source -Destination $dest -DotVersion "1.0" } | Should -Throw -ErrorId "AB4005*"
        { New-AlwaysBlueBundle -Source (Join-Path $script:root "nope") -Destination (Join-Path $script:root "x") -DotVersion "1.0" } | Should -Throw -ErrorId "AB4005*"
    }
}

Describe "Set-AlwaysBlueJsonValue and globbing" {
    BeforeEach { $script:root = New-TempRoot }
    AfterEach { Remove-Item $script:root -Recurse -Force -ErrorAction SilentlyContinue }

    It "walks objects and arrays, creating objects on the way" {
        New-FixtureBundle -Root $script:root | Out-Null
        $file = Join-Path $script:root "Script\Config.json"
        Set-AlwaysBlueJsonValue -Path $file -JsonPath "Script.IntunePackager.Packages[0].InstallCommand" -Value "x"
        Set-AlwaysBlueJsonValue -Path $file -JsonPath "App.Extra.New" -Value $true
        $cfg = Get-Content $file -Raw | ConvertFrom-Json
        $cfg.Script.IntunePackager.Packages[0].InstallCommand | Should -Be "x"
        $cfg.App.Extra.New | Should -BeTrue
        $cfg.App.Company | Should -Be "Igor Pavlov"
        { Set-AlwaysBlueJsonValue -Path $file -JsonPath "Script.IntunePackager.Packages[5].X" -Value 1 } | Should -Throw
    }

    It "resolves flat, recursive and missing globs" {
        New-FixtureBundle -Root $script:root | Out-Null
        New-Item -ItemType Directory -Path (Join-Path $script:root "deep\er") -Force | Out-Null
        Set-Content -Path (Join-Path $script:root "deep\er\x.msi") -Value "x"
        InModuleScope AlwaysBlue.Pipeline -Parameters @{ root = $script:root } {
            (Resolve-AlwaysBlueGlob -Glob (Join-Path $root "B\*.mst")).Count | Should -Be 1
            (Resolve-AlwaysBlueGlob -Glob (Join-Path $root "**\*.msi")).Count | Should -Be 2
            (Resolve-AlwaysBlueGlob -Glob (Join-Path $root "**\er\*.msi")).Count | Should -Be 1
            (Resolve-AlwaysBlueGlob -Glob (Join-Path $root "nope\*.msi")).Count | Should -Be 0
            (Resolve-AlwaysBlueGlob -Glob (Join-Path $root "B\custom.mst")).Count | Should -Be 1
        }
    }
}
