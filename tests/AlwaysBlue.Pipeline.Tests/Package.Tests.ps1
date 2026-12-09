BeforeAll {
    . (Join-Path $PSScriptRoot "Fixture.ps1")
    $script:wrappPsd1 = "C:\Users\BrideN\wrapp\modules\Wrapp.Packager\Wrapp.Packager.psd1"
    $script:intuneWin = Get-ChildItem -Path "C:\Users\BrideN\wrapp\modules\IntuneWin32App" -Filter "IntuneWin32App.psd1" -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName
    $script:wrappAvailable = (Test-Path $script:wrappPsd1) -and ($null -ne $script:intuneWin)
}

Describe "New-AlwaysBluePackage" {
    BeforeEach { $script:root = New-TempRoot }
    AfterEach { Remove-Item $script:root -Recurse -Force -ErrorAction SilentlyContinue }

    It "fails with AB9004 when Wrapp.Packager is not loaded" {
        if (Get-Command Test-WrappConfig -ErrorAction SilentlyContinue) { Set-ItResult -Skipped -Because "Wrapp.Packager is already loaded in this session" }
        $bundle = New-FixtureBundle -Root (Join-Path $script:root "b")
        { New-AlwaysBluePackage -Bundle $bundle -OutputPath (Join-Path $script:root "out") } | Should -Throw -ErrorId "AB9004*"
    }

    It "validates the fixture bundle through Test-WrappConfig with -Validate" {
        if (-not $script:wrappAvailable) { Set-ItResult -Skipped -Because "Wrapp.Packager is not on this machine" }
        Import-Module $script:intuneWin -Force -ErrorAction Stop
        Import-Module $script:wrappPsd1 -Force -ErrorAction Stop
        $bundle = New-FixtureBundle -Root (Join-Path $script:root "b")
        $r = New-AlwaysBluePackage -Bundle $bundle -OutputPath (Join-Path $script:root "out") -Validate 3>$null 6>$null
        $r.Status | Should -Be "Succeeded"
        $r.PackageName | Should -Be "7-Zip_24_09.intunewin"
        $r.Detail | Should -Match "validated"
    }

    It "names the file when a bundle path is too long for IntuneWinAppUtil (AB4006), instead of failing deep in the wrap" {
        if (-not $script:wrappAvailable) { Set-ItResult -Skipped -Because "Wrapp.Packager is not on this machine" }
        Import-Module $script:intuneWin -Force -ErrorAction Stop
        Import-Module $script:wrappPsd1 -Force -ErrorAction Stop
        $bundle = New-FixtureBundle -Root (Join-Path $script:root "b")
        $deep = Join-Path $bundle ("Script\Modules\" + ("SomeVendorModule\" * 12))
        $file = Join-Path $deep "Remove-SomethingWithAVeryLongCommandName.ps1"
        $file.Length | Should -BeGreaterThan 259
        [System.IO.Directory]::CreateDirectory("\\?\$deep") | Out-Null
        [System.IO.File]::WriteAllText("\\?\$file", "# deep")
        try {
            { New-AlwaysBluePackage -Bundle $bundle -OutputPath (Join-Path $script:root "out") -Validate 3>$null 6>$null } |
                Should -Throw -ErrorId "AB4006*" -ExpectedMessage "*Path too long for IntuneWinAppUtil*Remove-SomethingWithAVeryLongCommandName.ps1*"
        }
        finally { [System.IO.Directory]::Delete("\\?\$(Join-Path $bundle 'Script\Modules')", $true) }
    }
}

Describe "New-AlwaysBlueCatalogEntry" {
    BeforeEach { $script:root = New-TempRoot }
    AfterEach { Remove-Item $script:root -Recurse -Force -ErrorAction SilentlyContinue }

    It "writes a catalog entry from the template with a new id" {
        $path = New-AlwaysBlueCatalogEntry -Name "GoogleChrome" -DisplayName "Google Chrome" -Company "Google" -Select @{ Channel = "Extended"; Architecture = "x64"; Type = "zip" } -TemplateBundle "\\fs\bundles\chrome" -CatalogPath $script:root 6>$null
        $path | Should -Be (Join-Path $script:root "GoogleChrome.json")
        $e = Get-Content $path -Raw | ConvertFrom-Json
        $e.Name | Should -Be "GoogleChrome"
        $e.DisplayName | Should -Be "Google Chrome"
        $e.Enabled | Should -BeFalse
        $e.Source.App | Should -Be "GoogleChrome"
        $e.Source.Select.Channel | Should -Be "Extended"
        $e.Packaging.TemplateBundle | Should -Be "\\fs\bundles\chrome"
        $e.Packaging.Enabled | Should -BeTrue
        $e.Assignment.EvaluationGroup | Should -BeNullOrEmpty

        # Without a bundle there is nothing to package from: no example path, packaging off.
        $bare = New-AlwaysBlueCatalogEntry -Name "Bare" -CatalogPath $script:root 6>$null
        $b = Get-Content -LiteralPath $bare -Raw | ConvertFrom-Json
        $b.Packaging.TemplateBundle | Should -BeNullOrEmpty
        $b.Packaging.Enabled | Should -BeFalse
        [guid]$e.AlwaysBlueId | Should -Not -Be ([guid]::Empty)
        ([datetime]$e.Schedule.ConfiguredAt).ToUniversalTime() | Should -BeGreaterThan ([datetime]::UtcNow.AddMinutes(-5))
        $e.'$schema' | Should -Not -BeNullOrEmpty
        { New-AlwaysBlueCatalogEntry -Name "GoogleChrome" -CatalogPath $script:root 6>$null } | Should -Throw -ErrorId "AB4001*"
        { New-AlwaysBlueCatalogEntry -Name "bad name!" -CatalogPath $script:root } | Should -Throw
    }

    It "writes no filter unless one is given, and an empty one as empty" {
        # The template carries no filter of its own: a default x64/msi filter matched nothing for iZArc (x86, exe).
        $none = Get-Content -LiteralPath (New-AlwaysBlueCatalogEntry -Name "IZArc.IZArc" -Provider WinGet -App "IZArc.IZArc" -CatalogPath $script:root 6>$null) -Raw | ConvertFrom-Json
        @($none.Source.Select.PSObject.Properties).Count | Should -Be 0
        $empty = Get-Content -LiteralPath (New-AlwaysBlueCatalogEntry -Name "Empty" -Select @{} -CatalogPath $script:root 6>$null) -Raw | ConvertFrom-Json
        @($empty.Source.Select.PSObject.Properties).Count | Should -Be 0
    }

    It "writes a winget entry with the Package ID and a required hash" {
        $path = New-AlwaysBlueCatalogEntry -Name "7zip" -Provider WinGet -App "7zip.7zip" -Select @{ Architecture = "x64"; Type = "msi" } -CatalogPath $script:root 6>$null
        $e = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
        $e.Source.Provider | Should -Be "WinGet"
        $e.Source.App | Should -BeExactly "7zip.7zip"
        $e.Integrity.Sha256 | Should -Be "Required"
        $evergreen = Get-Content -LiteralPath (New-AlwaysBlueCatalogEntry -Name "Other" -CatalogPath $script:root 6>$null) -Raw | ConvertFrom-Json
        $evergreen.Integrity.Sha256 | Should -Not -Be "Required"
    }
}
