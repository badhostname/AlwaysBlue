BeforeAll {
    . (Join-Path $PSScriptRoot "Fixture.ps1")
    # Stand-ins for the IntuneWin32App / Wrapp cmdlets Connect-AlwaysBlueIntune looks for; the tests Mock them.
    function global:Get-IntuneWin32App { [CmdletBinding()] param([string] $ID) }
    function global:Test-AccessToken { [CmdletBinding()] param() $false }
    function global:Connect-WrappIntune { [CmdletBinding()] param([string] $TenantID, [string] $ClientID, [string] $AuthFlow, [string] $CertThumbprint) }

    $script:tenant = "00000000-0000-0000-0000-000000000001"
    $script:tenants = @(@{ Key = $script:tenant; Name = "Test"; AuthFlow = "ClientSecret"; ClientId = "cid-1"; ClientSecret = "secret:AB_STORE_TEST" })
    $script:secrets = @{ Provider = "Environment" }
    $script:common = @{
        ProductId = "9wzdncrfj3pz"; DisplayName = "Company Portal"; Publisher = "Microsoft Corporation"; Description = "Intune's app"
        InformationUrl = "https://example.test/info"; PrivacyUrl = "not a url"; IconUrl = "https://store-images.example/icon"
        TenantIds = @($script:tenant); Tenants = $script:tenants; Secrets = $script:secrets
        AssignmentGroup = "AB-Eval-CompanyPortal"; AlwaysBlueId = "3b6c9d2a-8e41-4f7b-a5c3-1d2e3f4a5b62"; Version = "2026.10.5"
    }

    function Reset-StoreTenant {
        $global:AbStoreApps = [System.Collections.Generic.List[object]]::new()
        $global:AbStoreAssignments = @{}
        $global:AbWrites = [System.Collections.Generic.List[object]]::new()
    }

    # One Invoke-RestMethod for the token endpoint, the Store app listing, groups, assignments and the writes.
    function global:Invoke-AbFakeStoreGraph ($Uri, $Method, $Body) {
        $u = [string]$Uri
        if ($u -match "login\.microsoftonline\.com") { return [PSCustomObject]@{ access_token = "tok"; expires_in = 3600; token_type = "Bearer" } }
        if ("$Method" -eq "Post") {
            $json = if ($Body -is [byte[]]) { [System.Text.Encoding]::UTF8.GetString($Body) } else { [string]$Body }
            $obj = $json | ConvertFrom-Json
            $global:AbWrites.Add([PSCustomObject]@{ Uri = $u; Body = $obj })
            if ($u -match "mobileApps/([^/]+)/assignments$") {
                $global:AbStoreAssignments[$Matches[1]] = @($global:AbStoreAssignments[$Matches[1]]) + @([PSCustomObject]@{ id = "asg-new"; target = $obj.target })
                return [PSCustomObject]@{ id = "asg-new" }
            }
            if ($u -match "deviceAppManagement/mobileApps$") {
                $new = [PSCustomObject]@{ id = "store-app-1"; displayName = $obj.displayName; packageIdentifier = $obj.packageIdentifier }
                $global:AbStoreApps.Add($new)
                return $new
            }
            throw "unexpected write: $u"
        }
        switch -Regex ($u) {
            "mobileApps/([^/?]+)/assignments" { return [PSCustomObject]@{ value = @($global:AbStoreAssignments[$Matches[1]] | Where-Object { $_ }) } }
            "mobileApps\?" { return [PSCustomObject]@{ value = @($global:AbStoreApps) } }
            "groups\?" { if ($u -match "AB-Eval-CompanyPortal") { return [PSCustomObject]@{ value = @([PSCustomObject]@{ id = "11111111-2222-3333-4444-555555555555"; displayName = "AB-Eval-CompanyPortal" }) } } return [PSCustomObject]@{ value = @() } }
            default { throw "unexpected request: $u" }
        }
    }
}

AfterAll {
    foreach ($f in @("Get-IntuneWin32App", "Test-AccessToken", "Connect-WrappIntune", "Invoke-AbFakeStoreGraph")) {
        Remove-Item -Path "function:global:$f" -ErrorAction SilentlyContinue
    }
    Remove-Variable -Name "AbStoreApps", "AbStoreAssignments", "AbWrites" -Scope Global -ErrorAction SilentlyContinue
}

Describe "New-AlwaysBlueCatalogEntry for a Store app" {
    It "writes the product ID in capitals, no filter and no packaging" {
        $path = New-AlwaysBlueCatalogEntry -Name "CompanyPortal" -Provider Store -App "9wzdncrfj3pz" -CatalogPath (Join-Path $TestDrive "catalog") 6>$null
        $j = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
        $j.Source.Provider | Should -Be "Store"
        $j.Source.App | Should -BeExactly "9WZDNCRFJ3PZ"
        @($j.Source.Select.PSObject.Properties).Count | Should -Be 0
        $j.Packaging.Enabled | Should -BeFalse
    }
}

Describe "Publish-AlwaysBlueStoreApp" {
    BeforeEach {
        Reset-StoreTenant
        $env:AB_STORE_TEST = "cs-value"
        Mock Invoke-RestMethod -ModuleName "AlwaysBlue.Pipeline" { Invoke-AbFakeStoreGraph $Uri $Method $Body }
        Mock Invoke-WebRequest -ModuleName "AlwaysBlue.Pipeline" { [PSCustomObject]@{ Content = [byte[]](0x89, 0x50, 0x4E, 0x47, 1, 2, 3); Headers = @{ "Content-Type" = "application/octet-stream" } } }
        Mock Connect-WrappIntune -ModuleName "AlwaysBlue.Pipeline" { throw "Connect-WrappIntune must not be called for a tenant AlwaysBlue signs in itself" }
    }
    AfterEach { Remove-Item Env:\AB_STORE_TEST -ErrorAction SilentlyContinue }

    It "adds the Store app with its icon and lineage, then assigns it to the evaluation group" {
        $r = Publish-AlwaysBlueStoreApp @script:common -Intent required
        $r.Status | Should -Be "Succeeded"
        $r.ProductId | Should -Be "9WZDNCRFJ3PZ"
        $r.Apps.Count | Should -Be 1
        $r.Apps[0].Id | Should -Be "store-app-1"
        $r.Apps[0].Created | Should -BeTrue
        $r.Apps[0].Existing | Should -BeFalse
        $r.Apps[0].Assigned | Should -Be "11111111-2222-3333-4444-555555555555"

        $global:AbWrites.Count | Should -Be 2
        $app = $global:AbWrites[0].Body
        $app.'@odata.type' | Should -Be "#microsoft.graph.winGetApp"
        $app.packageIdentifier | Should -BeExactly "9WZDNCRFJ3PZ"
        $app.installExperience.runAsAccount | Should -Be "system"
        $app.informationUrl | Should -Be "https://example.test/info"
        $app.PSObject.Properties["privacyInformationUrl"] | Should -BeNullOrEmpty
        $app.largeIcon.type | Should -Be "image/png"
        ($app.notes | ConvertFrom-Json).AlwaysBlueVersion | Should -Be "2026.10.5"
        $assignment = $global:AbWrites[1]
        $assignment.Uri | Should -Match "mobileApps/store-app-1/assignments$"
        $assignment.Body.intent | Should -Be "required"
        $assignment.Body.target.groupId | Should -Be "11111111-2222-3333-4444-555555555555"
        $assignment.Body.settings.'@odata.type' | Should -Be "#microsoft.graph.winGetAppAssignmentSettings"
    }

    It "never adds a second app for the same product, and assigns the group only once" {
        $null = Publish-AlwaysBlueStoreApp @script:common
        $again = Publish-AlwaysBlueStoreApp @script:common
        $again.Apps[0].Existing | Should -BeTrue
        $again.Apps[0].Created | Should -BeFalse
        $again.Apps[0].Assigned | Should -BeNullOrEmpty
        $again.Detail | Should -Match "already in Intune"
        $again.Detail | Should -Match "already assigned"
        $global:AbWrites.Count | Should -Be 2
        $global:AbStoreApps.Count | Should -Be 1
    }

    It "only reads in a dry run" {
        $r = Publish-AlwaysBlueStoreApp @script:common -Validate
        $r.Validated | Should -BeTrue
        $r.Detail | Should -Match "would add Company Portal"
        $r.Detail | Should -Match "would assign it to AB-Eval-CompanyPortal"
        $global:AbWrites.Count | Should -Be 0
        Should -Invoke Invoke-WebRequest -ModuleName "AlwaysBlue.Pipeline" -Times 0 -Exactly
    }

    It "stops with AB4007 when the evaluation group does not exist, before writing anything" {
        $p = $script:common.Clone()
        $p.AssignmentGroup = "No-Such-Group"
        { Publish-AlwaysBlueStoreApp @p } | Should -Throw -ErrorId "AB4007,*" -ExpectedMessage "*No-Such-Group*"
        $global:AbWrites.Count | Should -Be 0
    }

    It "publishes without an icon when the icon cannot be downloaded" {
        Mock Invoke-WebRequest -ModuleName "AlwaysBlue.Pipeline" { throw "offline" }
        $r = Publish-AlwaysBlueStoreApp @script:common -RunAsAccount user 3>$null
        $r.Apps[0].Created | Should -BeTrue
        $global:AbWrites[0].Body.PSObject.Properties["largeIcon"] | Should -BeNullOrEmpty
        $global:AbWrites[0].Body.installExperience.runAsAccount | Should -Be "user"
    }
}
