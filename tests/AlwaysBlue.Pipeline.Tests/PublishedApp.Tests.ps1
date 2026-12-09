BeforeAll {
    . (Join-Path $PSScriptRoot "Fixture.ps1")
    # Stand-ins for the IntuneWin32App / Wrapp.Packager cmdlets the read-back and undo use; the tests Mock them.
    function global:Get-IntuneWin32App { [CmdletBinding()] param([string] $ID, [string] $DisplayName) }
    function global:Test-AccessToken { [CmdletBinding()] param() $false }
    function global:Remove-IntuneWin32AppSafe { [CmdletBinding(SupportsShouldProcess = $true)] param([string] $AppId, [string] $DisplayName) }
    function global:Remove-IntuneWin32AppAssignmentGroup { [CmdletBinding()] param([string] $ID, [string] $GroupID) }
    function global:Remove-IntuneWin32AppAssignment { [CmdletBinding()] param([string] $ID) }
    function global:Connect-WrappIntune { [CmdletBinding()] param([string] $TenantID, [string] $ClientID, [string] $AuthFlow, [securestring] $ClientSecret, [string] $CertThumbprint) }

    $script:tenant = "00000000-0000-0000-0000-000000000001"
    $script:lineage = "3b6c9d2a-8e41-4f7b-a5c3-1d2e3f4a5b62"
    $script:tenants = @(@{ Key = $script:tenant; Name = "Test"; AuthFlow = "ClientSecret"; ClientId = "cid-1"; ClientSecret = "secret:AB_PUBLISHED_TEST" })
    $script:secrets = @{ Provider = "Environment" }

    function New-WrappNotes ([string] $Version, [string] $Id = $script:lineage, [string] $Note = "") {
        $inner = [ordered]@{ AlwaysBlueId = $Id; AlwaysBlueVersion = $Version }
        if ($Note) { $inner["Note"] = $Note }
        ([ordered]@{ CreatedBy = "tech using Wrapp.Packager"; Guid = "{23170F69-40C1-2702-2409-000001000000}"; Date = "2026-09-01"; Note = ($inner | ConvertTo-Json -Compress) }) | ConvertTo-Json -Compress
    }
    function Reset-Tenant {
        $global:AbApps = @{
            "app-1" = [PSCustomObject]@{ id = "app-1"; displayName = "7-Zip 24.09"; displayVersion = "24.09"; notes = (New-WrappNotes "24.09"); committedContentVersion = "1"; createdDateTime = "2026-09-01T10:00:00Z"; lastModifiedDateTime = "2026-09-01T10:05:00Z"; publishingState = "published" }
            "app-2" = [PSCustomObject]@{ id = "app-2"; displayName = "7-Zip 25.01"; displayVersion = "25.01"; notes = (New-WrappNotes "25.01"); committedContentVersion = "2"; createdDateTime = "2026-10-01T10:00:00Z"; lastModifiedDateTime = "2026-10-01T10:05:00Z"; publishingState = "published" }
            "app-3" = [PSCustomObject]@{ id = "app-3"; displayName = "Other app"; displayVersion = "1.0"; notes = (New-WrappNotes "1.0" "99999999-9999-9999-9999-999999999999"); committedContentVersion = "1"; createdDateTime = "2026-08-01T10:00:00Z"; publishingState = "published" }
            "app-4" = [PSCustomObject]@{ id = "app-4"; displayName = "Hand made"; displayVersion = "1.0"; notes = "free text, not JSON"; committedContentVersion = "1"; createdDateTime = "2026-08-01T10:00:00Z"; publishingState = "published" }
        }
        $global:AbAssignments = @{
            "app-1" = @([PSCustomObject]@{ id = "asg-1"; intent = "available"; target = [PSCustomObject]@{ "@odata.type" = "#microsoft.graph.groupAssignmentTarget"; groupId = "grp-eval" } })
            "app-2" = @(
                [PSCustomObject]@{ id = "asg-2"; intent = "available"; target = [PSCustomObject]@{ "@odata.type" = "#microsoft.graph.groupAssignmentTarget"; groupId = "grp-eval" } },
                [PSCustomObject]@{ id = "asg-3"; intent = "required"; target = [PSCustomObject]@{ "@odata.type" = "#microsoft.graph.groupAssignmentTarget"; groupId = "grp-prod" } }
            )
            "app-3" = @()
            "app-4" = @()
        }
        $global:AbTokenRequests = 0
    }

    # One Invoke-RestMethod for everything: the token endpoint, the Win32 app listing, assignments and group lookups.
    function global:Invoke-AbFakeGraph ($Uri) {
        $u = [string]$Uri
        switch -Regex ($u) {
            "login\.microsoftonline\.com" { $global:AbTokenRequests++; return [PSCustomObject]@{ access_token = "tok"; expires_in = 3600; token_type = "Bearer" } }
            "mobileApps/([^/]+)/assignments" { return [PSCustomObject]@{ value = @($global:AbAssignments[$Matches[1]]) } }
            "mobileApps\?" { return [PSCustomObject]@{ value = @($global:AbApps.Values | ForEach-Object { [PSCustomObject]@{ id = $_.id; displayName = $_.displayName; notes = $_.notes } }) } }
            "groups\?" { if ($u -match "AB-Eval|grp-eval") { return [PSCustomObject]@{ value = @([PSCustomObject]@{ id = "grp-eval"; displayName = "AB-Eval" }) } } else { return [PSCustomObject]@{ value = @() } } }
            default { throw "unexpected request: $u" }
        }
    }
}

AfterAll {
    foreach ($f in @("Get-IntuneWin32App", "Test-AccessToken", "Remove-IntuneWin32AppSafe", "Remove-IntuneWin32AppAssignmentGroup", "Remove-IntuneWin32AppAssignment", "Connect-WrappIntune", "Invoke-AbFakeGraph")) {
        Remove-Item -Path "function:global:$f" -ErrorAction SilentlyContinue
    }
    Remove-Variable -Name "AbApps", "AbAssignments", "AbTokenRequests" -Scope Global -ErrorAction SilentlyContinue
}

Describe "Intune read-back and undo" {
BeforeEach {
    Reset-Tenant
    $env:AB_PUBLISHED_TEST = "cs-value"
    Mock Invoke-RestMethod -ModuleName "AlwaysBlue.Pipeline" { Invoke-AbFakeGraph $Uri }
    Mock Get-IntuneWin32App -ModuleName "AlwaysBlue.Pipeline" { $global:AbApps[$ID] }
    Mock Remove-IntuneWin32AppAssignmentGroup -ModuleName "AlwaysBlue.Pipeline" { $global:AbAssignments[$ID] = @($global:AbAssignments[$ID] | Where-Object { $_.target.groupId -ne $GroupID }) }
    Mock Remove-IntuneWin32AppAssignment -ModuleName "AlwaysBlue.Pipeline" { $global:AbAssignments[$ID] = @() }
    Mock Remove-IntuneWin32AppSafe -ModuleName "AlwaysBlue.Pipeline" { $global:AbApps.Remove($AppId); $true }
    Mock Connect-WrappIntune -ModuleName "AlwaysBlue.Pipeline" { throw "Connect-WrappIntune must not be called for a tenant AlwaysBlue signs in itself" }
}

AfterEach {
    Remove-Item -Path "env:AB_PUBLISHED_TEST" -ErrorAction SilentlyContinue
    Remove-Variable -Scope Global -Name "AccessToken", "AuthenticationHeader", "AccessTokenTenantID", "WrappTokenMap" -ErrorAction SilentlyContinue
}

Describe "Get-AlwaysBluePublishedApp" {
    It "reads one app back by id: version, lineage from Wrapp's Notes, assignments with ids, content version, created time" {
        $r = Get-AlwaysBluePublishedApp -TenantId $script:tenant -AppId "app-1" -Tenants $script:tenants -Secrets $script:secrets 6>$null
        $r.Status | Should -Be "Succeeded"
        @($r.Apps).Count | Should -Be 1
        $a = $r.Apps[0]
        $a.Id | Should -Be "app-1"
        $a.TenantId | Should -Be $script:tenant
        $a.DisplayName | Should -Be "7-Zip 24.09"
        $a.Version | Should -Be "24.09"
        $a.AlwaysBlueId | Should -Be $script:lineage
        $a.AlwaysBlueVersion | Should -Be "24.09"
        $a.Notes.CreatedBy | Should -Be "tech using Wrapp.Packager"
        @($a.Assignments).Count | Should -Be 1
        $a.Assignments[0].Id | Should -Be "asg-1"
        $a.Assignments[0].GroupId | Should -Be "grp-eval"
        $a.Assignments[0].Intent | Should -Be "available"
        $a.Assignments[0].Type | Should -Be "groupAssignmentTarget"
        $a.ContentVersion | Should -Be "1"
        $a.CreatedDateTime | Should -Be ([System.DateTime]::new(2026, 9, 1, 10, 0, 0, [System.DateTimeKind]::Utc))
        $a.PublishingState | Should -Be "published"
        $global:AbTokenRequests | Should -Be 1
        # The token it acquired for itself is gone afterwards; nothing leaks into the next call or tenant.
        (Get-Variable -Scope Global -Name AccessToken -ValueOnly -ErrorAction SilentlyContinue) | Should -BeNullOrEmpty
        Should -Invoke Connect-WrappIntune -ModuleName "AlwaysBlue.Pipeline" -Times 0
    }

    It "finds every version of a catalog entry through the Notes lineage, and nothing else" {
        $r = Get-AlwaysBluePublishedApp -TenantId $script:tenant -AlwaysBlueId $script:lineage -Tenants $script:tenants -Secrets $script:secrets 6>$null
        @($r.Apps | ForEach-Object { $_.Id } | Sort-Object) | Should -Be @("app-1", "app-2")
        @($r.Apps | Where-Object { $_.Id -eq "app-2" }).AlwaysBlueVersion | Should -Be "25.01"
        Should -Invoke Get-IntuneWin32App -ModuleName "AlwaysBlue.Pipeline" -Times 2 -Exactly
        $none = Get-AlwaysBluePublishedApp -TenantId $script:tenant -AlwaysBlueId "55555555-5555-5555-5555-555555555555" -Tenants $script:tenants -Secrets $script:secrets 6>$null
        @($none.Apps).Count | Should -Be 0
        $none.Detail | Should -Match "no app with AlwaysBlueId"
    }

    It "an app id that is not there is AB5006; a tenant it cannot sign in to is AB9001" {
        { Get-AlwaysBluePublishedApp -TenantId $script:tenant -AppId "nope" -Tenants $script:tenants -Secrets $script:secrets 6>$null } | Should -Throw -ErrorId "AB5006*"
        { Get-AlwaysBluePublishedApp -TenantId "99999999-9999-9999-9999-999999999999" -AppId "app-1" -Tenants $script:tenants 6>$null } | Should -Throw -ErrorId "AB9001*"
    }

    It "reuses a session that is already signed in for the tenant, and lets Wrapp sign in for ClientCert" {
        Set-Variable -Scope Global -Name AccessTokenTenantID -Value $script:tenant
        Set-Variable -Scope Global -Name AccessToken -Value ([PSCustomObject]@{ ExpiresOn = [System.DateTime]::UtcNow.AddHours(1) })
        Set-Variable -Scope Global -Name AuthenticationHeader -Value @{ Authorization = "Bearer existing" }
        Mock Test-AccessToken -ModuleName "AlwaysBlue.Pipeline" { $true }
        $r = Get-AlwaysBluePublishedApp -TenantId $script:tenant -AppId "app-1" 6>$null
        $r.Apps[0].Id | Should -Be "app-1"
        $global:AbTokenRequests | Should -Be 0
        (Get-Variable -Scope Global -Name AccessTokenTenantID -ValueOnly) | Should -Be $script:tenant   # not ours to clear
        Remove-Variable -Scope Global -Name "AccessToken", "AuthenticationHeader", "AccessTokenTenantID"

        Mock Connect-WrappIntune -ModuleName "AlwaysBlue.Pipeline" {
            Set-Variable -Scope Global -Name AccessTokenTenantID -Value $TenantID
            Set-Variable -Scope Global -Name AuthenticationHeader -Value @{ Authorization = "Bearer wrapp" }
            Set-Variable -Scope Global -Name AccessToken -Value ([PSCustomObject]@{ ExpiresOn = [System.DateTime]::UtcNow.AddHours(1) })
        }
        $certTenants = @(@{ Key = $script:tenant; AuthFlow = "ClientCert"; ClientId = "cid-1"; CertThumbprint = ("B" * 40) })
        $r = Get-AlwaysBluePublishedApp -TenantId $script:tenant -AppId "app-2" -Tenants $certTenants 6>$null
        $r.Apps[0].Id | Should -Be "app-2"
        $global:AbTokenRequests | Should -Be 0
        Should -Invoke Connect-WrappIntune -ModuleName "AlwaysBlue.Pipeline" -Times 1 -ParameterFilter { $TenantID -eq $script:tenant -and $AuthFlow -eq "ClientCert" -and $ClientID -eq "cid-1" -and $CertThumbprint -eq ("B" * 40) }
    }
}

Describe "Undo-AlwaysBluePublish" {
    It "refuses (AB5004) when the app has assignments AlwaysBlue did not create, and removes nothing" {
        { Undo-AlwaysBluePublish -TenantId $script:tenant -AppId "app-2" -EvaluationGroup "AB-Eval" -Tenants $script:tenants -Secrets $script:secrets 6>$null } | Should -Throw -ErrorId "AB5004*"
        try { Undo-AlwaysBluePublish -TenantId $script:tenant -AppId "app-2" -EvaluationGroup "AB-Eval" -Tenants $script:tenants -Secrets $script:secrets 6>$null }
        catch { $_.Exception.Message | Should -Match "grp-prod"; $_.Exception.Message | Should -Match "-Force" }
        # Without an evaluation group every assignment is foreign.
        { Undo-AlwaysBluePublish -TenantId $script:tenant -AppId "app-1" -Tenants $script:tenants -Secrets $script:secrets 6>$null } | Should -Throw -ErrorId "AB5004*"
        Should -Invoke Remove-IntuneWin32AppSafe -ModuleName "AlwaysBlue.Pipeline" -Times 0
        Should -Invoke Remove-IntuneWin32AppAssignmentGroup -ModuleName "AlwaysBlue.Pipeline" -Times 0
        $global:AbApps.ContainsKey("app-2") | Should -BeTrue
    }

    It "removes the evaluation assignment (group by name), then the app through Remove-IntuneWin32AppSafe" {
        $r = Undo-AlwaysBluePublish -TenantId $script:tenant -AppId "app-1" -EvaluationGroup "AB-Eval" -Tenants $script:tenants -Secrets $script:secrets 6>$null
        $r.Status | Should -Be "Succeeded"
        @($r.Removed).Count | Should -Be 1
        $r.Removed[0].AppId | Should -Be "app-1"
        $r.Removed[0].DisplayName | Should -Be "7-Zip 24.09"
        $r.Removed[0].AssignmentsRemoved | Should -Be 1
        Should -Invoke Remove-IntuneWin32AppAssignmentGroup -ModuleName "AlwaysBlue.Pipeline" -Times 1 -ParameterFilter { $ID -eq "app-1" -and $GroupID -eq "grp-eval" }
        Should -Invoke Remove-IntuneWin32AppAssignment -ModuleName "AlwaysBlue.Pipeline" -Times 0
        Should -Invoke Remove-IntuneWin32AppSafe -ModuleName "AlwaysBlue.Pipeline" -Times 1 -ParameterFilter { $AppId -eq "app-1" -and $DisplayName -eq "7-Zip 24.09" }
        $global:AbApps.ContainsKey("app-1") | Should -BeFalse
    }

    It "-Force removes every assignment and the app; a failed removal is AB5005; an app already gone is skipped" {
        $r = Undo-AlwaysBluePublish -TenantId $script:tenant -AppId "app-2" -Force -Tenants $script:tenants -Secrets $script:secrets 6>$null
        $r.Removed[0].AssignmentsRemoved | Should -Be 2
        Should -Invoke Remove-IntuneWin32AppAssignment -ModuleName "AlwaysBlue.Pipeline" -Times 1 -ParameterFilter { $ID -eq "app-2" }

        Mock Remove-IntuneWin32AppSafe -ModuleName "AlwaysBlue.Pipeline" { $false }
        { Undo-AlwaysBluePublish -TenantId $script:tenant -AppId "app-3" -Tenants $script:tenants -Secrets $script:secrets 6>$null } | Should -Throw -ErrorId "AB5005*"

        $gone = Undo-AlwaysBluePublish -TenantId $script:tenant -AppId "nope" -Tenants $script:tenants -Secrets $script:secrets 3>$null 6>$null
        $gone.Status | Should -Be "Skipped"
        @($gone.Skipped).Count | Should -Be 1
    }

    It "-Bundle reads the ids and the evaluation group from the bundle and forgets the app in the marker" {
        $root = New-TempRoot
        try {
            $bundle = New-FixtureBundle -Root (Join-Path $root "bundle")
            $configPath = Join-Path $bundle "Script\Config.json"
            $cfg = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
            $cfg.Script.IntunePackager.Packages[0] | Add-Member -NotePropertyName "TenantId" -NotePropertyValue $script:tenant -Force
            $cfg.Script.IntunePackager.Packages[0].Assignments[0].GroupID = "grp-eval"
            [System.IO.File]::WriteAllText($configPath, ($cfg | ConvertTo-Json -Depth 20), [System.Text.UTF8Encoding]::new($false))
            $marker = [PSCustomObject]@{ App = "7zip"; AlwaysBlueId = $script:lineage; Version = "24.09"; Published = @([PSCustomObject]@{ TenantId = $script:tenant; AppName = "Igor Pavlov 7-Zip 24.09"; AppId = "app-1"; PublishedUtc = "2026-09-01T10:00:00Z" }) }
            [System.IO.File]::WriteAllText((Join-Path $bundle "Script\AlwaysBlue.json"), ($marker | ConvertTo-Json -Depth 10), [System.Text.UTF8Encoding]::new($false))

            $r = Undo-AlwaysBluePublish -Bundle $bundle -Tenants $script:tenants -Secrets $script:secrets 6>$null
            $r.Status | Should -Be "Succeeded"
            $r.Removed[0].AppId | Should -Be "app-1"
            $r.Removed[0].AppName | Should -Be "Igor Pavlov 7-Zip 24.09"
            Should -Invoke Remove-IntuneWin32AppAssignmentGroup -ModuleName "AlwaysBlue.Pipeline" -Times 1 -ParameterFilter { $GroupID -eq "grp-eval" }
            @((Get-Content (Join-Path $bundle "Script\AlwaysBlue.json") -Raw | ConvertFrom-Json).Published | Where-Object { $_ }).Count | Should -Be 0
            { Undo-AlwaysBluePublish -Bundle $bundle -Tenants $script:tenants -Secrets $script:secrets 6>$null } | Should -Throw -ErrorId "AB5006*"
        }
        finally { Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue }
    }
}

Describe "ConvertFrom-AlwaysBlueNotes" {
    It "reads the lineage nested in Wrapp's Note, at the top level, and leaves free text alone" {
        InModuleScope "AlwaysBlue.Pipeline" {
            $nested = ConvertFrom-AlwaysBlueNotes -Notes '{"CreatedBy":"t using Wrapp.Packager","Guid":"{G}","Date":"2026-09-01","Note":"{\"AlwaysBlueId\":\"id-1\",\"AlwaysBlueVersion\":\"24.09\",\"Note\":\"hello\"}"}'
            $nested.AlwaysBlueId | Should -Be "id-1"
            $nested.AlwaysBlueVersion | Should -Be "24.09"
            $nested.Note | Should -Be "hello"
            $nested.IsJson | Should -BeTrue
            $nested.Raw.Guid | Should -Be "{G}"
            $flat = ConvertFrom-AlwaysBlueNotes -Notes '{"AlwaysBlueId":"id-2","AlwaysBlueVersion":"1.0","Note":"free"}'
            $flat.AlwaysBlueId | Should -Be "id-2"
            $flat.Note | Should -Be "free"
            $wrappOnly = ConvertFrom-AlwaysBlueNotes -Notes '{"CreatedBy":"t","Guid":"{G}","Date":"2026-09-01","Note":"typed by hand"}'
            $wrappOnly.AlwaysBlueId | Should -Be ""
            $wrappOnly.Note | Should -Be "typed by hand"
            $text = ConvertFrom-AlwaysBlueNotes -Notes "just text"
            $text.IsJson | Should -BeFalse
            $text.Note | Should -Be "just text"
            (ConvertFrom-AlwaysBlueNotes -Notes "").AlwaysBlueId | Should -Be ""
            (ConvertFrom-AlwaysBlueNotes -Notes $null).Note | Should -Be ""
        }
    }
}
}
