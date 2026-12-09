BeforeAll {
    . (Join-Path $PSScriptRoot "Fixture.ps1")
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem

    function New-ChromeZip {
        param ([string] $Path)
        $zip = [System.IO.Compression.ZipFile]::Open($Path, [System.IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($entry in @(@{ n = "Installers/GoogleChromeStandaloneEnterprise64.msi"; c = "chrome msi bytes" }, @{ n = "Configuration/admx/chrome.admx"; c = "<policy/>" })) {
                $e = $zip.CreateEntry($entry.n)
                $w = [System.IO.StreamWriter]::new($e.Open()); $w.Write($entry.c); $w.Dispose()
            }
        }
        finally { $zip.Dispose() }
    }

    function New-Ctx {
        param ($Root)
        $bundle = New-FixtureBundle -Root (Join-Path $Root "bundle")
        Remove-Item (Join-Path $bundle "B\custom.mst") -Force
        $previous = New-FixtureBundle -Root (Join-Path $Root "previous")
        $staging = Join-Path $Root "staging"; New-Item -ItemType Directory -Path $staging | Out-Null
        $installer = Join-Path $Root "googlechromeenterprisebundle64.zip"
        New-ChromeZip -Path $installer
        @{ Installer = $installer; Staging = $staging; Bundle = $bundle; Binaries = (Join-Path $bundle "B"); Previous = $previous; Version = "25_01"; DotVersion = "25.01"; Name = "GoogleChrome"; Company = "Google"; Sha256 = "abc"; CatalogDir = $Root }
    }

    function Step { param ([hashtable] $h) [PSCustomObject]$h }
}

Describe "Invoke-AlwaysBluePrepareStep" {
    BeforeEach { $script:root = New-TempRoot; $script:ctx = New-Ctx -Root $script:root }
    AfterEach { Remove-Item $script:root -Recurse -Force -ErrorAction SilentlyContinue }

    It "Chrome flow: expand, copy the MSI, delete the old installer" {
        Invoke-AlwaysBluePrepareStep -Step (Step @{ Do = "Expand"; Source = "{{Installer}}"; To = "{{Staging}}" }) -Context $script:ctx
        Invoke-AlwaysBluePrepareStep -Step (Step @{ Do = "Copy"; Source = "{{Staging}}/**/GoogleChromeStandaloneEnterprise64.msi"; To = "{{Binaries}}" }) -Context $script:ctx
        Invoke-AlwaysBluePrepareStep -Step (Step @{ Do = "Delete"; Path = "B/7z2409-x64.msi" }) -Context $script:ctx
        Test-Path (Join-Path $script:ctx.Bundle "B\GoogleChromeStandaloneEnterprise64.msi") | Should -BeTrue
        Test-Path (Join-Path $script:ctx.Bundle "B\7z2409-x64.msi") | Should -BeFalse
        Test-Path (Join-Path $script:ctx.Bundle "B\chrome.admx") | Should -BeFalse
    }

    It "carries a transform over from the previous bundle and renames it" {
        Invoke-AlwaysBluePrepareStep -Step (Step @{ Do = "Copy"; Source = "{{Previous}}/B/*.mst"; To = "{{Binaries}}" }) -Context $script:ctx
        Invoke-AlwaysBluePrepareStep -Step (Step @{ Do = "Rename"; Path = "B/custom.mst"; NewName = "custom-{{DotVersion}}.mst" }) -Context $script:ctx
        Test-Path (Join-Path $script:ctx.Bundle "B\custom-25.01.mst") | Should -BeTrue
        Test-Path (Join-Path $script:ctx.Previous "B\custom.mst") | Should -BeTrue
    }

    It "SetJson and ReplaceText tweak the bundle" {
        Invoke-AlwaysBluePrepareStep -Step (Step @{ Do = "SetJson"; JsonPath = "Script.IntunePackager.Packages[0].InstallCommand"; Value = "msiexec /i {{Name}}.msi /qn" }) -Context $script:ctx
        Invoke-AlwaysBluePrepareStep -Step (Step @{ Do = "SetJson"; JsonPath = "App.IconUserChosen"; Value = $true }) -Context $script:ctx
        Invoke-AlwaysBluePrepareStep -Step (Step @{ Do = "ReplaceText"; File = "Script/InstallScript.ps1"; Find = "TRANSFORMS=\S+"; Replace = "TRANSFORMS=custom-{{DotVersion}}.mst" }) -Context $script:ctx
        $cfg = Get-Content (Join-Path $script:ctx.Bundle "Script\Config.json") -Raw | ConvertFrom-Json
        $cfg.Script.IntunePackager.Packages[0].InstallCommand | Should -Be "msiexec /i GoogleChrome.msi /qn"
        $cfg.App.IconUserChosen | Should -BeTrue
        Get-Content (Join-Path $script:ctx.Bundle "Script\InstallScript.ps1") -Raw | Should -Match "TRANSFORMS=custom-25\.01\.mst"
    }

    It "fails a missing required source with AB4004 and skips when Required is false" {
        { Invoke-AlwaysBluePrepareStep -Step (Step @{ Do = "Copy"; Source = "nothing/*.msi"; To = "{{Binaries}}" }) -Context $script:ctx } | Should -Throw -ErrorId "AB4004*"
        $out = @(Invoke-AlwaysBluePrepareStep -Step (Step @{ Do = "Copy"; Source = "nothing/*.msi"; To = "{{Binaries}}"; Required = $false }) -Context $script:ctx 3>&1)
        $warnings = @($out | Where-Object { $_ -is [System.Management.Automation.WarningRecord] })
        $warnings.Count | Should -BeGreaterThan 0
        [string]$warnings[0] | Should -Match "skipped"
    }

    It "rejects an unknown verb with AB4004" {
        { Invoke-AlwaysBluePrepareStep -Step (Step @{ Do = "Teleport" }) -Context $script:ctx } | Should -Throw -ErrorId "AB4004*"
    }

    It "runs a Script step in the bundle with the context" {
        Invoke-AlwaysBluePrepareStep -Step (Step @{ Do = "Script"; Inline = 'Set-Content -LiteralPath (Join-Path $AlwaysBlue.Binaries "from-script.txt") -Value "$($AlwaysBlue.DotVersion) $((Get-Location).Path)"' }) -Context $script:ctx
        $text = (Get-Content (Join-Path $script:ctx.Bundle "B\from-script.txt") -Raw).Trim()
        $text | Should -BeLike "25.01 *"
        $text.EndsWith($script:ctx.Bundle, [System.StringComparison]::OrdinalIgnoreCase) | Should -BeTrue
    }
}

Describe "Invoke-AlwaysBluePrepare" {
    BeforeEach { $script:root = New-TempRoot }
    AfterEach { Remove-Item $script:root -Recurse -Force -ErrorAction SilentlyContinue }

    It "upgrades, runs the steps, resolves the setup file and writes the marker" {
        $template = New-FixtureBundle -Root (Join-Path $script:root "template")
        $installer = Join-Path $script:root "googlechromeenterprisebundle64.zip"
        New-ChromeZip -Path $installer
        $packaging = @"
{ "InstallArgs": "/qn /norestart", "Placeholders": { "EvalGroup": "AB-Eval-Chrome" },
  "Prepare": { "PlaceInstaller": false, "Keep": ["*.mst"], "SetupFile": "GoogleChromeStandaloneEnterprise64.msi",
    "Steps": [ { "Do": "Expand", "Source": "{{Installer}}", "To": "{{Staging}}" },
               { "Do": "Copy", "Source": "{{Staging}}/**/GoogleChromeStandaloneEnterprise64.msi", "To": "{{Binaries}}" } ] } }
"@ | ConvertFrom-Json
        $dest = Join-Path $script:root "25_01"
        $r = Invoke-AlwaysBluePrepare -Packaging $packaging -Installer $installer -DotVersion "25.01" -Source $template -Destination $dest -Name "GoogleChrome" -Company "Google" -Sha256 "abc" -StagingPath (Join-Path $script:root "staging") -RunId "run1" 6>$null 3>$null
        $r.Status | Should -Be "Succeeded"
        $r.StepsRun | Should -Be 2
        $r.SetupFile | Should -Be "GoogleChromeStandaloneEnterprise64.msi"
        $r.SourceKind | Should -Be "template"
        Test-Path (Join-Path $dest "B\GoogleChromeStandaloneEnterprise64.msi") | Should -BeTrue
        Test-Path (Join-Path $dest "B\custom.mst") | Should -BeTrue
        Test-Path (Join-Path $dest "B\7z2409-x64.msi") | Should -BeFalse
        Test-Path (Join-Path $script:root "staging") | Should -BeFalse
        $cfg = Get-Content (Join-Path $dest "Script\Config.json") -Raw | ConvertFrom-Json
        $cfg.App.MSIFile | Should -Be "GoogleChromeStandaloneEnterprise64.msi"
        $cfg.App.Version | Should -Be "25_01"
        $cfg.Script.IntunePackager.Packages[0].Assignments[0].GroupID | Should -Be "AB-Eval-Chrome"
        $script = Get-Content (Join-Path $dest "Script\InstallScript.ps1") -Raw
        $script | Should -Match "GoogleChromeStandaloneEnterprise64\.msi"
        $script | Should -Match "/qn /norestart"
        $marker = Get-Content (Join-Path $dest "Script\AlwaysBlue.json") -Raw | ConvertFrom-Json
        $marker.Sha256 | Should -Be "abc"
        $marker.WrappVersion | Should -Be "25_01"
        $marker.RunId | Should -Be "run1"
        (Test-AlwaysBlueBundle -Path $dest).Marker.Version | Should -Be "25.01"
    }

    It "commits the release and records what it was filled from; warns when the template moved since the last release" -Skip:($null -eq (Get-Command git -ErrorAction SilentlyContinue)) {
        $template = New-FixtureBundle -Root (Join-Path $script:root "template")
        $templateHead1 = InModuleScope AlwaysBlue.Pipeline -Parameters @{ template = $template } {
            Initialize-AlwaysBlueBundleRepository -Bundle $template 6>$null | Out-Null
            Save-AlwaysBlueBundleCommit -Bundle $template -Message "authored in Wrapp" 6>$null
        }
        $templateHead1 | Should -Match "^[0-9a-f]{40}$"
        $installer = Join-Path $script:root "googlechromeenterprisebundle64.zip"
        New-ChromeZip -Path $installer
        $packaging = '{ "Prepare": { "PlaceInstaller": false, "SetupFile": "GoogleChromeStandaloneEnterprise64.msi", "Steps": [ { "Do": "Expand", "Source": "{{Installer}}", "To": "{{Staging}}" }, { "Do": "Copy", "Source": "{{Staging}}/**/*.msi", "To": "{{Binaries}}" } ] } }' | ConvertFrom-Json

        $first = Join-Path $script:root "25_01"
        $r1 = Invoke-AlwaysBluePrepare -Packaging $packaging -Installer $installer -DotVersion "25.01" -Source $template -Destination $first -Name "GoogleChrome" -Company "Google" -StagingPath (Join-Path $script:root "staging") 6>$null 3>$null
        $r1.TemplateCommit | Should -Be $templateHead1
        $r1.BundleCommit | Should -Match "^[0-9a-f]{40}$"
        $r1.TemplateChanged | Should -BeFalse
        $marker = Get-Content (Join-Path $first "Script\AlwaysBlue.json") -Raw | ConvertFrom-Json
        $marker.TemplateCommit | Should -Be $templateHead1
        $marker.BundleCommit | Should -Be $r1.BundleCommit
        InModuleScope AlwaysBlue.Pipeline -Parameters @{ bundle = $first; expected = $r1.BundleCommit } {
            (Get-AlwaysBlueGitHead -Path (Join-Path $bundle "Script")) | Should -Be $expected
            $log = Invoke-AlwaysBlueGit -WorkingDirectory (Join-Path $bundle "Script") -Arguments @("log", "-1", "--format=%s|%an")
            $log.Output | Should -Be "AlwaysBlue: GoogleChrome 25.01|AlwaysBlue"
            # The installer is outside Script\ and never tracked.
            (Invoke-AlwaysBlueGit -WorkingDirectory (Join-Path $bundle "Script") -Arguments @("ls-files")).Output | Should -Not -Match "\.msi"
        }

        # A technician edits the template in Wrapp (a new commit); the next release from it says so.
        Add-Content -Path (Join-Path $template "Script\InstallScript.ps1") -Value "# tweaked"
        $templateHead2 = InModuleScope AlwaysBlue.Pipeline -Parameters @{ template = $template } { Save-AlwaysBlueBundleCommit -Bundle $template -Message "edited" 6>$null }
        $templateHead2 | Should -Not -Be $templateHead1
        $warnings = @()
        $r2 = Invoke-AlwaysBluePrepare -Packaging $packaging -Installer $installer -DotVersion "25.02" -Source $template -Destination (Join-Path $script:root "25_02") -Previous $first -Name "GoogleChrome" -Company "Google" -StagingPath (Join-Path $script:root "staging") -WarningVariable warnings 6>$null 3>$null
        $r2.TemplateChanged | Should -BeTrue
        $r2.TemplateCommit | Should -Be $templateHead2
        @($warnings | Where-Object { "$_" -match "template changed since the last release" }).Count | Should -Be 1

        # The same template again: nothing moved, no warning.
        $warnings = @()
        $r3 = Invoke-AlwaysBluePrepare -Packaging $packaging -Installer $installer -DotVersion "25.03" -Source $template -Destination (Join-Path $script:root "25_03") -Previous (Join-Path $script:root "25_02") -Name "GoogleChrome" -Company "Google" -StagingPath (Join-Path $script:root "staging") -WarningVariable warnings 6>$null 3>$null
        $r3.TemplateChanged | Should -BeFalse
        @($warnings | Where-Object { "$_" -match "template changed" }).Count | Should -Be 0
    }

    It "fails with AB4004 when no installer ends up in the binary folder" {
        $template = New-FixtureBundle -Root (Join-Path $script:root "template")
        $installer = Join-Path $script:root "x.zip"; New-ChromeZip -Path $installer
        $packaging = '{ "Prepare": { "PlaceInstaller": false, "SetupFile": "*.exe", "Steps": [] } }' | ConvertFrom-Json
        { Invoke-AlwaysBluePrepare -Packaging $packaging -Installer $installer -DotVersion "1.0" -Source $template -Destination (Join-Path $script:root "1_0") -Name "X" -Company "Y" 6>$null } | Should -Throw -ErrorId "AB4004*"
    }
}

Describe "Invoke-AlwaysBluePrepare -IntuneWinOutput" {
    BeforeAll {
        function Invoke-Release ([string] $Template, [string] $Output) {
            $installer = Join-Path $script:root "setup.exe"
            [System.IO.File]::WriteAllText($installer, "MZ not really", [System.Text.UTF8Encoding]::new($false))
            $p = @{ Packaging = ('{ "Prepare": { "PlaceInstaller": true } }' | ConvertFrom-Json); Installer = $installer; DotVersion = "25.01"; Source = $Template; Destination = (Join-Path $script:root "25_01"); Name = "7-Zip"; Company = "Igor Pavlov" }
            if ($Output) { $p["IntuneWinOutput"] = $Output }
            Invoke-AlwaysBluePrepare @p 3>$null 6>$null
        }
        function Set-OutputBlock ([string] $Bundle) {
            $path = Join-Path $Bundle "Script\Config.json"
            $c = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
            $c.Script.IntunePackager | Add-Member -NotePropertyName "Output" -NotePropertyValue ([PSCustomObject][ordered]@{ Path = "..\Output"; Source = "Settings"; Root = ""; Layout = "Nested" })
            [System.IO.File]::WriteAllText($path, ($c | ConvertTo-Json -Depth 30), [System.Text.UTF8Encoding]::new($false))
        }
    }
    BeforeEach { $script:root = New-TempRoot }
    AfterEach { Remove-Item $script:root -Recurse -Force -ErrorAction SilentlyContinue }

    It "records the folder as Script.IntunePackager.Output, the way Wrapp 1.0.15 writes a bundle's own choice" {
        $template = New-FixtureBundle -Root (Join-Path $script:root "template")
        $out = Join-Path $script:root "Work\Output\7-Zip"
        $r = Invoke-Release -Template $template -Output "$out\"
        $o = (Get-Content (Join-Path $r.BundlePath "Script\Config.json") -Raw | ConvertFrom-Json).Script.IntunePackager.Output
        @($o.PSObject.Properties.Name) | Should -Be @("Path", "Source", "Root", "Layout")
        $o.Path | Should -Be $out
        $o.Source | Should -Be "Custom"
        $o.Root | Should -Be $out
        $o.Layout | Should -Be "Direct"
    }

    It "replaces an Output block the bundle already has" {
        $template = New-FixtureBundle -Root (Join-Path $script:root "template")
        Set-OutputBlock $template
        $out = Join-Path $script:root "Work\Output\7-Zip"
        $r = Invoke-Release -Template $template -Output $out
        $c = Get-Content (Join-Path $r.BundlePath "Script\Config.json") -Raw | ConvertFrom-Json
        $c.Script.IntunePackager.Output.Path | Should -Be $out
        $c.Script.IntunePackager.Output.Source | Should -Be "Custom"
        $c.Script.IntunePackager.Output.Layout | Should -Be "Direct"
        @($c.Script.IntunePackager.Packages).Count | Should -Be 1      # the rest of the section is untouched
    }

    It "leaves the config alone without the parameter" {
        $template = New-FixtureBundle -Root (Join-Path $script:root "template")
        $r = Invoke-Release -Template $template
        $null -eq (Get-Content (Join-Path $r.BundlePath "Script\Config.json") -Raw | ConvertFrom-Json).Script.IntunePackager.PSObject.Properties["Output"] | Should -BeTrue
        Remove-Item -LiteralPath $r.BundlePath -Recurse -Force

        Set-OutputBlock $template
        $r = Invoke-Release -Template $template
        $o = (Get-Content (Join-Path $r.BundlePath "Script\Config.json") -Raw | ConvertFrom-Json).Script.IntunePackager.Output
        $o.Path | Should -Be "..\Output"
        $o.Source | Should -Be "Settings"
        $o.Layout | Should -Be "Nested"
    }
}
