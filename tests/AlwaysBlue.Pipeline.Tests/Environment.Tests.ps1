BeforeAll {
    . (Join-Path $PSScriptRoot "Fixture.ps1")
    $script:t1 = "00000000-0000-0000-0000-000000000001"   # already in the fixture bundle
    $script:t2 = "00000000-0000-0000-0000-000000000002"
    $script:t3 = "00000000-0000-0000-0000-000000000003"

    function Read-Config ($Bundle) { Get-Content -LiteralPath (Join-Path $Bundle "Script\Config.json") -Raw | ConvertFrom-Json }
    function Write-Config ($Bundle, $Config) { [System.IO.File]::WriteAllText((Join-Path $Bundle "Script\Config.json"), ($Config | ConvertTo-Json -Depth 30), [System.Text.UTF8Encoding]::new($false)) }

    $script:tenants = @(
        [PSCustomObject]@{ Key = $script:t1; Name = "Prod"; AuthFlow = "ClientCert"; ClientId = "11111111-aaaa-bbbb-cccc-000000000001"; CertThumbprint = ("A" * 40); Domain = "corp.example" },
        [PSCustomObject]@{ Key = $script:t2; Name = "Dev"; AuthFlow = "ClientSecret"; ClientId = "11111111-aaaa-bbbb-cccc-000000000002"; ClientSecret = "plaintext-must-never-land"; Domain = "corp.example" }
    )
    $script:sites = @([PSCustomObject]@{ Key = "PS1"; AppFolder = "PS1:\Application\AlwaysBlue"; DeploymentGroups = @("All DPs") })
    $script:domains = @([PSCustomObject]@{ Key = "lab.example"; IsDistPath = "\\lab\apps"; AppFolder = "ignored"; TagFolder = "\\lab\tag" })
}

Describe "Set-AlwaysBlueBundleEnvironment" {
    BeforeEach {
        $script:root = New-TempRoot
        # Wrapp's default layout, {Company}\{Name}\{Version}, outside every domain's isDistPath.
        $script:bundle = New-FixtureBundle -Root (Join-Path $script:root "Igor Pavlov\7-Zip\24_09")
    }
    AfterEach { Remove-Item $script:root -Recurse -Force -ErrorAction SilentlyContinue }

    It "adds what the bundle lacks in Wrapp's shape, and never writes a secret" {
        $r = Set-AlwaysBlueBundleEnvironment -Bundle $script:bundle -Tenants $script:tenants -Sites $script:sites -Domains $script:domains 6>$null
        $r.Status | Should -Be "Succeeded"
        $r.TenantsAdded | Should -Be @($script:t2)
        $r.SitesAdded | Should -Be @("PS1")
        $r.DomainsAdded | Should -Be @("lab.example")

        $c = Read-Config $script:bundle
        $dev = $c.IntuneTenant.$($script:t2)
        $dev.Name | Should -Be "Dev"
        $dev.ClientID | Should -Be "11111111-aaaa-bbbb-cccc-000000000002"
        $dev.AuthFlow | Should -Be "Interactive"      # ClientSecret is AlwaysBlue's flow: the token is injected, Wrapp sees a signed-in tenant
        $dev.ClientSecret | Should -Be ""
        $dev.Architecture | Should -Be "x64"
        (Get-Content -LiteralPath (Join-Path $script:bundle "Script\Config.json") -Raw) | Should -Not -Match "plaintext-must-never-land"
        $c.SCCMSite.PS1.DeploymentGroups | Should -Be @("All DPs")
        $c.Domain."lab.example".isDistPath | Should -Be "\\lab\apps"
        $c.Domain."lab.example".AppFolder | Should -Be "Igor Pavlov\7-Zip"    # the two folders above the bundle, whatever the input says
        @($c.Domain."lab.example".PSObject.Properties.Name) | Should -Be @("isDistPath", "AppFolder", "TagFolder")
    }

    It "keeps what the bundle's author set and only fills empty fields" {
        Set-AlwaysBlueBundleEnvironment -Bundle $script:bundle -Tenants $script:tenants 6>$null | Out-Null
        $c = Read-Config $script:bundle
        $prod = $c.IntuneTenant.$($script:t1)
        $prod.AuthFlow | Should -Be "Interactive"                       # the author's choice stays
        $prod.ClientID | Should -Be "11111111-aaaa-bbbb-cccc-000000000001" # it was missing: filled
        @($prod.Assignments).Count | Should -Be 1                          # untouched
        $c.Domain."corp.example".IsDistPath | Should -Be "\\fs\apps"
        # AppFolder is descriptive: Wrapp rewrites it from the real folder at every save, so it does too ("7-Zip" was stale).
        $c.Domain."corp.example".AppFolder | Should -Be "Igor Pavlov\7-Zip"
    }

    It "AppFolder under a domain's isDistPath is the bundle's parent relative to it, whatever the depth" {
        $dist = Join-Path $script:root "dist"
        $deep = New-FixtureBundle -Root (Join-Path $dist "Template\Ricoh\Universal_Print_Driver_PCL6\4_45_0_0")
        $domains = @([PSCustomObject]@{ Key = "lab.example"; IsDistPath = "$dist\"; TagFolder = "\\lab\tag" })
        Set-AlwaysBlueBundleEnvironment -Bundle $deep -Domains $domains 6>$null | Out-Null
        $c = Read-Config $deep
        $c.Domain."lab.example".AppFolder | Should -Be "Template\Ricoh\Universal_Print_Driver_PCL6"
        $c.Domain."corp.example".AppFolder | Should -Be "Ricoh\Universal_Print_Driver_PCL6"   # \\fs\apps is not where it is: two folders up

        $shallow = New-FixtureBundle -Root (Join-Path $dist "7-Zip\24_09")
        Set-AlwaysBlueBundleEnvironment -Bundle $shallow -Domains $domains 6>$null | Out-Null
        (Read-Config $shallow).Domain."lab.example".AppFolder | Should -Be "7-Zip"
    }

    It "AppFolder falls back to Company\Name as folder names when the bundle's path is too shallow" {
        InModuleScope AlwaysBlue.Pipeline {
            Get-AlwaysBlueDomainAppFolder -Bundle "D:\Apps\24_09" -DistributionRoot "\\lab\apps" -Company "Igor Pavlov" -Name "7-Zip" | Should -Be "Igor Pavlov\7-Zip"   # D:\ is no vendor folder
            Get-AlwaysBlueDomainAppFolder -Bundle "\\fs\packages$\7-Zip\24_09" -Company "Igor Pavlov" -Name "7-Zip" | Should -Be "Igor Pavlov\7-Zip"            # nor a share root
            Get-AlwaysBlueDomainAppFolder -Bundle "\\fs\packages$\Igor Pavlov\7-Zip\24_09" -Company "x" -Name "y" | Should -Be "Igor Pavlov\7-Zip"
            Get-AlwaysBlueDomainAppFolder -Bundle "C:\24_09" -Company " Notepad++ Team " -Name "Notepad++ a/b:c" | Should -Be "Notepad++ Team\Notepad++ abc"
            Get-AlwaysBlueDomainAppFolder -Bundle "C:\24_09" -Company "Igor Pavlov" -Name "7-Zip..x" -FolderNameSpaces "Underscores" | Should -Be "Igor_Pavlov\7-Zip_x"
            Get-AlwaysBlueDomainAppFolder -Bundle "C:\24_09" | Should -Be ""
        }
    }

    It "routes an unrouted package to the only target tenant and leaves routed ones alone" {
        Set-AlwaysBlueBundleEnvironment -Bundle $script:bundle -Tenants $script:tenants -TargetTenants $script:t1 6>$null | Out-Null
        $c = Read-Config $script:bundle
        @($c.Script.IntunePackager.Packages).Count | Should -Be 1
        $c.Script.IntunePackager.Packages[0].TenantId | Should -Be $script:t1

        # Already routed: a second pass with other targets changes nothing.
        Set-AlwaysBlueBundleEnvironment -Bundle $script:bundle -Tenants $script:tenants -TargetTenants $script:t2 6>$null | Out-Null
        (Read-Config $script:bundle).Script.IntunePackager.Packages[0].TenantId | Should -Be $script:t1
    }

    It "routes to the bundle's own tenant before the configured ones when the policy names none (the author wins)" {
        # The fixture bundle names tenant 1 (Wrapp's older layout: no TenantId on the package); alwaysblue.json adds tenant 2.
        Set-AlwaysBlueBundleEnvironment -Bundle $script:bundle -Tenants @($script:tenants[1]) 6>$null | Out-Null
        $c = Read-Config $script:bundle
        @($c.Script.IntunePackager.Packages).Count | Should -Be 1
        $c.Script.IntunePackager.Packages[0].TenantId | Should -Be $script:t1
        $c.IntuneTenant.$($script:t2).Name | Should -Be "Dev"      # still added, for policies that target it
    }

    It "copies an unrouted package once per policy target, and routes SCCM packages by their old-layout deployments" {
        # No legacy hint on the Intune side: the tenant-level assignments go, so the policy's targets decide.
        $c = Read-Config $script:bundle
        $c.IntuneTenant.$($script:t1).PSObject.Properties.Remove("Assignments")
        Write-Config $script:bundle $c
        $r = Set-AlwaysBlueBundleEnvironment -Bundle $script:bundle -Tenants $script:tenants -Sites $script:sites -TargetTenants $script:t1, $script:t3 6>$null
        $c = Read-Config $script:bundle
        $packages = @($c.Script.IntunePackager.Packages)
        $packages.Count | Should -Be 2
        $packages.TenantId | Should -Be @($script:t1, $script:t3)
        $packages[1].AppName | Should -Be $packages[0].AppName
        $packages[1].DetectionRules[0].ProductCode | Should -Be $packages[0].DetectionRules[0].ProductCode   # a full copy
        $c.Script.SCCMPackager.Packages[0].SiteCode | Should -Be "CB1"   # SCCMSite.CB1.Deployments names it
        $r.Routed.Count | Should -Be 3
    }

    It "never guesses between several tenants: no choice made, the package stays unrouted with a warning" {
        $c = Read-Config $script:bundle
        $c.IntuneTenant.$($script:t1).PSObject.Properties.Remove("Assignments")   # no legacy hint either
        $c.IntuneTenant | Add-Member -NotePropertyName $script:t3 -NotePropertyValue ([PSCustomObject]@{ Name = "Prod"; AuthFlow = "ClientCert" })
        Write-Config $script:bundle $c
        $r = Set-AlwaysBlueBundleEnvironment -Bundle $script:bundle -Tenants $script:tenants -WarningVariable warned 3>$null 6>$null
        $r.Unrouted | Should -Contain "Igor Pavlov 7-Zip 24.09"
        [System.String]::IsNullOrEmpty((Read-Config $script:bundle).Script.IntunePackager.Packages[0].TenantId) | Should -BeTrue
        ($warned -join " ") | Should -Match "Publish.Intune.Tenants"
    }

    It "makes a template bundle publishable: Publish-AlwaysBluePackage finds the routed packages" {
        function global:Invoke-WrappPackaging { param($ConfigPath, $Target, $TenantIds, $SiteCodes, $PackageNames, [switch]$Validate, $LogPath) [PSCustomObject]@{ Success = $true; TenantResults = @{}; SiteResults = @{}; Errors = @() } }
        try {
            { Publish-AlwaysBluePackage -Bundle $script:bundle -Validate 6>$null } | Should -Throw -ErrorId "AB4007*"
            Set-AlwaysBlueBundleEnvironment -Bundle $script:bundle -Tenants $script:tenants -TargetTenants $script:t1 6>$null | Out-Null
            (Publish-AlwaysBluePackage -Bundle $script:bundle -Validate 6>$null).Status | Should -Be "Succeeded"
        }
        finally { Remove-Item -Path "function:global:Invoke-WrappPackaging" -ErrorAction SilentlyContinue }
    }
}
