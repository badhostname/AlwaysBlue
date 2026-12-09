BeforeAll {
    . (Join-Path $PSScriptRoot "Fixture.ps1")
    $script:templates = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot "..\..\templates\bundles"))
    $script:framework = "C:\Users\BrideN\wrapp\modules\appease-template"
    $script:psadt = "C:\Users\BrideN\wrapp\modules\psadt-template"
    $script:wrappPsd1 = "C:\Users\BrideN\wrapp\modules\Wrapp.Packager\Wrapp.Packager.psd1"
    $script:tenant = "00000000-0000-0000-0000-000000000001"

    function New-TestMsi ([string] $Path, [string] $ProductCode) {
        $installer = New-Object -ComObject "WindowsInstaller.Installer"
        $db = $installer.GetType().InvokeMember("OpenDatabase", "InvokeMethod", $null, $installer, @($Path, 3))
        foreach ($sql in @(
            'CREATE TABLE `Property` (`Property` CHAR(72) NOT NULL, `Value` LONGCHAR NOT NULL LOCALIZABLE PRIMARY KEY `Property`)',
            "INSERT INTO ``Property`` (``Property``, ``Value``) VALUES ('ProductCode', '$ProductCode')")) {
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
    function Read-LnkArguments ([string] $Path) {
        $shell = New-Object -ComObject "WScript.Shell"
        try { $shell.CreateShortcut($Path).Arguments } finally { [void][System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell) }
    }

    $script:environment = [PSCustomObject]@{
        Tenants       = @([PSCustomObject]@{ Key = $script:tenant; Name = "Prod"; AuthFlow = "ClientCert"; ClientId = "11111111-2222-3333-4444-555555555555"; CertThumbprint = ("A" * 40); Domain = "corp.example" })
        Domains       = @([PSCustomObject]@{ Key = "corp.example"; IsDistPath = "\\fs\apps"; AppFolder = ""; TagFolder = "\\fs\tag" })
        Sites         = @()
        TargetTenants = @()
        TargetSites   = @()
    }

    # The whole Prepare stage from a built-in template, the way the C# Prepare stage calls it.
    function Invoke-BuiltIn ([string] $Template, [string] $Installer, [string] $InstallArgs, $Detection, [hashtable] $Placeholders = @{}) {
        $seed = New-AlwaysBlueTemplateBundle -Template $Template -TemplatesPath $script:templates -FrameworkPath $script:framework -PsadtFrameworkPath $script:psadt -Destination (Join-Path $script:root "seed") 6>$null
        $packaging = [PSCustomObject]@{
            InstallArgs = $InstallArgs
            Detection   = $Detection
            Prepare     = [PSCustomObject]@{ PlaceInstaller = $true; Keep = @(); SetupFile = $null; Steps = @() }
        }
        Invoke-AlwaysBluePrepare -Packaging $packaging -Installer $Installer -DotVersion "25.01" -Source $seed.BundlePath `
            -Destination (Join-Path $script:root "Igor Pavlov\7-Zip\25_01") -Name "7-Zip" -Company "Igor Pavlov" -Sha256 ("a" * 64) `
            -Placeholders $Placeholders -Environment $script:environment -DefaultDetectionMode $seed.DefaultDetection 3>$null 6>$null
    }
}

Describe "Built-in templates" -Skip:(-not (Test-Path "C:\Users\BrideN\wrapp\modules\appease-template\Appease.ps1")) {
    BeforeEach { $script:root = New-TempRoot }
    AfterEach { Remove-Item $script:root -Recurse -Force -ErrorAction SilentlyContinue }

    It "names the templates that exist when asked for one that does not (AB4005)" {
        { New-AlwaysBlueTemplateBundle -Template "nope" -TemplatesPath $script:templates -FrameworkPath $script:framework -Destination (Join-Path $script:root "x") } |
            Should -Throw -ErrorId "AB4005*" -ExpectedMessage "*appease-exe, appease-msi, psadt-v4*"
    }

    It "takes the framework scripts from Wrapp, not from AlwaysBlue (AB4005 when Wrapp's are missing)" {
        { New-AlwaysBlueTemplateBundle -Template "appease-msi" -TemplatesPath $script:templates -FrameworkPath (Join-Path $script:root "empty") -Destination (Join-Path $script:root "x") 6>$null } |
            Should -Throw -ErrorId "AB4005*" -ExpectedMessage "*Appease.ps1*"
        $r = New-AlwaysBlueTemplateBundle -Template "appease-msi" -TemplatesPath $script:templates -FrameworkPath $script:framework -Destination (Join-Path $script:root "seed") 6>$null
        $r.DefaultDetection | Should -Be "Msi"
        foreach ($f in "Script\Config.json", "Script\InstallScript.ps1", "Script\UninstallScript.ps1", "Script\Appease.ps1", "Script\DetectScript.ps1") { Join-Path $r.BundlePath $f | Should -Exist }
        Join-Path $r.BundlePath "B" | Should -Exist
        Join-Path $r.BundlePath "template.json" | Should -Not -Exist
        (Get-FileHash (Join-Path $r.BundlePath "Script\Appease.ps1")).Hash | Should -Be (Get-FileHash (Join-Path $script:framework "Appease.ps1")).Hash
    }

    It "appease-msi: a release becomes a complete bundle - filled, routed, MSI detection, no group left as a placeholder" {
        $msi = Join-Path $script:root "7z2501-x64.msi"
        New-TestMsi -Path $msi -ProductCode "{23170F69-40C1-2702-2501-000001000000}"
        $r = Invoke-BuiltIn -Template "appease-msi" -Installer $msi -InstallArgs "" -Detection ([PSCustomObject]@{ Mode = "FromTemplate" })
        $b = $r.BundlePath
        $c = Read-Config $b
        $c.App.Company | Should -Be "Igor Pavlov"
        $c.App.Name | Should -Be "7-Zip"
        $c.App.MSIFile | Should -Be "7z2501-x64.msi"
        $c.App.DotVersion | Should -Be "25.01"
        $c.App.Version | Should -Be "25_01"
        $c.Script.Install.Tag | Should -Be "7-Zip_25_01_Install"
        $pkg = $c.Script.IntunePackager.Packages[0]
        $pkg.AppName | Should -Be "Igor Pavlov 7-Zip 25.01"
        $pkg.TenantId | Should -Be $script:tenant
        $pkg.DetectionRules[0].Type | Should -Be "MSI"                      # the template's default detection
        $pkg.DetectionRules[0].ProductCode | Should -Be "{23170F69-40C1-2702-2501-000001000000}"
        @($pkg.Assignments).Count | Should -Be 0                             # no evaluation group: dropped, not "{{EvalGroup}}"
        $c.IntuneTenant.$($script:tenant).ClientID | Should -Be "11111111-2222-3333-4444-555555555555"
        $c.Domain."corp.example".AppFolder | Should -Be "Igor Pavlov\7-Zip"
        Join-Path $b "B\7z2501-x64.msi" | Should -Exist
        # The Wrapp GUI's shortcuts, which a built-in template does not carry.
        Read-LnkArguments (Join-Path $b "Shortcuts\Install.lnk") | Should -BeExactly '-noexit -ExecutionPolicy Bypass -command "&..\Script\InstallScript.ps1"'
        Read-LnkArguments (Join-Path $b "Shortcuts\Uninstall.lnk") | Should -BeExactly '-noexit -ExecutionPolicy Bypass -command "&..\Script\UninstallScript.ps1"'
        # Wrapp's endpoint folder, not an empty string, in the framework script AlwaysBlue copied.
        (Get-Content (Join-Path $b "Script\Appease.ps1") -Raw) | Should -Match ([regex]::Escape('$TagFolder = "C:\Wrapp\Tag"'))
        # An empty InstallArgs is filled as no arguments; the uninstall knobs fall back inside the script.
        (Get-Content (Join-Path $b "Script\InstallScript.ps1") -Raw) | Should -Match ([regex]::Escape('$ExtraArgs = ""'))
        (Get-Content (Join-Path $b "Script\InstallScript.ps1") -Raw) | Should -Not -Match "\{\{\w+\}\}"   # no token left; the guards keep their wildcard text
    }

    It "appease-msi: the next release, upgraded from the last version's bundle, detects the new MSI's ProductCode" {
        $msi = Join-Path $script:root "7z2501-x64.msi"
        New-TestMsi -Path $msi -ProductCode "{23170F69-40C1-2702-2501-000001000000}"
        $first = Invoke-BuiltIn -Template "appease-msi" -Installer $msi -InstallArgs "" -Detection ([PSCustomObject]@{ Mode = "FromTemplate" })
        $msi2 = Join-Path $script:root "7z2605-x64.msi"
        New-TestMsi -Path $msi2 -ProductCode "{23170F69-40C1-2702-2605-000001000000}"
        $packaging = [PSCustomObject]@{ InstallArgs = ""; Detection = [PSCustomObject]@{ Mode = "FromTemplate" }; Prepare = [PSCustomObject]@{ PlaceInstaller = $true; Keep = @(); SetupFile = $null; Steps = @() } }
        # The way the stage calls it from the second release on: from the previous bundle, the template named, not reassembled.
        $second = Invoke-AlwaysBluePrepare -Packaging $packaging -Installer $msi2 -DotVersion "26.05" -Source $first.BundlePath -Previous $first.BundlePath `
            -Destination (Join-Path $script:root "bundles\26_05") -Name "7-Zip" -Company "Igor Pavlov" -Sha256 ("b" * 64) `
            -Environment $script:environment -BuiltInTemplate "appease-msi" -TemplatesPath $script:templates 3>$null 6>$null
        $pkg = (Read-Config $second.BundlePath).Script.IntunePackager.Packages[0]
        $pkg.DetectionRules[0].Type | Should -Be "MSI"
        $pkg.DetectionRules[0].ProductCode | Should -Be "{23170F69-40C1-2702-2605-000001000000}"
        $pkg.AppName | Should -Be "Igor Pavlov 7-Zip 26.05"
        Join-Path $second.BundlePath "B\7z2605-x64.msi" | Should -Exist
        Join-Path $second.BundlePath "B\7z2501-x64.msi" | Should -Not -Exist
    }

    It "appease-msi with an evaluation group keeps the assignment, filled" {
        $msi = Join-Path $script:root "7z2501-x64.msi"
        New-TestMsi -Path $msi -ProductCode "{23170F69-40C1-2702-2501-000001000000}"
        $r = Invoke-BuiltIn -Template "appease-msi" -Installer $msi -InstallArgs "REBOOT=ReallySuppress" -Detection $null -Placeholders @{ EvalGroup = "AB-Eval-7zip" }
        $c = Read-Config $r.BundlePath
        $c.Script.IntunePackager.Packages[0].Assignments[0].GroupID | Should -Be "AB-Eval-7zip"
        (Get-Content (Join-Path $r.BundlePath "Script\InstallScript.ps1") -Raw) | Should -Match 'ExtraArgs = "REBOOT=ReallySuppress"'
    }

    It "appease-exe: installs with the policy's silent switch and detects by file version" {
        $exe = Join-Path $script:root "npp.8.9.8.Installer.x64.exe"
        [System.IO.File]::WriteAllText($exe, "MZ not really", [System.Text.UTF8Encoding]::new($false))
        $r = Invoke-BuiltIn -Template "appease-exe" -Installer $exe -InstallArgs "/S" -Detection ([PSCustomObject]@{ Mode = "FileVersion"; Path = '%ProgramFiles%\Notepad++\notepad++.exe' })
        $c = Read-Config $r.BundlePath
        $c.App.EXEFile | Should -Be "npp.8.9.8.Installer.x64.exe"
        $c.App.MSIFile | Should -Be ""
        $c.Script.Detect.Tests[0].Path | Should -Be '$(${Env:ProgramFiles})\Notepad++\notepad++.exe'
        @($c.Script.IntunePackager.Packages[0].DetectionRules).Count | Should -Be 0
        (Get-Content (Join-Path $r.BundlePath "Script\InstallScript.ps1") -Raw) | Should -Match 'InstallArgs = "/S"'
    }

    Context "psadt-v4" -Skip:(-not (Test-Path "C:\Users\BrideN\wrapp\modules\psadt-template\Invoke-AppDeployToolkit.ps1")) {
        It "needs Wrapp's PSADT scaffold (AB4005 without it) and lays the bundle out the way the Wrapp GUI does" {
            { New-AlwaysBlueTemplateBundle -Template "psadt-v4" -TemplatesPath $script:templates -FrameworkPath $script:framework -Destination (Join-Path $script:root "x") 6>$null } |
                Should -Throw -ErrorId "AB4005*" -ExpectedMessage "*WrappPsadtFrameworkPath*"
            { New-AlwaysBlueTemplateBundle -Template "psadt-v4" -TemplatesPath $script:templates -FrameworkPath $script:framework -PsadtFrameworkPath (Join-Path $script:root "empty") -Destination (Join-Path $script:root "x") 6>$null } |
                Should -Throw -ErrorId "AB4005*"
            $r = New-AlwaysBlueTemplateBundle -Template "psadt-v4" -TemplatesPath $script:templates -FrameworkPath $script:framework -PsadtFrameworkPath $script:psadt -Destination (Join-Path $script:root "seed") 6>$null
            $r.Framework | Should -Be "PSADT"
            $r.DefaultDetection | Should -Be "Msi"
            # Wrapp's PSADT bundle: Script\Config.json + DetectScript.ps1, Files\ for the installer, the toolkit beside Invoke-AppDeployToolkit.ps1 at the root.
            foreach ($f in "Script\Config.json", "Script\DetectScript.ps1", "Invoke-AppDeployToolkit.ps1", "Invoke-AppDeployToolkit.exe", "PSAppDeployToolkit\PSAppDeployToolkit.psd1", "PSAppDeployToolkit.Extensions\PSAppDeployToolkit.Extensions.psm1", "Config\config.psd1", "Strings\strings.psd1", "Assets\AppIcon.png") { Join-Path $r.BundlePath $f | Should -Exist }
            foreach ($d in "Files", "Shortcuts", "SupportFiles") { Join-Path $r.BundlePath $d | Should -Exist }
            Join-Path $r.BundlePath "B" | Should -Not -Exist
            Join-Path $r.BundlePath "Script\InstallScript.ps1" | Should -Not -Exist
            Join-Path $r.BundlePath "Files\Add Setup Files Here.txt" | Should -Not -Exist   # the scaffold's Files\ placeholder stays out
            # AlwaysBlue's deploy script, not the scaffold's empty one.
            (Get-Content (Join-Path $r.BundlePath "Invoke-AppDeployToolkit.ps1") -Raw) | Should -Match "psadt-v4"
            (Test-AlwaysBlueBundle -Path $r.BundlePath).Framework | Should -Be "PSADT"
            (Test-AlwaysBlueBundle -Path $r.BundlePath).IsFillable | Should -BeTrue
        }

        It "a release from an MSI puts the installer in Files\ and fills Invoke-AppDeployToolkit.ps1 completely" {
            $msi = Join-Path $script:root "7z2501-x64.msi"
            New-TestMsi -Path $msi -ProductCode "{23170F69-40C1-2702-2501-000001000000}"
            $r = Invoke-BuiltIn -Template "psadt-v4" -Installer $msi -InstallArgs "ALLUSERS=1" -Detection ([PSCustomObject]@{ Mode = "FromTemplate" }) -Placeholders @{ EvalGroup = "AB-Eval-7zip" }
            $b = $r.BundlePath
            $r.BinaryDir | Should -Be (Join-Path $b "Files")
            Join-Path $b "Files\7z2501-x64.msi" | Should -Exist
            Join-Path $b "B" | Should -Not -Exist
            Read-LnkArguments (Join-Path $b "Shortcuts\Install.lnk") | Should -BeExactly '-ExecutionPolicy Bypass -Command "& ''..\Invoke-AppDeployToolkit.exe'' -DeploymentType Install -DeployMode Silent"'
            Read-LnkArguments (Join-Path $b "Shortcuts\Uninstall.lnk") | Should -BeExactly '-ExecutionPolicy Bypass -Command "& ''..\Invoke-AppDeployToolkit.exe'' -DeploymentType Uninstall -DeployMode Silent"'
            $c = Read-Config $b
            $c.App.ScriptFramework | Should -Be "PSADT"
            $c.App.MSIFile | Should -Be "7z2501-x64.msi"
            $c.App.EXEFile | Should -Be ""
            $c.App.Version | Should -Be "25_01"
            $pkg = $c.Script.IntunePackager.Packages[0]
            $pkg.InstallCommand | Should -Be "Invoke-AppDeployToolkit.exe -DeploymentType Install -DeployMode Silent"
            $pkg.DetectionRules[0].Type | Should -Be "MSI"
            $pkg.DetectionRules[0].ProductCode | Should -Be "{23170F69-40C1-2702-2501-000001000000}"
            $pkg.Assignments[0].GroupID | Should -Be "AB-Eval-7zip"
            $deploy = Get-Content (Join-Path $b "Invoke-AppDeployToolkit.ps1") -Raw
            $deploy | Should -Not -Match "\{\{\w+\}\}"
            $deploy | Should -Match ([regex]::Escape("AppVendor = 'Igor Pavlov'"))
            $deploy | Should -Match ([regex]::Escape("AppName = '7-Zip'"))
            $deploy | Should -Match ([regex]::Escape("AppVersion = '25.01'"))
            $deploy | Should -Match ([regex]::Escape("`$abMsiFile = '7z2501-x64.msi'"))
            $deploy | Should -Match ([regex]::Escape("`$abExeFile = ''"))
            $deploy | Should -Match ([regex]::Escape("`$abInstallArgs = 'ALLUSERS=1'"))
            (Test-AlwaysBlueBundle -Path $b).AllPlaceholders | Should -BeNullOrEmpty
            # The deploy script still parses after the fill.
            $tokens = $null; $errors = $null
            [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $b "Invoke-AppDeployToolkit.ps1"), [ref]$tokens, [ref]$errors) | Out-Null
            $errors.Count | Should -Be 0
            # ... and Wrapp's own validation accepts the PSADT bundle (one copy of the toolkit per test is slow enough).
            if (Test-Path $script:wrappPsd1) {
                $wasLoaded = $null -ne (Get-Module -Name "Wrapp.Packager")
                Import-Module $script:wrappPsd1 -Force -ErrorAction Stop 3>$null
                try {
                    $v = Test-WrappConfig -Config $c -ScriptType "IntunePackager"
                    @($v.Errors) | Should -BeNullOrEmpty
                    $v.IsValid | Should -BeTrue
                }
                finally { if (-not $wasLoaded) { Remove-Module -Name "Wrapp.Packager" -Force -ErrorAction SilentlyContinue } }
            }
        }

        It "a release from an EXE keeps the template's detection instead of forcing Msi" {
            $exe = Join-Path $script:root "npp.8.9.8.Installer.x64.exe"
            [System.IO.File]::WriteAllText($exe, "MZ not really", [System.Text.UTF8Encoding]::new($false))
            $r = Invoke-BuiltIn -Template "psadt-v4" -Installer $exe -InstallArgs "/S" -Detection ([PSCustomObject]@{ Mode = "FromTemplate" })
            $c = Read-Config $r.BundlePath
            $c.App.EXEFile | Should -Be "npp.8.9.8.Installer.x64.exe"
            $c.App.MSIFile | Should -Be ""
            @($c.Script.IntunePackager.Packages[0].DetectionRules).Count | Should -Be 0
            Join-Path $r.BundlePath "Files\npp.8.9.8.Installer.x64.exe" | Should -Exist
            (Get-Content (Join-Path $r.BundlePath "Invoke-AppDeployToolkit.ps1") -Raw) | Should -Match ([regex]::Escape("`$abExeFile = 'npp.8.9.8.Installer.x64.exe'"))
        }

    }

    It "produces bundles Wrapp's Test-WrappConfig accepts" -Skip:(-not (Test-Path "C:\Users\BrideN\wrapp\modules\Wrapp.Packager\Wrapp.Packager.psd1")) {
        $msi = Join-Path $script:root "7z2501-x64.msi"
        New-TestMsi -Path $msi -ProductCode "{23170F69-40C1-2702-2501-000001000000}"
        $r = Invoke-BuiltIn -Template "appease-msi" -Installer $msi -InstallArgs "" -Detection $null -Placeholders @{ EvalGroup = "AB-Eval-7zip" }
        $wasLoaded = $null -ne (Get-Module -Name "Wrapp.Packager")
        Import-Module $script:wrappPsd1 -Force -ErrorAction Stop 3>$null
        try {
            $v = Test-WrappConfig -Config (Read-Config $r.BundlePath) -ScriptType "IntunePackager"
            @($v.Errors) | Should -BeNullOrEmpty
            $v.IsValid | Should -BeTrue
        }
        finally { if (-not $wasLoaded) { Remove-Module -Name "Wrapp.Packager" -Force -ErrorAction SilentlyContinue } }
    }
}
