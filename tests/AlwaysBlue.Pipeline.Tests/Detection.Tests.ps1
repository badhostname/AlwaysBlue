BeforeAll {
    . (Join-Path $PSScriptRoot "Fixture.ps1")
    $script:wrappPsd1 = "C:\Users\BrideN\wrapp\modules\Wrapp.Packager\Wrapp.Packager.psd1"

    # A minimal MSI database: just a Property table with a ProductCode, built through the Windows Installer API.
    function New-TestMsi ([string] $Path, [string] $ProductCode) {
        $installer = New-Object -ComObject "WindowsInstaller.Installer"
        $db = $installer.GetType().InvokeMember("OpenDatabase", "InvokeMethod", $null, $installer, @($Path, 3))
        foreach ($sql in @(
            'CREATE TABLE `Property` (`Property` CHAR(72) NOT NULL, `Value` LONGCHAR NOT NULL LOCALIZABLE PRIMARY KEY `Property`)',
            "INSERT INTO ``Property`` (``Property``, ``Value``) VALUES ('ProductCode', '$ProductCode')",
            "INSERT INTO ``Property`` (``Property``, ``Value``) VALUES ('ProductVersion', '25.1.0')")) {
            $view = $db.GetType().InvokeMember("OpenView", "InvokeMethod", $null, $db, @($sql))
            $view.GetType().InvokeMember("Execute", "InvokeMethod", $null, $view, $null) | Out-Null
            $view.GetType().InvokeMember("Close", "InvokeMethod", $null, $view, $null) | Out-Null
            [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($view)
        }
        $db.GetType().InvokeMember("Commit", "InvokeMethod", $null, $db, $null) | Out-Null
        [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($db)
        [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($installer)
    }
    function Read-Config ($Bundle) { Get-Content -LiteralPath (Join-Path $Bundle "Script\Config.json") -Raw | ConvertFrom-Json }
}

Describe "Set-AlwaysBlueDetection" {
    BeforeEach {
        $script:root = New-TempRoot
        $script:bundle = New-FixtureBundle -Root (Join-Path $script:root "bundle")
        $script:code = "{23170F69-40C1-2702-2501-000001000000}"
        Remove-Item -LiteralPath (Join-Path $script:bundle "B\7z2409-x64.msi") -Force
        New-TestMsi -Path (Join-Path $script:bundle "B\7z2409-x64.msi") -ProductCode $script:code
    }
    AfterEach { Remove-Item $script:root -Recurse -Force -ErrorAction SilentlyContinue }

    It "leaves a template's detection alone under FromTemplate" {
        $before = Get-Content -LiteralPath (Join-Path $script:bundle "Script\Config.json") -Raw
        (Set-AlwaysBlueDetection -Bundle $script:bundle -Mode FromTemplate -DotVersion "25.01" 6>$null).Status | Should -Be "Skipped"
        Get-Content -LiteralPath (Join-Path $script:bundle "Script\Config.json") -Raw | Should -Be $before
    }

    It "Msi: reads the ProductCode from the packaged MSI and writes the native rule and both uninstall keys" {
        $r = Set-AlwaysBlueDetection -Bundle $script:bundle -Mode Msi -DotVersion "25.01" 6>$null
        $r.ProductCode | Should -Be $script:code
        $c = Read-Config $script:bundle
        $c.Script.Detect.Expression_Default | Should -Be "(A -or B)"
        $c.Script.Detect.Tests[0].Path | Should -Be "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\$($script:code)"
        $c.Script.Detect.Tests[1].Path | Should -Match "WOW6432Node"
        $c.Script.Detect.Tests[0].Property | Should -Be "Exists"
        $rule = $c.Script.IntunePackager.Packages[0].DetectionRules[0]
        $rule.Type | Should -Be "MSI"
        $rule.ProductCode | Should -Be $script:code
        $rule.ProductVersionOperator | Should -Be "notConfigured"
        # The file must not stay locked by the Windows Installer API (it is wrapped next).
        { [System.IO.File]::Open((Join-Path $script:bundle "B\7z2409-x64.msi"), "Open", "ReadWrite", "None").Dispose() } | Should -Not -Throw
    }

    It "Msi: an EXE bundle has no MSI to read (AB4008)" {
        $cfgPath = Join-Path $script:bundle "Script\Config.json"
        $c = Read-Config $script:bundle; $c.App.MSIFile = ""; $c.App.EXEFile = "setup.exe"
        [System.IO.File]::WriteAllText($cfgPath, ($c | ConvertTo-Json -Depth 30), [System.Text.UTF8Encoding]::new($false))
        { Set-AlwaysBlueDetection -Bundle $script:bundle -Mode Msi -DotVersion "25.01" 6>$null } | Should -Throw -ErrorId "AB4008*"
    }

    It "FileVersion: turns %VAR% into the form Wrapp's DetectScript expands, and uses the generated script for Intune" {
        Set-AlwaysBlueDetection -Bundle $script:bundle -Mode FileVersion -DotVersion "25.01" -Path "%ProgramFiles%\7-Zip\7z.exe" 6>$null | Out-Null
        $c = Read-Config $script:bundle
        $t = $c.Script.Detect.Tests[0]
        $t.Path | Should -Be '$(${Env:ProgramFiles})\7-Zip\7z.exe'
        $t.Property | Should -Be "VersionInfo.FileVersion"
        $t.Operator | Should -Be "-ge"
        $t.Value | Should -Be "25.01"
        @($c.Script.IntunePackager.Packages[0].DetectionRules).Count | Should -Be 0
        # DetectScript expands the path with Invoke-Expression """$path""":
        (Invoke-Expression """$($t.Path)""") | Should -Be (Join-Path $env:ProgramFiles "7-Zip\7z.exe")
    }

    It "RegistryDisplayVersion: writes a command that runs, survives quotes and dollars, and never carries a single quote" {
        Set-AlwaysBlueDetection -Bundle $script:bundle -Mode RegistryDisplayVersion -DotVersion "25.01" -DisplayNamePattern '^7-Zip "x64" $weird O''Brien' 3>$null 6>$null | Out-Null
        $c = Read-Config $script:bundle
        $t = $c.Script.Detect.Tests[0]
        $t.Property | Should -Be "DisplayVersion"
        $t.Command | Should -Not -Match "'"
        { Invoke-Expression $t.Command } | Should -Not -Throw
        Invoke-Expression $t.Command | Should -BeNullOrEmpty   # nothing installed matches that name

        Set-AlwaysBlueDetection -Bundle $script:bundle -Mode RegistryDisplayVersion -DotVersion "1.0" -DisplayNamePattern "." 6>$null | Out-Null
        $any = Invoke-Expression (Read-Config $script:bundle).Script.Detect.Tests[0].Command
        $any | Should -Not -BeNullOrEmpty                      # every Windows machine has some uninstall entry
        (Get-Content -LiteralPath (Join-Path $script:bundle "Script\Config.json") -Raw) | Should -Not -Match "Expression_(?!Default)"
    }

    It "needs a Path or a pattern for the modes that use them (AB4008)" {
        { Set-AlwaysBlueDetection -Bundle $script:bundle -Mode FileVersion -DotVersion "25.01" 6>$null } | Should -Throw -ErrorId "AB4008*"
        { Set-AlwaysBlueDetection -Bundle $script:bundle -Mode RegistryDisplayVersion -DotVersion "25.01" 6>$null } | Should -Throw -ErrorId "AB4008*"
    }

    It "produces DetectionRules that Wrapp's Test-WrappConfig accepts" -Skip:(-not (Test-Path "C:\Users\BrideN\wrapp\modules\Wrapp.Packager\Wrapp.Packager.psd1")) {
        $wasLoaded = $null -ne (Get-Module -Name "Wrapp.Packager")
        Import-Module $script:wrappPsd1 -Force -ErrorAction Stop 3>$null
        try {
            Set-AlwaysBlueDetection -Bundle $script:bundle -Mode Msi -DotVersion "25.01" 6>$null | Out-Null
            $v = Test-WrappConfig -Config (Read-Config $script:bundle) -ScriptType "IntunePackager"
            @($v.Errors | Where-Object { "$_" -match "Detection" }) | Should -BeNullOrEmpty
        }
        finally { if (-not $wasLoaded) { Remove-Module -Name "Wrapp.Packager" -Force -ErrorAction SilentlyContinue } }   # later files test "not loaded"
    }
}
