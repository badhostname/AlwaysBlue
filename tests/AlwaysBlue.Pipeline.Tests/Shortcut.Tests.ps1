BeforeAll {
    . (Join-Path $PSScriptRoot "Fixture.ps1")
    $script:ps = 'C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe'
    $script:appeaseInstall = '-noexit -ExecutionPolicy Bypass -command "&..\Script\InstallScript.ps1"'
    $script:appeaseUninstall = '-noexit -ExecutionPolicy Bypass -command "&..\Script\UninstallScript.ps1"'
    $script:psadtInstall = '-ExecutionPolicy Bypass -Command "& ''..\Invoke-AppDeployToolkit.exe'' -DeploymentType Install -DeployMode Silent"'
    $script:psadtUninstall = '-ExecutionPolicy Bypass -Command "& ''..\Invoke-AppDeployToolkit.exe'' -DeploymentType Uninstall -DeployMode Silent"'

    function Read-Lnk ([string] $Path) {
        $shell = New-Object -ComObject "WScript.Shell"
        try {
            $l = $shell.CreateShortcut($Path)
            [PSCustomObject]@{ TargetPath = $l.TargetPath; Arguments = $l.Arguments; WorkingDirectory = $l.WorkingDirectory }
        }
        finally { [void][System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell) }
    }
    function New-Lnk ([string] $Path, [string] $Arguments) {
        $shell = New-Object -ComObject "WScript.Shell"
        try { $l = $shell.CreateShortcut($Path); $l.TargetPath = $script:ps; $l.Arguments = $Arguments; $l.Save() }
        finally { [void][System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell) }
    }
    function Set-Framework ([string] $Bundle, [string] $Framework) {
        $path = Join-Path $Bundle "Script\Config.json"
        $c = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
        $c.App.ScriptFramework = $Framework
        [System.IO.File]::WriteAllText($path, ($c | ConvertTo-Json -Depth 30), [System.Text.UTF8Encoding]::new($false))
    }
    function Invoke-Shortcut ([string] $Bundle) {
        InModuleScope AlwaysBlue.Pipeline -Parameters @{ b = $Bundle } { Set-AlwaysBlueBundleShortcut -Bundle $b 6>$null }
    }
}

Describe "Set-AlwaysBlueBundleShortcut" {
    BeforeEach {
        $script:root = New-TempRoot
        $script:bundle = New-FixtureBundle -Root (Join-Path $script:root "bundle")
        Remove-Item -LiteralPath (Join-Path $script:bundle "Shortcuts") -Recurse -Force
    }
    AfterEach { Remove-Item $script:root -Recurse -Force -ErrorAction SilentlyContinue }

    It "writes Wrapp's Appease Install and Uninstall shortcuts when the bundle has none" {
        $r = Invoke-Shortcut $script:bundle
        $r.Status | Should -Be "Succeeded"
        $r.Written | Should -Be @("Install.lnk", "Uninstall.lnk")
        $i = Read-Lnk (Join-Path $script:bundle "Shortcuts\Install.lnk")
        $i.TargetPath | Should -Be $script:ps
        $i.Arguments | Should -BeExactly $script:appeaseInstall
        $i.WorkingDirectory | Should -Be ""      # relative arguments resolve against the shortcut's own folder
        (Read-Lnk (Join-Path $script:bundle "Shortcuts\Uninstall.lnk")).Arguments | Should -BeExactly $script:appeaseUninstall
    }

    It "keeps a shortcut the author made, and writes only the missing one" {
        New-Item -ItemType Directory -Path (Join-Path $script:bundle "Shortcuts") | Out-Null
        New-Lnk (Join-Path $script:bundle "Shortcuts\Install.lnk") '-ExecutionPolicy Bypass -File "..\Script\MyInstall.ps1"'
        $r = Invoke-Shortcut $script:bundle
        $r.Kept | Should -Be @("Install.lnk")
        $r.Written | Should -Be @("Uninstall.lnk")
        (Read-Lnk (Join-Path $script:bundle "Shortcuts\Install.lnk")).Arguments | Should -BeExactly '-ExecutionPolicy Bypass -File "..\Script\MyInstall.ps1"'
        (Read-Lnk (Join-Path $script:bundle "Shortcuts\Uninstall.lnk")).Arguments | Should -BeExactly $script:appeaseUninstall
    }

    It "rewrites a shortcut an earlier Wrapp wrote (the -File form that no longer works)" {
        New-Item -ItemType Directory -Path (Join-Path $script:bundle "Shortcuts") | Out-Null
        New-Lnk (Join-Path $script:bundle "Shortcuts\Install.lnk") '-ExecutionPolicy Bypass -File "..\Script\InstallScript.ps1"'
        New-Lnk (Join-Path $script:bundle "Shortcuts\Uninstall.lnk") '-ExecutionPolicy Bypass -File "..\Script\UninstallScript.ps1"'
        $r = Invoke-Shortcut $script:bundle
        $r.Written | Should -Be @("Install.lnk", "Uninstall.lnk")
        (Read-Lnk (Join-Path $script:bundle "Shortcuts\Install.lnk")).Arguments | Should -BeExactly $script:appeaseInstall
        (Read-Lnk (Join-Path $script:bundle "Shortcuts\Uninstall.lnk")).Arguments | Should -BeExactly $script:appeaseUninstall
    }

    It "writes the PSADT form for a PSADT bundle, where the old -File form is the author's" {
        Set-Framework $script:bundle "PSADT"
        New-Item -ItemType Directory -Path (Join-Path $script:bundle "Files") | Out-Null
        New-Item -ItemType Directory -Path (Join-Path $script:bundle "Shortcuts") | Out-Null
        New-Lnk (Join-Path $script:bundle "Shortcuts\Uninstall.lnk") '-ExecutionPolicy Bypass -File "..\Script\UninstallScript.ps1"'
        $r = Invoke-Shortcut $script:bundle
        $r.Written | Should -Be @("Install.lnk")
        $r.Kept | Should -Be @("Uninstall.lnk")
        $i = Read-Lnk (Join-Path $script:bundle "Shortcuts\Install.lnk")
        $i.TargetPath | Should -Be $script:ps
        $i.Arguments | Should -BeExactly $script:psadtInstall
        (Read-Lnk (Join-Path $script:bundle "Shortcuts\Uninstall.lnk")).Arguments | Should -BeExactly '-ExecutionPolicy Bypass -File "..\Script\UninstallScript.ps1"'

        Remove-Item -LiteralPath (Join-Path $script:bundle "Shortcuts\Uninstall.lnk")
        Invoke-Shortcut $script:bundle | Out-Null
        (Read-Lnk (Join-Path $script:bundle "Shortcuts\Uninstall.lnk")).Arguments | Should -BeExactly $script:psadtUninstall
    }

    It "warns and never fails when the shortcuts cannot be written" {
        [System.IO.File]::WriteAllText((Join-Path $script:bundle "Shortcuts"), "a file where the folder should be")
        $out = @(InModuleScope AlwaysBlue.Pipeline -Parameters @{ b = $script:bundle } { Set-AlwaysBlueBundleShortcut -Bundle $b 3>&1 6>$null })
        $warnings = @($out | Where-Object { $_ -is [System.Management.Automation.WarningRecord] })
        $r = $out | Where-Object { $_ -isnot [System.Management.Automation.WarningRecord] } | Select-Object -Last 1
        $r.Status | Should -Be "Succeeded"
        @($r.Written).Count | Should -Be 0
        $warnings.Count | Should -BeGreaterThan 0
        ($warnings -join " ") | Should -Match "shortcut"
    }
}

Describe "Invoke-AlwaysBluePrepare writes the shortcuts" {
    BeforeEach { $script:root = New-TempRoot }
    AfterEach { Remove-Item $script:root -Recurse -Force -ErrorAction SilentlyContinue }

    It "a release gets the missing shortcut and keeps the one the template carries" {
        $template = New-FixtureBundle -Root (Join-Path $script:root "template")   # its Shortcuts\Install.lnk is the author's
        $installer = Join-Path $script:root "setup.exe"
        [System.IO.File]::WriteAllText($installer, "MZ not really", [System.Text.UTF8Encoding]::new($false))
        $packaging = '{ "Prepare": { "PlaceInstaller": true } }' | ConvertFrom-Json
        $dest = Join-Path $script:root "25_01"
        $r = Invoke-AlwaysBluePrepare -Packaging $packaging -Installer $installer -DotVersion "25.01" -Source $template -Destination $dest -Name "7-Zip" -Company "Igor Pavlov" 3>$null 6>$null
        $r.Status | Should -Be "Succeeded"
        [System.IO.File]::ReadAllText((Join-Path $dest "Shortcuts\Install.lnk")) | Should -Be "lnk"
        (Read-Lnk (Join-Path $dest "Shortcuts\Uninstall.lnk")).Arguments | Should -BeExactly $script:appeaseUninstall
    }
}
