function Undo-AlwaysBluePublish {
    <#
        .SYNOPSIS
            Takes a published version out of Intune again: the assignment(s) AlwaysBlue created (the evaluation group), then the
            app through Wrapp.Packager's Remove-IntuneWin32AppSafe. Refuses (AB5004) when the app carries assignments AlwaysBlue
            did not create, unless -Force removes them all.

        .DESCRIPTION
            Which assignments are AlwaysBlue's: those targeting -EvaluationGroup (a group id or display name), plus - in the -Bundle
            form - every assignment the bundle's package defines (its group ids / names, AllDevices, AllUsers). Without either,
            every assignment counts as foreign, so an assigned app is only removed with -Force.

            -Bundle reads the ids from the bundle: Script\AlwaysBlue.json's Published list (what Publish-AlwaysBluePackage recorded:
            TenantId, AppName, AppId), else the packages' ExistingAppID (UpdateContent). -TenantId narrows it to one tenant.
            Removed apps are taken out of the marker's Published list.

            Signs in the way Get-AlwaysBluePublishedApp does (an existing session, an injected token, the tenant's AuthFlow from
            -Tenants). An app that is already gone is reported as skipped, not as a failure (AB5005 is a removal that failed).

        .EXAMPLE
            Undo-AlwaysBluePublish -TenantId $tid -AppId $appId -EvaluationGroup 'AB-Eval' -Tenants $cfg.Tenants

        .EXAMPLE
            Undo-AlwaysBluePublish -Bundle D:\AlwaysBlue\Work\Bundles\7zip\24.09 -Force
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false, DefaultParameterSetName = "Ids")]
    param (
        [Parameter(Mandatory = $true, ParameterSetName = "Ids")]
        [Parameter(Mandatory = $false, ParameterSetName = "Bundle")]
        [System.String] $TenantId,

        [Parameter(Mandatory = $true, ParameterSetName = "Ids")]
        [System.String] $AppId,

        [Parameter(Mandatory = $true, ParameterSetName = "Bundle")]
        [System.String] $Bundle,

        [Parameter(Mandatory = $false)]
        [System.String] $EvaluationGroup,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter] $Force,

        [Parameter(Mandatory = $false)]
        [System.Object[]] $Tenants,

        [Parameter(Mandatory = $false)]
        [System.Collections.IDictionary] $Secrets,

        [Parameter(Mandatory = $false)]
        [System.String] $DpapiPath
    )

    if (-not (Get-Command -Name "Remove-IntuneWin32AppSafe" -ErrorAction "SilentlyContinue")) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9004" -Message "Remove-IntuneWin32AppSafe is not available: import Wrapp.Packager (and IntuneWin32App) first" -Category "NotInstalled"))
    }

    # What to remove: TenantId, AppId, AppName, plus the groups / target types the bundle assigned (ours).
    $targets = [System.Collections.Generic.List[System.Object]]::new()
    $marker = $null
    if ($PSCmdlet.ParameterSetName -eq "Ids") {
        $targets.Add([PSCustomObject]@{ TenantId = $TenantId; AppId = $AppId; AppName = ""; Groups = @(); Types = @() })
    }
    else {
        $config = Get-AlwaysBlueBundleConfig -Bundle $Bundle
        $marker = Get-AlwaysBlueBundleMarker -Bundle $Bundle
        $packages = @(if ($null -ne $config.Script.PSObject.Properties["IntunePackager"] -and $null -ne $config.Script.IntunePackager) { @($config.Script.IntunePackager.Packages) | Where-Object { $null -ne $_ } })
        $published = @(if ($null -ne $marker -and $null -ne $marker.PSObject.Properties["Published"]) { @($marker.Published) | Where-Object { $null -ne $_ -and $_.AppId } })
        if ($published.Count -eq 0) {
            $published = @(foreach ($p in $packages) {
                    if ($p.TenantId -and $p.ExistingAppID -and [System.String]$p.UpdateMode -in @("Update", "UpdateContent")) {
                        [PSCustomObject]@{ TenantId = [System.String]$p.TenantId; AppName = [System.String]$p.AppName; AppId = [System.String]$p.ExistingAppID }
                    }
                })
            if ($published.Count -gt 0) { Write-AlwaysBlueLog -Message "Undo: the bundle records no publication; using the packages' ExistingAppID" -Level "Warn" }
        }
        foreach ($entry in $published) {
            if ($TenantId -and [System.String]$entry.TenantId -ne $TenantId) { continue }
            $pkg = $packages | Where-Object { [System.String]$_.AppName -eq [System.String]$entry.AppName } | Select-Object -First 1
            $groups = @(); $types = @()
            $assigned = @(if ($null -ne $pkg -and $null -ne $pkg.PSObject.Properties["Assignments"]) { @($pkg.Assignments) | Where-Object { $null -ne $_ } })
            $tenantEntry = $config.IntuneTenant.PSObject.Properties[[System.String]$entry.TenantId]
            if ($assigned.Count -eq 0 -and $null -ne $tenantEntry -and $null -ne $tenantEntry.Value.PSObject.Properties["Assignments"]) {
                $assigned = @(@($tenantEntry.Value.Assignments) | Where-Object { $null -ne $_ -and [System.String]$_.AppName -eq [System.String]$entry.AppName })
            }
            foreach ($asn in $assigned) {
                switch -Regex ([System.String]$asn.Type) {
                    "^AllDevices$" { $types += "allDevicesAssignmentTarget" }
                    "^AllUsers$" { $types += "allLicensedUsersAssignmentTarget" }
                    default { if ($asn.GroupID) { $groups += [System.String]$asn.GroupID } }
                }
            }
            $targets.Add([PSCustomObject]@{ TenantId = [System.String]$entry.TenantId; AppId = [System.String]$entry.AppId; AppName = [System.String]$entry.AppName; Groups = @($groups); Types = @($types) })
        }
        if ($targets.Count -eq 0) {
            $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB5006" -Message "nothing to undo: $Bundle records no published app$(if ($TenantId) { " in tenant $TenantId" }) (Script\AlwaysBlue.json Published, or a package's ExistingAppID)" -Category "ObjectNotFound" -TargetObject $Bundle))
        }
    }

    $removed = [System.Collections.Generic.List[System.Object]]::new()
    $skipped = [System.Collections.Generic.List[System.Object]]::new()
    foreach ($t in $targets) {
        $label = if ($t.AppName) { "$($t.AppName) ($($t.AppId))" } else { $t.AppId }
        $owned = Connect-AlwaysBlueIntune -TenantId $t.TenantId -Tenants $Tenants -Secrets $Secrets -DpapiPath $DpapiPath
        try {
            $app = $null
            try { $app = Get-IntuneWin32App -ID $t.AppId -ErrorAction "Stop" } catch { $app = $null }
            if ($null -eq $app -or -not $app.id) {
                Write-AlwaysBlueLog -Message "Undo: $label is not in tenant $($t.TenantId) (already removed)" -Level "Warn"
                $skipped.Add([PSCustomObject]@{ TenantId = $t.TenantId; AppId = $t.AppId; AppName = $t.AppName; Reason = "not found" })
                continue
            }
            $displayName = [System.String]$app.displayName
            $label = "$displayName ($($t.AppId))"

            # Ours: the evaluation group, and whatever the bundle assigned. Everything else was added by someone.
            $ourGroups = [System.Collections.Generic.List[System.String]]::new()
            foreach ($g in @(@($t.Groups) + @($(if ($EvaluationGroup) { $EvaluationGroup })) | Where-Object { -not [System.String]::IsNullOrWhiteSpace([System.String]$_) })) {
                $ids = @(Resolve-AlwaysBlueGroupId -Group ([System.String]$g))
                if ($ids.Count -eq 0) { Write-AlwaysBlueLog -Message "Undo: group '$g' was not found in tenant $($t.TenantId)" -Level "Warn" }
                foreach ($id in $ids) { if (-not $ourGroups.Contains($id)) { $ourGroups.Add($id) } }
            }
            $assignments = @(Invoke-AlwaysBlueGraphGet -Resource "deviceAppManagement/mobileApps/$($t.AppId)/assignments")
            $ours = @(); $foreign = @()
            foreach ($a in $assignments) {
                if ($null -eq $a) { continue }
                $type = ([System.String]$a.target."@odata.type") -replace '^#microsoft\.graph\.', ''
                $groupId = if ($null -ne $a.target.PSObject.Properties["groupId"]) { [System.String]$a.target.groupId } else { "" }
                if (($groupId -and $ourGroups.Contains($groupId)) -or ($type -and $type -in @($t.Types))) { $ours += $a } else { $foreign += $a }
            }
            if ($foreign.Count -gt 0 -and -not $Force) {
                $list = ($foreign | ForEach-Object { "$($_.intent) -> $(if ($_.target.groupId) { "group $($_.target.groupId)" } else { ([System.String]$_.target.'@odata.type') -replace '^#microsoft\.graph\.', '' })" }) -join ", "
                $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB5004" -Message "refusing to remove $label from tenant $($t.TenantId): it has $($foreign.Count) assignment(s) AlwaysBlue did not create ($list); remove them in Intune first, or use -Force to remove the app with all its assignments" -Category "InvalidOperation" -TargetObject $t.AppId))
            }

            $assignmentsRemoved = 0
            if ($assignments.Count -gt 0) {
                if ($Force -or @($ours | Where-Object { -not $_.target.groupId }).Count -gt 0) {
                    Remove-IntuneWin32AppAssignment -ID $t.AppId -ErrorAction "Stop"
                }
                else {
                    foreach ($g in @($ours | ForEach-Object { [System.String]$_.target.groupId } | Select-Object -Unique)) {
                        Remove-IntuneWin32AppAssignmentGroup -ID $t.AppId -GroupID $g -ErrorAction "Stop"
                    }
                }
                $remaining = @(Invoke-AlwaysBlueGraphGet -Resource "deviceAppManagement/mobileApps/$($t.AppId)/assignments")
                if ($remaining.Count -gt 0) {
                    $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB5005" -Message "$($remaining.Count) assignment(s) of $label in tenant $($t.TenantId) could not be removed; the app was left in place" -Category "InvalidResult" -TargetObject $t.AppId))
                }
                $assignmentsRemoved = $assignments.Count
                Write-AlwaysBlueLog -Message "Undo: removed $assignmentsRemoved assignment(s) of $label in tenant $($t.TenantId)"
            }

            $ok = Remove-IntuneWin32AppSafe -AppId $t.AppId -DisplayName $displayName -Confirm:$false
            if (-not $ok) {
                $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB5005" -Message "Remove-IntuneWin32AppSafe could not remove $label from tenant $($t.TenantId); see the Wrapp log" -Category "InvalidResult" -TargetObject $t.AppId))
            }
            Write-AlwaysBlueLog -Message "Undo: removed $label from tenant $($t.TenantId)"
            $removed.Add([PSCustomObject]@{ TenantId = $t.TenantId; AppId = $t.AppId; AppName = $t.AppName; DisplayName = $displayName; AssignmentsRemoved = $assignmentsRemoved })
        }
        finally {
            if ($owned) { Clear-AlwaysBlueWrappToken }
        }
    }

    if ($null -ne $marker -and ($removed.Count -gt 0 -or $skipped.Count -gt 0) -and $null -ne $marker.PSObject.Properties["Published"]) {
        $gone = @($removed + $skipped | ForEach-Object { "$($_.TenantId)|$($_.AppId)" })
        $marker.Published = @(@($marker.Published) | Where-Object { $null -ne $_ -and "$($_.TenantId)|$($_.AppId)" -notin $gone })
        Set-AlwaysBlueBundleMarker -Bundle $Bundle -Marker $marker
    }

    $detail = @(
        $(if ($removed.Count -gt 0) { "removed " + (($removed | ForEach-Object { "$($_.DisplayName) ($($_.AppId)) from $($_.TenantId)" }) -join ", ") }),
        $(if ($skipped.Count -gt 0) { "already gone: " + (($skipped | ForEach-Object { "$($_.AppId) in $($_.TenantId)" }) -join ", ") })
    ) | Where-Object { $_ }
    New-AlwaysBlueResult -Status $(if ($removed.Count -gt 0) { "Succeeded" } else { "Skipped" }) -Detail ($detail -join "; ") -Properties @{
        Removed = $removed.ToArray()
        Skipped = $skipped.ToArray()
        Force   = [System.Boolean]$Force
    }
}
