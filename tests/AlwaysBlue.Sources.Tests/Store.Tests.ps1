BeforeAll {
    $script:Fixtures = Join-Path -Path $PSScriptRoot -ChildPath "Fixtures\Store"
}

Describe "Get-AlwaysBlueStoreApp from saved answers" {
    It "reads a Store-only app, whose version is the day its listing was last updated" {
        $a = Get-AlwaysBlueStoreApp -ProductId 9wzdncrfj3pz -ManifestPath $script:Fixtures
        $a.PackageIdentifier | Should -BeExactly "9WZDNCRFJ3PZ"
        $a.PackageName | Should -Be "Company Portal"
        $a.Publisher | Should -Be "Microsoft Corporation"
        $a.StoreVersion | Should -Be "Unknown"
        $a.VersionSource | Should -Be "UpdateDate"
        $a.Version | Should -Be "2026.10.5"
        $a.Date | Should -Be "2026-10-05"
        $a.Type | Should -Be "msstore"
        $a.Architecture | Should -Be "neutral"
        $a.Scope | Should -Be "user"
        $a.URI | Should -BeExactly "https://apps.microsoft.com/detail/9WZDNCRFJ3PZ"
        $a.PackageFamilyName | Should -Be "Microsoft.CompanyPortal_8wekyb3d8bbwe"
        $a.PrivacyUrl | Should -Match '^http'
        $a.Description | Should -Match "Microsoft Intune helps organizations"
        $a.Source | Should -Be "Store"
    }
    It "picks a square icon of at least 300 px" {
        $a = Get-AlwaysBlueStoreApp -ProductId 9WZDNCRFJ3PZ -ManifestPath $script:Fixtures
        $a.IconUrl | Should -Match '^https://store-images\.s-microsoft\.com/'
        InModuleScope AlwaysBlue.Sources.Store {
            $images = @(
                [PSCustomObject]@{ ImageType = "logo"; Width = 50; Height = 50; Url = "https://x.example/50" }
                [PSCustomObject]@{ ImageType = "tile"; Width = 300; Height = 300; Url = "https://x.example/300" }
                [PSCustomObject]@{ ImageType = "tile"; Width = 600; Height = 600; Url = "https://x.example/600" }
                [PSCustomObject]@{ ImageType = "screenshot"; Width = 1600; Height = 900; Url = "https://x.example/shot" }
            )
            Select-AlwaysBlueStoreIcon -Images $images | Should -Be "https://x.example/300"
            Select-AlwaysBlueStoreIcon -Images $images[0] | Should -Be "https://x.example/50"
            Select-AlwaysBlueStoreIcon -Images @() | Should -BeNullOrEmpty
        }
    }
    It "takes the Store's own version for a Win32 app in the Store" {
        $a = Get-AlwaysBlueStoreApp -ProductId XP89DCGQ3K6VLD -ManifestPath $script:Fixtures
        $a.Version | Should -Be "0.102.3001.0"
        $a.VersionSource | Should -Be "Store"
        $a.PackageName | Should -Be "Microsoft PowerToys"
        $a.InstallerType | Should -Be "exe"
    }
    It "is chosen by Select-AlwaysBlueCandidate like any source" {
        $s = Get-AlwaysBlueStoreApp -ProductId 9WZDNCRFJ3PZ -ManifestPath $script:Fixtures | Select-AlwaysBlueCandidate -Select @{}
        $s.Candidate.PackageIdentifier | Should -Be "9WZDNCRFJ3PZ"
    }
    It "fails with AB2001 for a product it does not have" {
        { Get-AlwaysBlueStoreApp -ProductId 9ZZZZZZZZZZZ -ManifestPath $script:Fixtures } | Should -Throw -ErrorId "AB2001"
    }
}

Describe "Get-AlwaysBlueStoreApp over the network (mocked)" {
    It "reads both answers, and says when the product does not exist" {
        InModuleScope AlwaysBlue.Sources.Store -Parameters @{ Root = $script:Fixtures } {
            param($Root)
            Mock Invoke-AlwaysBlueStoreRequest -MockWith {
                $file = if ($Uri -match 'packageManifests/(\w+)') { Join-Path $Root "$($Matches[1]).manifest.json" } elseif ($Uri -match 'products/(\w+)') { Join-Path $Root "$($Matches[1]).product.json" }
                if (Test-Path $file) { [PSCustomObject]@{ Status = 200; Content = [System.IO.File]::ReadAllText($file) } } else { [PSCustomObject]@{ Status = 404; Content = $null } }
            }
            $a = Get-AlwaysBlueStoreApp -ProductId 9WZDNCRFJ3PZ
            $a.Version | Should -Be "2026.10.5"
            Should -Invoke Invoke-AlwaysBlueStoreRequest -Times 1 -Exactly -ParameterFilter { $Uri -eq "https://storeedgefd.dsx.mp.microsoft.com/v9.0/packageManifests/9WZDNCRFJ3PZ" }
            Should -Invoke Invoke-AlwaysBlueStoreRequest -Times 1 -Exactly -ParameterFilter { $Uri -like "*/products/9WZDNCRFJ3PZ?market=US&locale=en-us&deviceFamily=Windows.Desktop" }
            { Get-AlwaysBlueStoreApp -ProductId 9ZZZZZZZZZZZ } | Should -Throw -ErrorId "AB2001" -ExpectedMessage "*product ID*"
        }
    }
    It "publishes a Win32 app without its listing, and a Store-only app needs it for a version" {
        InModuleScope AlwaysBlue.Sources.Store -Parameters @{ Root = $script:Fixtures } {
            param($Root)
            Mock Invoke-AlwaysBlueStoreRequest -MockWith {
                if ($Uri -match 'packageManifests/(\w+)') { return [PSCustomObject]@{ Status = 200; Content = [System.IO.File]::ReadAllText((Join-Path $Root "$($Matches[1]).manifest.json")) } }
                throw (New-AlwaysBlueErrorRecord -Code "AB1001" -Message "listing unreachable")
            }
            $a = Get-AlwaysBlueStoreApp -ProductId XP89DCGQ3K6VLD -WarningAction SilentlyContinue
            $a.Version | Should -Be "0.102.3001.0"
            $a.IconUrl | Should -BeNullOrEmpty
            { Get-AlwaysBlueStoreApp -ProductId 9WZDNCRFJ3PZ -WarningAction SilentlyContinue } | Should -Throw -ErrorId "AB2004"
        }
    }
}

Describe "Store module" {
    It "exports only the documented commands" {
        (Get-Command -Module AlwaysBlue.Sources.Store).Name | Should -Be @("Get-AlwaysBlueStoreApp")
    }
}
