BeforeAll {
    . (Join-Path $PSScriptRoot "Fixture.ps1")

    # A 1x1 transparent PNG; a JPEG and an ICO need only their magic bytes here (nothing decodes them).
    $script:PngBytes = [System.Convert]::FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==")
    $script:JpegBytes = [byte[]](0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0xFF, 0xD9)
    $script:IcoBytes = [byte[]](0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x10, 0x10, 0x00, 0x00)

    function New-ImageFile {
        param ([string] $Path, [byte[]] $Bytes)
        $dir = [System.IO.Path]::GetDirectoryName($Path)
        if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
        [System.IO.File]::WriteAllBytes($Path, $Bytes)
        return $Path
    }

    function Read-Config { param ([string] $Bundle) Get-Content (Join-Path $Bundle "Script\Config.json") -Raw | ConvertFrom-Json }

    # The fixture's Config.json names Icon\7-Zip.png but ships no Icon folder; a template has "".
    function Set-ConfigIcon {
        param ([string] $Bundle, [string] $Value)
        Set-AlwaysBlueJsonValue -Path (Join-Path $Bundle "Script\Config.json") -JsonPath "App.IconFile" -Value $Value
    }

    function Set-Icon {
        param ([hashtable] $Params)
        InModuleScope AlwaysBlue.Pipeline -Parameters @{ p = $Params } { Set-AlwaysBlueBundleIcon @p 6>$null }
    }

    function Step { param ([hashtable] $h) [PSCustomObject]$h }
}

Describe "Set-AlwaysBlueBundleIcon" {
    BeforeEach {
        $script:root = New-TempRoot
        $script:bundle = New-FixtureBundle -Root (Join-Path $script:root "bundle")
        $script:png = New-ImageFile -Path (Join-Path $script:root "src\7zip.png") -Bytes $script:PngBytes
    }
    AfterEach { Remove-Item $script:root -Recurse -Force -ErrorAction SilentlyContinue }

    It "copies the image to Icon\<App.Name>.png and names it in Config.json with a backslash" {
        Set-ConfigIcon -Bundle $script:bundle -Value ""
        $r = Set-Icon @{ Bundle = $script:bundle; Path = $script:png }
        $r.Status | Should -Be "Succeeded"
        $r.IconFile | Should -Be "Icon\7-Zip.png"
        $r.Replaced | Should -BeFalse
        Test-Path (Join-Path $script:bundle "Icon\7-Zip.png") | Should -BeTrue
        [System.IO.File]::ReadAllBytes((Join-Path $script:bundle "Icon\7-Zip.png")) | Should -Be $script:PngBytes
        $cfg = Read-Config $script:bundle
        $cfg.App.IconFile | Should -Be "Icon\7-Zip.png"
        $cfg.App.IconUserChosen | Should -BeTrue
        # The packages' icon fields were missing: both follow the app's icon (Wrapp's default).
        $cfg.Script.IntunePackager.Packages[0].IconFile | Should -Be "Icon\7-Zip.png"
        $cfg.Script.SCCMPackager.Packages[0].Icon | Should -Be "Icon\7-Zip.png"
        # Nothing else moved.
        $cfg.App.MSIFile | Should -Be "7z2409-x64.msi"
        (Get-Content (Join-Path $script:bundle "Script\Config.json") -Raw) | Should -Not -Match "Icon\\\\\\\\7-Zip"
    }

    It "judges the image by its bytes: a cached <app>.icon that is a PNG becomes .png, a JPEG .jpg" {
        $cached = New-ImageFile -Path (Join-Path $script:root "cache\7zip.7zip.icon") -Bytes $script:PngBytes
        $r = Set-Icon @{ Bundle = $script:bundle; Path = $cached }
        $r.IconFile | Should -Be "Icon\7-Zip.png"
        Test-Path (Join-Path $script:bundle "Icon\7-Zip.png") | Should -BeTrue

        $jpeg = New-ImageFile -Path (Join-Path $script:root "cache\photo.icon") -Bytes $script:JpegBytes
        $r2 = Set-Icon @{ Bundle = $script:bundle; Path = $jpeg; Force = $true }
        $r2.IconFile | Should -Be "Icon\7-Zip.jpg"
        (Read-Config $script:bundle).App.IconFile | Should -Be "Icon\7-Zip.jpg"
    }

    It "refuses anything but PNG and JPEG with AB4004, whatever the file is called" {
        $ico = New-ImageFile -Path (Join-Path $script:root "src\app.ico") -Bytes $script:IcoBytes
        $disguised = New-ImageFile -Path (Join-Path $script:root "src\app.png") -Bytes $script:IcoBytes
        $empty = New-ImageFile -Path (Join-Path $script:root "src\empty.png") -Bytes ([byte[]]@())
        foreach ($bad in @($ico, $disguised, $empty)) {
            { Set-Icon @{ Bundle = $script:bundle; Path = $bad } } | Should -Throw -ErrorId "AB4004*"
            { Set-Icon @{ Bundle = $script:bundle; Path = $bad } } | Should -Throw -ExpectedMessage "*PNG and JPEG*"
        }
        Test-Path (Join-Path $script:bundle "Icon") | Should -BeFalse
        (Read-Config $script:bundle).App.PSObject.Properties["IconUserChosen"] | Should -BeNullOrEmpty
    }

    It "fails a missing image with AB4004" {
        { Set-Icon @{ Bundle = $script:bundle; Path = (Join-Path $script:root "nowhere.png") } } | Should -Throw -ErrorId "AB4004*"
    }

    It "keeps a package's own icon without -Force and replaces every field with it" {
        Set-ConfigIcon -Bundle $script:bundle -Value ""
        Set-AlwaysBlueJsonValue -Path (Join-Path $script:bundle "Script\Config.json") -JsonPath "Script.IntunePackager.Packages[0].IconFile" -Value "Icon\special.png"
        $null = Set-Icon @{ Bundle = $script:bundle; Path = $script:png }
        $cfg = Read-Config $script:bundle
        $cfg.App.IconFile | Should -Be "Icon\7-Zip.png"
        $cfg.Script.IntunePackager.Packages[0].IconFile | Should -Be "Icon\special.png"
        $cfg.Script.SCCMPackager.Packages[0].Icon | Should -Be "Icon\7-Zip.png"

        $r = Set-Icon @{ Bundle = $script:bundle; Path = $script:png; Force = $true }
        $r.Status | Should -Be "Succeeded"
        (Read-Config $script:bundle).Script.IntunePackager.Packages[0].IconFile | Should -Be "Icon\7-Zip.png"
    }

    It "skips a bundle that already has its icon file unless -Force" {
        New-ImageFile -Path (Join-Path $script:bundle "Icon\7-Zip.png") -Bytes $script:JpegBytes | Out-Null
        $r = Set-Icon @{ Bundle = $script:bundle; Path = $script:png }
        $r.Status | Should -Be "Skipped"
        $r.Detail | Should -Be "bundle already has Icon\7-Zip.png"
        $r.IconFile | Should -Be "Icon\7-Zip.png"
        $r.Replaced | Should -BeFalse
        [System.IO.File]::ReadAllBytes((Join-Path $script:bundle "Icon\7-Zip.png")) | Should -Be $script:JpegBytes
        (Read-Config $script:bundle).App.PSObject.Properties["IconUserChosen"] | Should -BeNullOrEmpty

        $r2 = Set-Icon @{ Bundle = $script:bundle; Path = $script:png; Force = $true }
        $r2.Status | Should -Be "Succeeded"
        $r2.Replaced | Should -BeTrue
        [System.IO.File]::ReadAllBytes((Join-Path $script:bundle "Icon\7-Zip.png")) | Should -Be $script:PngBytes
        (Read-Config $script:bundle).App.IconUserChosen | Should -BeTrue
    }

    It "replaces an icon the config names but the bundle lacks, and reports it as replaced" {
        # The fixture: App.IconFile says Icon\7-Zip.png, no such file.
        $r = Set-Icon @{ Bundle = $script:bundle; Path = $script:png }
        $r.Status | Should -Be "Succeeded"
        $r.Replaced | Should -BeTrue
        Test-Path (Join-Path $script:bundle "Icon\7-Zip.png") | Should -BeTrue
    }

    It "takes -Name as the file stem, with what a file name cannot hold replaced and spaces kept" {
        $r = Set-Icon @{ Bundle = $script:bundle; Path = $script:png; Name = 'Google Chrome: Enterprise/64' }
        $r.IconFile | Should -Be "Icon\Google Chrome_ Enterprise_64.png"
        Test-Path (Join-Path $script:bundle "Icon\Google Chrome_ Enterprise_64.png") | Should -BeTrue
    }

    It "leaves a config section the bundle lacks alone" {
        $path = Join-Path $script:bundle "Script\Config.json"
        $cfg = Get-Content $path -Raw | ConvertFrom-Json
        $cfg.Script.PSObject.Properties.Remove("SCCMPackager")
        $cfg.App.IconFile = ""
        [System.IO.File]::WriteAllText($path, ($cfg | ConvertTo-Json -Depth 50), [System.Text.UTF8Encoding]::new($false))
        $r = Set-Icon @{ Bundle = $script:bundle; Path = $script:png }
        $r.Status | Should -Be "Succeeded"
        $after = Read-Config $script:bundle
        $after.Script.PSObject.Properties["SCCMPackager"] | Should -BeNullOrEmpty
        $after.Script.IntunePackager.Packages[0].IconFile | Should -Be "Icon\7-Zip.png"
    }
}

Describe "Prepare verb SetIcon" {
    BeforeEach {
        $script:root = New-TempRoot
        $script:bundle = New-FixtureBundle -Root (Join-Path $script:root "bundle")
        Set-ConfigIcon -Bundle $script:bundle -Value ""
        $script:png = New-ImageFile -Path (Join-Path $script:root "meta\7zip.7zip.icon") -Bytes $script:PngBytes
        $script:ctx = @{ Installer = (Join-Path $script:root "x.msi"); Staging = (Join-Path $script:root "staging"); Bundle = $script:bundle; Binaries = (Join-Path $script:bundle "B"); Previous = ""; Version = "25_01"; DotVersion = "25.01"; Name = "7-Zip"; Company = "Igor Pavlov"; Sha256 = ""; CatalogDir = $script:root; Icon = $script:png }
    }
    AfterEach { Remove-Item $script:root -Recurse -Force -ErrorAction SilentlyContinue }

    It "copies {{Icon}} into the bundle and names it" {
        Invoke-AlwaysBluePrepareStep -Step (Step @{ Do = "SetIcon"; Path = "{{Icon}}" }) -Context $script:ctx 6>$null
        Test-Path (Join-Path $script:bundle "Icon\7-Zip.png") | Should -BeTrue
        $cfg = Read-Config $script:bundle
        $cfg.App.IconFile | Should -Be "Icon\7-Zip.png"
        $cfg.App.IconUserChosen | Should -BeTrue
        $cfg.Script.IntunePackager.Packages[0].IconFile | Should -Be "Icon\7-Zip.png"
    }

    It "expands placeholders in Path and Name, and resolves a relative Path under the bundle" {
        New-ImageFile -Path (Join-Path $script:bundle "Shortcuts\7-Zip.png") -Bytes $script:PngBytes | Out-Null
        Invoke-AlwaysBluePrepareStep -Step (Step @{ Do = "SetIcon"; Path = "Shortcuts/{{Name}}.png"; Name = "{{Company}} {{Name}}" }) -Context $script:ctx 6>$null
        (Read-Config $script:bundle).App.IconFile | Should -Be "Icon\Igor Pavlov 7-Zip.png"
        Test-Path (Join-Path $script:bundle "Icon\Igor Pavlov 7-Zip.png") | Should -BeTrue
    }

    It "replaces an existing icon by default and keeps it with Force false" {
        New-ImageFile -Path (Join-Path $script:bundle "Icon\7-Zip.png") -Bytes $script:JpegBytes | Out-Null
        Set-ConfigIcon -Bundle $script:bundle -Value "Icon\7-Zip.png"
        Invoke-AlwaysBluePrepareStep -Step (Step @{ Do = "SetIcon"; Path = "{{Icon}}"; Force = $false }) -Context $script:ctx 6>$null
        [System.IO.File]::ReadAllBytes((Join-Path $script:bundle "Icon\7-Zip.png")) | Should -Be $script:JpegBytes
        Invoke-AlwaysBluePrepareStep -Step (Step @{ Do = "SetIcon"; Path = "{{Icon}}" }) -Context $script:ctx 6>$null
        [System.IO.File]::ReadAllBytes((Join-Path $script:bundle "Icon\7-Zip.png")) | Should -Be $script:PngBytes
    }

    It "fails a missing image with AB4004, or warns and skips when Required is false; an empty {{Icon}} counts as missing" {
        { Invoke-AlwaysBluePrepareStep -Step (Step @{ Do = "SetIcon"; Path = "nowhere/app.png" }) -Context $script:ctx 6>$null } | Should -Throw -ErrorId "AB4004*"
        $out = @(Invoke-AlwaysBluePrepareStep -Step (Step @{ Do = "SetIcon"; Path = "nowhere/app.png"; Required = $false }) -Context $script:ctx 3>&1 6>$null)
        @($out | Where-Object { $_ -is [System.Management.Automation.WarningRecord] -and "$_" -match "skipped" }).Count | Should -Be 1

        $script:ctx["Icon"] = ""
        { Invoke-AlwaysBluePrepareStep -Step (Step @{ Do = "SetIcon"; Path = "{{Icon}}" }) -Context $script:ctx 6>$null } | Should -Throw -ErrorId "AB4004*"
        $out = @(Invoke-AlwaysBluePrepareStep -Step (Step @{ Do = "SetIcon"; Path = "{{Icon}}"; Required = $false }) -Context $script:ctx 3>&1 6>$null)
        @($out | Where-Object { $_ -is [System.Management.Automation.WarningRecord] -and "$_" -match "skipped" }).Count | Should -Be 1
        Test-Path (Join-Path $script:bundle "Icon") | Should -BeFalse
    }

    It "turns an ICO into AB4004" {
        $ico = New-ImageFile -Path (Join-Path $script:root "meta\app.ico") -Bytes $script:IcoBytes
        { Invoke-AlwaysBluePrepareStep -Step (Step @{ Do = "SetIcon"; Path = $ico }) -Context $script:ctx 6>$null } | Should -Throw -ErrorId "AB4004*"
    }
}

Describe "Invoke-AlwaysBluePrepare with an icon" {
    BeforeEach {
        $script:root = New-TempRoot
        $script:template = New-FixtureBundle -Root (Join-Path $script:root "template")
        Set-ConfigIcon -Bundle $script:template -Value ""
        $script:installer = Join-Path $script:root "7z2501-x64.msi"
        [System.IO.File]::WriteAllText($script:installer, "new installer bytes")
        $script:png = New-ImageFile -Path (Join-Path $script:root "meta\7zip.7zip.icon") -Bytes $script:PngBytes
        $script:packaging = '{ "Prepare": { "Steps": [] } }' | ConvertFrom-Json
    }
    AfterEach { Remove-Item $script:root -Recurse -Force -ErrorAction SilentlyContinue }

    It "fills a template bundle's empty icon from -IconFile and reports it" {
        $dest = Join-Path $script:root "25_01"
        $r = Invoke-AlwaysBluePrepare -Packaging $script:packaging -Installer $script:installer -DotVersion "25.01" -Source $script:template -Destination $dest -Name "7-Zip" -Company "Igor Pavlov" -IconFile $script:png -StagingPath (Join-Path $script:root "staging") 6>$null 3>$null
        $r.Status | Should -Be "Succeeded"
        $r.IconFile | Should -Be "Icon\7-Zip.png"
        Test-Path (Join-Path $dest "Icon\7-Zip.png") | Should -BeTrue
        $cfg = Read-Config $dest
        $cfg.App.IconFile | Should -Be "Icon\7-Zip.png"
        $cfg.App.IconUserChosen | Should -BeTrue
        $cfg.Script.IntunePackager.Packages[0].IconFile | Should -Be "Icon\7-Zip.png"
        $cfg.Script.SCCMPackager.Packages[0].Icon | Should -Be "Icon\7-Zip.png"
        $cfg.App.MSIFile | Should -Be "7z2501-x64.msi"
    }

    It "warns and succeeds when -IconFile names a missing file, or one that is not an image" {
        $warnings = @()
        $r = Invoke-AlwaysBluePrepare -Packaging $script:packaging -Installer $script:installer -DotVersion "25.01" -Source $script:template -Destination (Join-Path $script:root "25_01") -Name "7-Zip" -Company "Igor Pavlov" -IconFile (Join-Path $script:root "meta\missing.icon") -StagingPath (Join-Path $script:root "staging") -WarningVariable warnings 6>$null 3>$null
        $r.Status | Should -Be "Succeeded"
        $r.IconFile | Should -BeNullOrEmpty
        @($warnings | Where-Object { "$_" -match "icon file not found" }).Count | Should -Be 1
        (Read-Config (Join-Path $script:root "25_01")).App.IconFile | Should -Be ""

        $ico = New-ImageFile -Path (Join-Path $script:root "meta\app.ico") -Bytes $script:IcoBytes
        $warnings = @()
        $r2 = Invoke-AlwaysBluePrepare -Packaging $script:packaging -Installer $script:installer -DotVersion "25.02" -Source $script:template -Destination (Join-Path $script:root "25_02") -Name "7-Zip" -Company "Igor Pavlov" -IconFile $ico -StagingPath (Join-Path $script:root "staging") -WarningVariable warnings 6>$null 3>$null
        $r2.Status | Should -Be "Succeeded"
        $r2.IconFile | Should -BeNullOrEmpty
        @($warnings | Where-Object { "$_" -match "could not be set" -and "$_" -match "PNG and JPEG" }).Count | Should -Be 1
    }

    It "keeps the icon a source bundle carries unless -IconChosen, and reports what the bundle ships with" {
        New-ImageFile -Path (Join-Path $script:template "Icon\7-Zip.png") -Bytes $script:JpegBytes | Out-Null
        Set-ConfigIcon -Bundle $script:template -Value "Icon\7-Zip.png"
        $dest = Join-Path $script:root "25_01"
        $r = Invoke-AlwaysBluePrepare -Packaging $script:packaging -Installer $script:installer -DotVersion "25.01" -Source $script:template -Destination $dest -Name "7-Zip" -Company "Igor Pavlov" -IconFile $script:png -StagingPath (Join-Path $script:root "staging") 6>$null 3>$null
        $r.IconFile | Should -Be "Icon\7-Zip.png"
        [System.IO.File]::ReadAllBytes((Join-Path $dest "Icon\7-Zip.png")) | Should -Be $script:JpegBytes

        $r2 = Invoke-AlwaysBluePrepare -Packaging $script:packaging -Installer $script:installer -DotVersion "25.02" -Source $script:template -Destination (Join-Path $script:root "25_02") -Name "7-Zip" -Company "Igor Pavlov" -IconFile $script:png -IconChosen -StagingPath (Join-Path $script:root "staging") 6>$null 3>$null
        $r2.IconFile | Should -Be "Icon\7-Zip.png"
        [System.IO.File]::ReadAllBytes((Join-Path $script:root "25_02\Icon\7-Zip.png")) | Should -Be $script:PngBytes

        # No -IconFile at all: the source bundle's own icon is what ships, and it is reported.
        $r3 = Invoke-AlwaysBluePrepare -Packaging $script:packaging -Installer $script:installer -DotVersion "25.03" -Source $script:template -Destination (Join-Path $script:root "25_03") -Name "7-Zip" -Company "Igor Pavlov" -StagingPath (Join-Path $script:root "staging") 6>$null 3>$null
        $r3.IconFile | Should -Be "Icon\7-Zip.png"
    }

    It "lets a SetIcon step use {{Icon}}" {
        $packaging = '{ "Prepare": { "Steps": [ { "Do": "SetIcon", "Path": "{{Icon}}", "Name": "{{Company}} {{Name}}" } ] } }' | ConvertFrom-Json
        $dest = Join-Path $script:root "25_01"
        $r = Invoke-AlwaysBluePrepare -Packaging $packaging -Installer $script:installer -DotVersion "25.01" -Source $script:template -Destination $dest -Name "7-Zip" -Company "Igor Pavlov" -IconFile $script:png -StagingPath (Join-Path $script:root "staging") 6>$null 3>$null
        $r.StepsRun | Should -Be 1
        # The step named the icon; the stage's own pass then finds an icon in place and keeps it.
        $r.IconFile | Should -Be "Icon\Igor Pavlov 7-Zip.png"
        Test-Path (Join-Path $dest "Icon\Igor Pavlov 7-Zip.png") | Should -BeTrue
    }
}
