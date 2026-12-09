BeforeAll {
    . (Join-Path $PSScriptRoot "Fixture.ps1")

    # Stand-in for Wrapp.Packager's orchestrator: the tests replace it with a Mock, the module only checks that it exists.
    function global:Invoke-WrappPackaging { param($ConfigPath, $Target, $TenantIds, $SiteCodes, $PackageNames, [switch]$Validate, $LogPath) }

    $script:tenant = "00000000-0000-0000-0000-000000000001"

    function Set-Routing {
        param([string] $Bundle, [string] $TenantId)
        $path = Join-Path $Bundle "Script\Config.json"
        $cfg = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
        foreach ($p in $cfg.Script.IntunePackager.Packages) { $p | Add-Member -NotePropertyName "TenantId" -NotePropertyValue $TenantId -Force }
        [System.IO.File]::WriteAllText($path, ($cfg | ConvertTo-Json -Depth 20), [System.Text.UTF8Encoding]::new($false))
    }

    function New-Step { param($Step, $Kind, $Package = "*", $Detail = "") [PSCustomObject]@{ _Type = "WrappStep"; Package = $Package; Step = $Step; Kind = $Kind; Detail = $Detail } }

    function Set-TenantAuthFlow {
        param([string] $Bundle, [string] $TenantId, [string] $AuthFlow)
        $path = Join-Path $Bundle "Script\Config.json"
        $cfg = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
        $cfg.IntuneTenant.$TenantId.AuthFlow = $AuthFlow
        [System.IO.File]::WriteAllText($path, ($cfg | ConvertTo-Json -Depth 20), [System.Text.UTF8Encoding]::new($false))
    }
    function Write-Marker {
        param([string] $Bundle, [string] $Version = "24.09", [string] $Id = "3b6c9d2a-8e41-4f7b-a5c3-1d2e3f4a5b62")
        $marker = [PSCustomObject]@{ App = "7zip"; AlwaysBlueId = $Id; Version = $Version; DotVersion = $Version; WrappVersion = ($Version -replace "\.", "_"); Sha256 = ""; Installer = "7z2409-x64.msi"; Source = "template"; SourceKind = "built-in"; PreparedUtc = "2026-10-01T00:00:00Z"; RunId = "r1" }
        [System.IO.File]::WriteAllText((Join-Path $Bundle "Script\AlwaysBlue.json"), ($marker | ConvertTo-Json -Depth 10), [System.Text.UTF8Encoding]::new($false))
    }
    function Get-Package ([string] $Bundle) { (Get-Content (Join-Path $Bundle "Script\Config.json") -Raw | ConvertFrom-Json).Script.IntunePackager.Packages[0] }
    $script:okAggregate = {
        $tenantResult = [PSCustomObject]@{ Success = $true; DeployedApps = @{ "Igor Pavlov 7-Zip 24.09" = [PSCustomObject]@{ id = "app-1"; displayName = "Igor Pavlov 7-Zip 24.09" } }; Collisions = @(); LogFile = "C:\Logs\7zip.log"; Errors = @() }
        [PSCustomObject]@{ Success = $true; TenantResults = @{ "00000000-0000-0000-0000-000000000001" = $tenantResult }; SiteResults = @{}; Errors = @() }
    }
}

AfterAll { Remove-Item -Path "function:global:Invoke-WrappPackaging" -ErrorAction SilentlyContinue }

Describe "Publish-AlwaysBluePackage" {
    BeforeEach {
        $script:root = New-TempRoot
        $script:bundle = New-FixtureBundle -Root (Join-Path $script:root "bundle")
    }
    AfterEach { Remove-Item $script:root -Recurse -Force -ErrorAction SilentlyContinue }

    It "refuses a bundle whose packages are routed to no tenant (AB4007), without calling the packager" {
        Mock Invoke-WrappPackaging -ModuleName "AlwaysBlue.Pipeline" { }
        { Publish-AlwaysBluePackage -Bundle $script:bundle 6>$null } | Should -Throw -ErrorId "AB4007*"
        Should -Invoke Invoke-WrappPackaging -ModuleName "AlwaysBlue.Pipeline" -Times 0
    }

    It "publishes, maps the deployed apps, logs progress and never passes the encryption keys on" {
        Set-Routing -Bundle $script:bundle -TenantId $script:tenant
        Mock Invoke-WrappPackaging -ModuleName "AlwaysBlue.Pipeline" {
            New-Step "TenantPass" "Start" "*" "Igor Pavlov 7-Zip 24.09"
            [PSCustomObject]@{ _Type = "EncryptionKeys"; AppId = "app-1"; EncryptionKey = "SECRET-KEY"; MacKey = "SECRET-MAC" }
            New-Step "AppCreation" "Success" "Igor Pavlov 7-Zip 24.09"
            $tenantResult = [PSCustomObject]@{ Success = $true; DeployedApps = @{ "Igor Pavlov 7-Zip 24.09" = [PSCustomObject]@{ id = "app-1"; displayName = "Igor Pavlov 7-Zip 24.09" } }; Collisions = @(); LogFile = "C:\Logs\7zip.log"; Errors = @() }
            [PSCustomObject]@{ Success = $true; TenantResults = @{ "00000000-0000-0000-0000-000000000001" = $tenantResult }; SiteResults = @{}; Errors = @() }
        }
        $all = @(Publish-AlwaysBluePackage -Bundle $script:bundle -InformationVariable info 6>$null)
        $all.Count | Should -Be 1
        $r = $all[0]
        $r.Status | Should -Be "Succeeded"
        $r.Apps.Count | Should -Be 1
        $r.Apps[0].Id | Should -Be "app-1"
        $r.Apps[0].TenantId | Should -Be $script:tenant
        $r.LogFiles | Should -Contain "C:\Logs\7zip.log"
        ($r | ConvertTo-Json -Depth 10) | Should -Not -Match "SECRET"
        ($info -join "`n") | Should -Match "AppCreation Success \[Igor Pavlov 7-Zip 24.09\]"
        ($info -join "`n") | Should -Not -Match "SECRET"
        Should -Invoke Invoke-WrappPackaging -ModuleName "AlwaysBlue.Pipeline" -Times 1 -ParameterFilter { $ConfigPath -like "*Script\Config.json" -and $Target -eq "Intune" -and -not $Validate }
    }

    It "passes -Validate and the filters through" {
        Set-Routing -Bundle $script:bundle -TenantId $script:tenant
        Mock Invoke-WrappPackaging -ModuleName "AlwaysBlue.Pipeline" { [PSCustomObject]@{ Success = $true; TenantResults = @{}; SiteResults = @{}; Errors = @() } }
        $r = Publish-AlwaysBluePackage -Bundle $script:bundle -Validate -TenantIds $script:tenant -PackageNames "Igor Pavlov 7-Zip 24.09" 6>$null
        $r.Validate | Should -BeTrue
        $r.Detail | Should -Match "validated"
        Should -Invoke Invoke-WrappPackaging -ModuleName "AlwaysBlue.Pipeline" -Times 1 -ParameterFilter { $Validate -and $TenantIds -contains "00000000-0000-0000-0000-000000000001" -and $PackageNames -contains "Igor Pavlov 7-Zip 24.09" }
    }

    It "treats a tenant filter that matches no routed package as nothing to publish (AB4007)" {
        Set-Routing -Bundle $script:bundle -TenantId $script:tenant
        Mock Invoke-WrappPackaging -ModuleName "AlwaysBlue.Pipeline" { }
        { Publish-AlwaysBluePackage -Bundle $script:bundle -TenantIds "11111111-1111-1111-1111-111111111111" 6>$null } | Should -Throw -ErrorId "AB4007*"
    }

    It "fails with AB5002 when a tenant pass failed on a collision, and AB5001 otherwise" {
        Set-Routing -Bundle $script:bundle -TenantId $script:tenant
        Mock Invoke-WrappPackaging -ModuleName "AlwaysBlue.Pipeline" {
            $t = [PSCustomObject]@{ Success = $false; DeployedApps = @{}; Collisions = @([PSCustomObject]@{ ExistingAppName = "7-Zip" }); LogFile = "C:\Logs\x.log"; Errors = @("Collision: 7-Zip (v24.09)") }
            [PSCustomObject]@{ Success = $false; TenantResults = @{ "00000000-0000-0000-0000-000000000001" = $t }; SiteResults = @{}; Errors = @("Tenant '00000000-0000-0000-0000-000000000001': Collision: 7-Zip (v24.09)") }
        }
        { Publish-AlwaysBluePackage -Bundle $script:bundle 6>$null } | Should -Throw -ErrorId "AB5002*"

        # A collision in one tenant and a sign-in failure in another is a failure, not "already published".
        Mock Invoke-WrappPackaging -ModuleName "AlwaysBlue.Pipeline" {
            $t = [PSCustomObject]@{ Success = $false; DeployedApps = @{}; Collisions = @([PSCustomObject]@{ ExistingAppName = "7-Zip" }); LogFile = "C:\Logs\x.log"; Errors = @("Collision: 7-Zip (v24.09)") }
            [PSCustomObject]@{ Success = $false; TenantResults = @{ "00000000-0000-0000-0000-000000000001" = $t; "00000000-0000-0000-0000-000000000002" = $null }; SiteResults = @{}; Errors = @("Collision", "AADSTS700016") }
        }
        { Publish-AlwaysBluePackage -Bundle $script:bundle 6>$null } | Should -Throw -ErrorId "AB5001*"

        Mock Invoke-WrappPackaging -ModuleName "AlwaysBlue.Pipeline" {
            [PSCustomObject]@{ Success = $false; TenantResults = @{ "00000000-0000-0000-0000-000000000001" = $null }; SiteResults = @{}; Errors = @("Tenant '00000000-0000-0000-0000-000000000001': AADSTS700016 application not found") }
        }
        { Publish-AlwaysBluePackage -Bundle $script:bundle 6>$null } | Should -Throw -ErrorId "AB5001*"
        try { Publish-AlwaysBluePackage -Bundle $script:bundle 6>$null } catch { $_.Exception.Message | Should -Match "AADSTS700016" }
    }

    It "fails with AB9004 when Wrapp.Packager is not loaded" {
        # Other test files may import the real Wrapp.Packager, so hide the command rather than delete it.
        Mock Get-Command -ModuleName "AlwaysBlue.Pipeline" -ParameterFilter { $Name -eq "Invoke-WrappPackaging" } { $null }
        { Publish-AlwaysBluePackage -Bundle $script:bundle } | Should -Throw -ErrorId "AB9004*"
    }

    Context "per-tenant authentication" {
        BeforeEach {
            Set-Routing -Bundle $script:bundle -TenantId $script:tenant
            $env:AB_PUBLISH_TEST = "cs-value"
            Mock Invoke-RestMethod -ModuleName "AlwaysBlue.Pipeline" {
                if ([string]$Uri -notmatch "login\.microsoftonline\.com/00000000-0000-0000-0000-000000000001/oauth2/v2\.0/token") { throw "unexpected request: $Uri" }
                [PSCustomObject]@{ access_token = "tok-injected"; expires_in = 3600; token_type = "Bearer" }
            }
        }
        AfterEach {
            Remove-Item -Path "env:AB_PUBLISH_TEST" -ErrorAction SilentlyContinue
            Remove-Variable -Scope Global -Name "WrappTokenMap", "AccessToken", "AuthenticationHeader", "AccessTokenTenantID", "AbSeenMap", "AbSeenConfig" -ErrorAction SilentlyContinue
        }

        It "ClientSecret: resolves the reference, injects the token per Wrapp's WrappTokenMap contract for the call only, and makes the bundle entry Interactive" {
            Set-TenantAuthFlow -Bundle $script:bundle -TenantId $script:tenant -AuthFlow "ClientSecret"
            Mock Invoke-WrappPackaging -ModuleName "AlwaysBlue.Pipeline" {
                $map = Get-Variable -Scope Global -Name WrappTokenMap -ValueOnly -ErrorAction SilentlyContinue
                Set-Variable -Scope Global -Name AbSeenMap -Value $(if ($map) { $map["00000000-0000-0000-0000-000000000001"] })
                Set-Variable -Scope Global -Name AbSeenConfig -Value (Get-Content -LiteralPath $ConfigPath -Raw | ConvertFrom-Json)
                & $script:okAggregate
            }
            $tenants = @(@{ Key = $script:tenant; Name = "Test"; AuthFlow = "ClientSecret"; ClientId = "cid-1"; CertThumbprint = ""; ClientSecret = "secret:AB_PUBLISH_TEST" })
            $r = Publish-AlwaysBluePackage -Bundle $script:bundle -Tenants $tenants -Secrets @{ Provider = "Environment"; Vault = $null; Path = $null } -InformationVariable info 6>$null
            $r.Status | Should -Be "Succeeded"
            $r.InjectedTenants | Should -Be @($script:tenant)
            $entry = Get-Variable -Scope Global -Name AbSeenMap -ValueOnly
            $entry | Should -Not -BeNullOrEmpty
            $entry.AccessToken | Should -Be "tok-injected"
            $entry.ExpiresOnUtc | Should -BeOfType [System.DateTime]
            $entry.Scopes | Should -Contain "https://graph.microsoft.com/.default"
            $entry.ClientId | Should -Be "cid-1"
            $entry.RefreshHandle | Should -BeNullOrEmpty
            $seen = Get-Variable -Scope Global -Name AbSeenConfig -ValueOnly
            $seen.IntuneTenant.$($script:tenant).AuthFlow | Should -Be "Interactive"
            $seen.IntuneTenant.$($script:tenant).ClientID | Should -Be "cid-1"
            # The map is gone after the call; the bundle and the log never carry the secret.
            (Get-Variable -Scope Global -Name WrappTokenMap -ValueOnly -ErrorAction SilentlyContinue) | Should -BeNullOrEmpty
            (Get-Content (Join-Path $script:bundle "Script\Config.json") -Raw) | Should -Not -Match "cs-value"
            (Get-Content (Join-Path $script:bundle "Script\Config.json") -Raw) | Should -Not -Match "tok-injected"
            ($info -join "`n") | Should -Not -Match "cs-value|tok-injected"
            ($info -join "`n") | Should -Match "token acquired \(ClientSecret\) and injected"
            Should -Invoke Invoke-RestMethod -ModuleName "AlwaysBlue.Pipeline" -Times 1 -Exactly
        }

        It "ClientCert stays Wrapp's: no token request, the thumbprint and client id are filled into the bundle entry" {
            Mock Invoke-WrappPackaging -ModuleName "AlwaysBlue.Pipeline" {
                Set-Variable -Scope Global -Name AbSeenMap -Value (Get-Variable -Scope Global -Name WrappTokenMap -ValueOnly -ErrorAction SilentlyContinue)
                & $script:okAggregate
            }
            $tenants = @(@{ Key = $script:tenant; AuthFlow = "ClientCert"; ClientId = "cid-1"; CertThumbprint = ("C" * 40) })
            $r = Publish-AlwaysBluePackage -Bundle $script:bundle -Tenants $tenants 6>$null
            $r.InjectedTenants | Should -BeNullOrEmpty
            (Get-Variable -Scope Global -Name AbSeenMap -ValueOnly) | Should -BeNullOrEmpty
            Should -Invoke Invoke-RestMethod -ModuleName "AlwaysBlue.Pipeline" -Times 0
            $entry = (Get-Content (Join-Path $script:bundle "Script\Config.json") -Raw | ConvertFrom-Json).IntuneTenant.$($script:tenant)
            $entry.AuthFlow | Should -Be "Interactive"   # the bundle's own value wins; Wrapp signs in from it
            $entry.CertThumbprint | Should -Be ("C" * 40)
            $entry.ClientID | Should -Be "cid-1"
        }

        It "a secret that cannot be resolved stops before Wrapp runs (AB9003) and leaves no token behind" {
            Mock Invoke-WrappPackaging -ModuleName "AlwaysBlue.Pipeline" { & $script:okAggregate }
            $tenants = @(@{ Key = $script:tenant; AuthFlow = "ClientSecret"; ClientId = "cid-1"; ClientSecret = "secret:AB_NOT_SET_ANYWHERE" })
            { Publish-AlwaysBluePackage -Bundle $script:bundle -Tenants $tenants -Secrets @{ Provider = "Environment" } 6>$null } | Should -Throw -ErrorId "AB9003*"
            Should -Invoke Invoke-WrappPackaging -ModuleName "AlwaysBlue.Pipeline" -Times 0
            (Get-Variable -Scope Global -Name WrappTokenMap -ValueOnly -ErrorAction SilentlyContinue) | Should -BeNullOrEmpty
        }

        It "records the published apps in the bundle's marker for Undo-AlwaysBluePublish -Bundle" {
            Write-Marker -Bundle $script:bundle
            Mock Invoke-WrappPackaging -ModuleName "AlwaysBlue.Pipeline" { & $script:okAggregate }
            Publish-AlwaysBluePackage -Bundle $script:bundle 6>$null | Out-Null
            $marker = Get-Content (Join-Path $script:bundle "Script\AlwaysBlue.json") -Raw | ConvertFrom-Json
            @($marker.Published).Count | Should -Be 1
            $marker.Published[0].TenantId | Should -Be $script:tenant
            $marker.Published[0].AppName | Should -Be "Igor Pavlov 7-Zip 24.09"
            $marker.Published[0].AppId | Should -Be "app-1"
            $marker.AlwaysBlueId | Should -Be "3b6c9d2a-8e41-4f7b-a5c3-1d2e3f4a5b62"   # the rest of the marker is kept
            Publish-AlwaysBluePackage -Bundle $script:bundle 6>$null | Out-Null
            @((Get-Content (Join-Path $script:bundle "Script\AlwaysBlue.json") -Raw | ConvertFrom-Json).Published).Count | Should -Be 1   # replaced, not duplicated
            Publish-AlwaysBluePackage -Bundle $script:bundle -Validate 6>$null | Out-Null
        }
    }
}

Describe "Set-AlwaysBluePublishMode" {
    BeforeEach {
        $script:root = New-TempRoot
        $script:bundle = New-FixtureBundle -Root (Join-Path $script:root "bundle")
        Set-Routing -Bundle $script:bundle -TenantId $script:tenant
        $script:prev = "6f9d3b2a-1111-2222-3333-444455556666"
    }
    AfterEach { Remove-Item $script:root -Recurse -Force -ErrorAction SilentlyContinue }

    It "NewVersion creates a new app that supersedes the previous version's, once" {
        Set-AlwaysBluePublishMode -Bundle $script:bundle -Mode NewVersion -Supersede -PreviousAppIds @{ $script:tenant = $script:prev } 6>$null | Out-Null
        $r = Set-AlwaysBluePublishMode -Bundle $script:bundle -Mode NewVersion -Supersede -PreviousAppIds @{ $script:tenant = $script:prev } 6>$null
        $pkg = (Get-Content (Join-Path $script:bundle "Script\Config.json") -Raw | ConvertFrom-Json).Script.IntunePackager.Packages[0]
        $pkg.UpdateMode | Should -Be "Create"
        @($pkg.Supersedence).Count | Should -Be 1
        $pkg.Supersedence[0].TargetAppID | Should -Be $script:prev
        $pkg.Supersedence[0].SupersedenceType | Should -Be "Update"
        $r.Packages[0].Supersedes | Should -Be $script:prev
    }

    It "NewVersion without an earlier app, or without Supersede, adds no supersedence" {
        Set-AlwaysBluePublishMode -Bundle $script:bundle -Mode NewVersion -Supersede 6>$null | Out-Null
        Set-AlwaysBluePublishMode -Bundle $script:bundle -Mode NewVersion -PreviousAppIds @{ $script:tenant = $script:prev } 6>$null | Out-Null
        @((Get-Content (Join-Path $script:bundle "Script\Config.json") -Raw | ConvertFrom-Json).Script.IntunePackager.Packages[0].Supersedence | Where-Object { $_ }).Count | Should -Be 0
    }

    It "UpdateContent updates the previous app, and creates it on the first publication" {
        $first = Set-AlwaysBluePublishMode -Bundle $script:bundle -Mode UpdateContent 6>$null
        $first.Packages[0].UpdateMode | Should -Be "Create"
        Set-AlwaysBluePublishMode -Bundle $script:bundle -Mode UpdateContent -PreviousAppIds @{ $script:tenant = $script:prev } 6>$null | Out-Null
        $pkg = (Get-Content (Join-Path $script:bundle "Script\Config.json") -Raw | ConvertFrom-Json).Script.IntunePackager.Packages[0]
        $pkg.UpdateMode | Should -Be "UpdateContent"
        $pkg.ExistingAppID | Should -Be $script:prev
    }

    It "Stage uploads without assigning: package and old-layout tenant assignments for it are emptied" {
        Set-AlwaysBluePublishMode -Bundle $script:bundle -Mode Stage 6>$null | Out-Null
        $c = Get-Content (Join-Path $script:bundle "Script\Config.json") -Raw | ConvertFrom-Json
        @($c.Script.IntunePackager.Packages[0].Assignments | Where-Object { $_ }).Count | Should -Be 0
        @($c.IntuneTenant.$($script:tenant).Assignments | Where-Object { $_ }).Count | Should -Be 0
    }

    It "writes the lineage into the package's Notes as JSON, keeps the free text under Note, and is idempotent" {
        Write-Marker -Bundle $script:bundle -Version "24.09"
        $path = Join-Path $script:bundle "Script\Config.json"
        $cfg = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
        $cfg.Script.IntunePackager.Packages[0] | Add-Member -NotePropertyName "Notes" -NotePropertyValue "typed by the technician" -Force
        [System.IO.File]::WriteAllText($path, ($cfg | ConvertTo-Json -Depth 20), [System.Text.UTF8Encoding]::new($false))

        $r = Set-AlwaysBluePublishMode -Bundle $script:bundle -Mode NewVersion 6>$null
        $r.AlwaysBlueId | Should -Be "3b6c9d2a-8e41-4f7b-a5c3-1d2e3f4a5b62"
        $notes = (Get-Package $script:bundle).Notes | ConvertFrom-Json
        $notes.AlwaysBlueId | Should -Be "3b6c9d2a-8e41-4f7b-a5c3-1d2e3f4a5b62"
        $notes.AlwaysBlueVersion | Should -Be "24.09"
        $notes.Note | Should -Be "typed by the technician"
        $r.Packages[0].Notes | Should -Be (Get-Package $script:bundle).Notes

        Set-AlwaysBluePublishMode -Bundle $script:bundle -Mode UpdateContent 6>$null | Out-Null
        $again = (Get-Package $script:bundle).Notes | ConvertFrom-Json
        $again.Note | Should -Be "typed by the technician"
        ($again.PSObject.Properties | Measure-Object).Count | Should -Be 3

        # The way Wrapp folds it into the app's Notes reads back as the same lineage.
        $onIntune = [PSCustomObject]@{ CreatedBy = "t using Wrapp.Packager"; Guid = "{G}"; Date = "2026-10-01"; Note = (Get-Package $script:bundle).Notes } | ConvertTo-Json -Compress
        InModuleScope "AlwaysBlue.Pipeline" -Parameters @{ Notes = $onIntune } {
            $parsed = ConvertFrom-AlwaysBlueNotes -Notes $Notes
            $parsed.AlwaysBlueId | Should -Be "3b6c9d2a-8e41-4f7b-a5c3-1d2e3f4a5b62"
            $parsed.AlwaysBlueVersion | Should -Be "24.09"
            $parsed.Note | Should -Be "typed by the technician"
        }
    }

    It "leaves Notes alone when the bundle has no marker" {
        Set-AlwaysBluePublishMode -Bundle $script:bundle -Mode NewVersion 6>$null | Out-Null
        $pkg = Get-Package $script:bundle
        ($null -eq $pkg.PSObject.Properties["Notes"] -or [string]::IsNullOrEmpty($pkg.Notes)) | Should -BeTrue
    }

    Context "previous version by lineage" {
        # Get-AlwaysBluePublishedApp is the module's own cmdlet, so it is mocked in module scope without a stand-in
        # (a global stub would replace the exported function for every later test file).
        BeforeEach { Write-Marker -Bundle $script:bundle -Version "26.05" }

        It "-LookupPrevious supersedes the newest earlier version found through Notes when the state knows none" {
            Mock Get-AlwaysBluePublishedApp -ModuleName "AlwaysBlue.Pipeline" {
                [PSCustomObject]@{ Status = "Succeeded"; Apps = @(
                        [PSCustomObject]@{ Id = "old-1"; DisplayName = "7-Zip 24.09"; AlwaysBlueVersion = "24.09"; CreatedDateTime = [datetime]"2026-09-01" },
                        [PSCustomObject]@{ Id = "app-1"; DisplayName = "7-Zip 25.01"; AlwaysBlueVersion = "25.01"; CreatedDateTime = [datetime]"2026-10-01" },
                        [PSCustomObject]@{ Id = "self"; DisplayName = "7-Zip 26.05"; AlwaysBlueVersion = "26.05"; CreatedDateTime = [datetime]"2026-10-20" }
                    ) }
            }
            $r = Set-AlwaysBluePublishMode -Bundle $script:bundle -Mode NewVersion -Supersede -LookupPrevious -Tenants @(@{ Key = $script:tenant; AuthFlow = "ClientCert" }) 6>$null
            $r.Packages[0].Supersedes | Should -Be "app-1"
            (Get-Package $script:bundle).Supersedence[0].TargetAppID | Should -Be "app-1"
            Should -Invoke Get-AlwaysBluePublishedApp -ModuleName "AlwaysBlue.Pipeline" -Times 1 -Exactly -ParameterFilter { $TenantId -eq $script:tenant -and $AlwaysBlueId -eq "3b6c9d2a-8e41-4f7b-a5c3-1d2e3f4a5b62" }

            # The state's answer wins over the lookup; UpdateContent uses the same fallback.
            $r2 = Set-AlwaysBluePublishMode -Bundle $script:bundle -Mode UpdateContent -LookupPrevious -PreviousAppIds @{ $script:tenant = "from-state" } 6>$null
            $r2.Packages[0].ExistingAppID | Should -Be "from-state"
            $r3 = Set-AlwaysBluePublishMode -Bundle $script:bundle -Mode UpdateContent -LookupPrevious 6>$null
            $r3.Packages[0].ExistingAppID | Should -Be "app-1"
        }

        It "is best-effort: a failed lookup, or an ambiguous one, warns and publishes without supersedence" {
            Mock Get-AlwaysBluePublishedApp -ModuleName "AlwaysBlue.Pipeline" { throw "AADSTS700016: application not found" }
            $r = Set-AlwaysBluePublishMode -Bundle $script:bundle -Mode NewVersion -Supersede -LookupPrevious -WarningVariable warn 6>$null
            $r.Packages[0].Supersedes | Should -BeNullOrEmpty
            ($warn -join "`n") | Should -Match "AADSTS700016"
            ($warn -join "`n") | Should -Match "publishing without"

            Mock Get-AlwaysBluePublishedApp -ModuleName "AlwaysBlue.Pipeline" {
                [PSCustomObject]@{ Status = "Succeeded"; Apps = @(
                        [PSCustomObject]@{ Id = "x64"; DisplayName = "7-Zip 25.01 x64"; AlwaysBlueVersion = "25.01"; CreatedDateTime = [datetime]"2026-10-01" },
                        [PSCustomObject]@{ Id = "x86"; DisplayName = "7-Zip 25.01 x86"; AlwaysBlueVersion = "25.01"; CreatedDateTime = [datetime]"2026-10-01" }
                    ) }
            }
            $r = Set-AlwaysBluePublishMode -Bundle $script:bundle -Mode NewVersion -Supersede -LookupPrevious -WarningVariable warn 6>$null
            $r.Packages[0].Supersedes | Should -BeNullOrEmpty
            ($warn -join "`n") | Should -Match "not guessing"

            # Without -LookupPrevious nothing is asked.
            Set-AlwaysBluePublishMode -Bundle $script:bundle -Mode NewVersion -Supersede 6>$null | Out-Null
            Should -Invoke Get-AlwaysBluePublishedApp -ModuleName "AlwaysBlue.Pipeline" -Times 2 -Exactly
        }
    }
}
