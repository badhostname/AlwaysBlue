function Set-AlwaysBluePublishMode {
    <#
        .SYNOPSIS
            Applies the policy's Intune publish mode to a prepared bundle's IntunePackager packages, just before Publish-AlwaysBluePackage.

        .DESCRIPTION
            Mode (the catalog's Publish.Intune.Mode), per package, by the tenant it is routed to:
            - NewVersion: a new Win32 app (UpdateMode Create). With -Supersede and the previous version's app id in that tenant
              (-PreviousAppIds), the new app supersedes it (SupersedenceType Update by default: Intune updates devices that have
              the old one; Replace uninstalls it first).
            - UpdateContent: the previous version's app gets the new content (UpdateMode UpdateContent, ExistingAppID). The first
              publication in a tenant has no previous app, so it is created (Create) instead, and says so.
            - Stage: uploaded but not assigned: the package's Assignments are emptied, and so are the old-layout tenant-level
              assignments that name it (Wrapp.Packager falls back to those when a package has none).

            Lineage: when the bundle carries Script\AlwaysBlue.json, every routed package's Notes becomes JSON with AlwaysBlueId
            and AlwaysBlueVersion (any free text the package had is kept under Note). Wrapp.Packager folds a package's Notes
            into the Note key of the JSON it writes on the Intune app (CreatedBy, Guid, Date), so the app's Notes read back as
            Wrapp's object with AlwaysBlue's inside; Get-AlwaysBluePublishedApp finds every version of a catalog entry through it.

            Previous version: when a tenant is not in -PreviousAppIds and the mode needs one (NewVersion with -Supersede, or
            UpdateContent), -LookupPrevious asks the tenant (Get-AlwaysBluePublishedApp -AlwaysBlueId) for the newest earlier
            version, best-effort: a failed lookup, or several apps for that version, logs a warning and publishes without.

            Only packages that are routed (TenantId) are touched. Returns one AlwaysBlue.Result: Mode, Packages (AppName, TenantId,
            UpdateMode, ExistingAppID, Supersedes, Notes).

        .PARAMETER PreviousAppIds
            Tenant id -> the Intune app id of the previous version published there (from AlwaysBlue's state).

        .PARAMETER LookupPrevious
            Find the previous version's app in the tenant by lineage when -PreviousAppIds does not name one (needs -Tenants /
            -Secrets / -DpapiPath to sign in, like Get-AlwaysBluePublishedApp).

        .EXAMPLE
            Set-AlwaysBluePublishMode -Bundle $b -Mode NewVersion -Supersede -PreviousAppIds @{ '00000000-...-0001' = '6f9d...' }

        .EXAMPLE
            Set-AlwaysBluePublishMode -Bundle $b -Mode UpdateContent -LookupPrevious -Tenants $cfg.Tenants
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Bundle,

        [Parameter(Mandatory = $true)]
        [ValidateSet("NewVersion", "UpdateContent", "Stage")]
        [System.String] $Mode,

        [Parameter(Mandatory = $false)]
        [System.Collections.IDictionary] $PreviousAppIds = @{},

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter] $Supersede,

        [Parameter(Mandatory = $false)]
        [ValidateSet("Update", "Replace")]
        [System.String] $SupersedenceType = "Update",

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter] $LookupPrevious,

        [Parameter(Mandatory = $false)]
        [System.Object[]] $Tenants,

        [Parameter(Mandatory = $false)]
        [System.Collections.IDictionary] $Secrets,

        [Parameter(Mandatory = $false)]
        [System.String] $DpapiPath
    )

    $config = Get-AlwaysBlueBundleConfig -Bundle $Bundle
    $intune = $config.Script.PSObject.Properties["IntunePackager"]
    $summary = [System.Collections.Generic.List[System.Object]]::new()
    $previous = @{}
    foreach ($k in @($PreviousAppIds.Keys)) { if ($PreviousAppIds[$k]) { $previous[([System.String]$k).ToLowerInvariant()] = [System.String]$PreviousAppIds[$k] } }

    $marker = Get-AlwaysBlueBundleMarker -Bundle $Bundle
    $lineageId = ""
    $lineageVersion = ""
    if ($null -ne $marker) {
        $candidateId = if ($null -ne $marker.PSObject.Properties["AlwaysBlueId"]) { [System.String]$marker.AlwaysBlueId } else { "" }
        if (-not [System.String]::IsNullOrWhiteSpace($candidateId) -and $candidateId -ne [System.Guid]::Empty.ToString()) { $lineageId = $candidateId.Trim() }
        $lineageVersion = if ($null -ne $marker.PSObject.Properties["Version"]) { [System.String]$marker.Version } else { "" }
    }
    $needsPrevious = ($Mode -eq "NewVersion" -and $Supersede) -or $Mode -eq "UpdateContent"
    $lookedUp = @{}

    if ($null -ne $intune -and $null -ne $intune.Value) {
        foreach ($pkg in @($intune.Value.Packages)) {
            if ($null -eq $pkg) { continue }
            $tenant = [System.String]$pkg.TenantId
            if ([System.String]::IsNullOrWhiteSpace($tenant)) { continue }
            $appName = [System.String]$pkg.AppName
            $tenantKey = $tenant.ToLowerInvariant()

            # The previous version's app, from the state store first, else (best-effort) from the tenant by lineage.
            if ($LookupPrevious -and $needsPrevious -and $lineageId -and -not $previous.ContainsKey($tenantKey) -and -not $lookedUp.ContainsKey($tenantKey)) {
                $lookedUp[$tenantKey] = $true
                try {
                    $found = Get-AlwaysBluePublishedApp -TenantId $tenant -AlwaysBlueId $lineageId -Tenants $Tenants -Secrets $Secrets -DpapiPath $DpapiPath
                    $earlier = @($found.Apps | Where-Object { $null -ne $_ -and [System.String]$_.AlwaysBlueVersion -ne $lineageVersion })
                    if ($earlier.Count -eq 0) {
                        Write-AlwaysBlueLog -Message "Publish mode: no earlier version of $lineageId in tenant $tenant (by Notes)"
                    }
                    else {
                        $newest = ($earlier | Sort-Object -Property @{ Expression = { if ($null -ne $_.CreatedDateTime) { $_.CreatedDateTime } else { [System.DateTime]::MinValue } } } -Descending | Select-Object -First 1).AlwaysBlueVersion
                        $candidates = @($earlier | Where-Object { [System.String]$_.AlwaysBlueVersion -eq [System.String]$newest })
                        if ($candidates.Count -eq 1) {
                            $previous[$tenantKey] = [System.String]$candidates[0].Id
                            Write-AlwaysBlueLog -Message "Publish mode: previous version $newest found in tenant $tenant by Notes: $($candidates[0].DisplayName) ($($candidates[0].Id))"
                        }
                        else {
                            Write-AlwaysBlueLog -Message "Publish mode: $($candidates.Count) apps in tenant $tenant carry version $newest of $lineageId; not guessing which one '$appName' replaces" -Level "Warn"
                        }
                    }
                }
                catch {
                    Write-AlwaysBlueLog -Message "Publish mode: the lookup of the previous version in tenant $tenant failed, publishing without it: $($_.Exception.Message)" -Level "Warn"
                }
            }
            $prev = $previous[$tenantKey]
            $updateMode = "Create"; $existing = ""; $supersedes = $null

            switch ($Mode) {
                "NewVersion" {
                    $list = @(@($pkg.Supersedence) | Where-Object { $null -ne $_ })
                    if ($Supersede -and $prev) {
                        if (-not ($list | Where-Object { [System.String]$_.TargetAppID -eq $prev })) {
                            $list += [PSCustomObject][ordered]@{ TargetAppID = $prev; SupersedenceType = $SupersedenceType }
                        }
                        $supersedes = $prev
                    }
                    $pkg | Add-Member -NotePropertyName "Supersedence" -NotePropertyValue @($list) -Force
                }
                "UpdateContent" {
                    if ($prev) { $updateMode = "UpdateContent"; $existing = $prev }
                    else { Write-AlwaysBlueLog -Message "Publish mode: '$appName' has no earlier app in tenant $tenant; this first publication creates it" }
                }
                "Stage" {
                    $pkg | Add-Member -NotePropertyName "Assignments" -NotePropertyValue @() -Force
                    $tenantEntry = $config.IntuneTenant.PSObject.Properties[$tenant]
                    if ($null -ne $tenantEntry -and $null -ne $tenantEntry.Value.PSObject.Properties["Assignments"]) {
                        $tenantEntry.Value.Assignments = @(@($tenantEntry.Value.Assignments) | Where-Object { $null -ne $_ -and [System.String]$_.AppName -ne $appName })
                    }
                }
            }
            $pkg | Add-Member -NotePropertyName "UpdateMode" -NotePropertyValue $updateMode -Force
            $pkg | Add-Member -NotePropertyName "ExistingAppID" -NotePropertyValue $existing -Force

            # Lineage in the package's Notes (Wrapp nests it under Note in the app's Notes JSON); the free text the package had is kept.
            $notes = ""
            if ($lineageId) {
                $current = ConvertFrom-AlwaysBlueNotes -Notes $(if ($null -ne $pkg.PSObject.Properties["Notes"]) { [System.String]$pkg.Notes } else { "" })
                $lineage = [ordered]@{ AlwaysBlueId = $lineageId; AlwaysBlueVersion = $lineageVersion }
                if (-not [System.String]::IsNullOrWhiteSpace($current.Note)) { $lineage["Note"] = $current.Note }
                $notes = $lineage | ConvertTo-Json -Compress
                $pkg | Add-Member -NotePropertyName "Notes" -NotePropertyValue $notes -Force
            }
            $summary.Add([PSCustomObject]@{ AppName = $appName; TenantId = $tenant; UpdateMode = $updateMode; ExistingAppID = $existing; Supersedes = $supersedes; Notes = $notes })
        }
    }

    Set-AlwaysBlueBundleConfig -Bundle $Bundle -Config $config
    $detail = if ($summary.Count -eq 0) { "no routed Intune package" } else {
        ($summary | ForEach-Object { "$($_.AppName) -> $($_.TenantId): $($_.UpdateMode)$(if ($_.ExistingAppID) { " of $($_.ExistingAppID)" })$(if ($_.Supersedes) { ", supersedes $($_.Supersedes)" })" }) -join "; "
    }
    Write-AlwaysBlueLog -Message "Publish mode $($Mode): $detail$(if ($lineageId) { " (lineage $lineageId v$lineageVersion)" })"
    New-AlwaysBlueResult -Status "Succeeded" -Detail "$Mode - $detail" -Properties @{ Mode = $Mode; Packages = $summary.ToArray(); AlwaysBlueId = $lineageId; AlwaysBlueVersion = $lineageVersion }
}
