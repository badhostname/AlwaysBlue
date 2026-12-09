function Get-AlwaysBluePublishedApp {
    <#
        .SYNOPSIS
            Reads back what is in a tenant: one Win32 app by id, or every version of a catalog entry found through the lineage
            AlwaysBlue writes into the app's Notes (AlwaysBlueId, AlwaysBlueVersion). The read-back after a publish, and the way a
            previous version's app is found when the state store does not know it.

        .DESCRIPTION
            Authentication is Wrapp's connection model (Connect-AlwaysBlueIntune): a session already signed in for the tenant is
            reused, an injected $Global:WrappTokenMap entry is promoted, a ClientSecret / ManagedIdentity tenant gets a token from
            Get-AlwaysBlueGraphToken, and ClientCert / Interactive / DeviceCode go through Connect-WrappIntune. Apps are read with
            IntuneWin32App's Get-IntuneWin32App; the one listing of every Win32 app (for -AlwaysBlueId) and the assignments (the
            cmdlets do not expose assignment ids) are plain Graph reads with the same session.

            Returns one AlwaysBlue.Result with Apps: Id, DisplayName, Version (displayVersion), AlwaysBlueId, AlwaysBlueVersion,
            Note, Notes (the parsed Notes object), Assignments (Id, GroupId, Intent, Type, FilterId), ContentVersion
            (committedContentVersion), CreatedDateTime, LastModifiedDateTime, PublishingState, TenantId. An app id that does not
            exist is AB5006.

        .PARAMETER Tenants
            alwaysblue.json's Tenants (Key, AuthFlow, ClientId, CertThumbprint, ClientSecret reference): how to sign in when no
            session exists yet. -Secrets (Provider, Vault, Path) and -DpapiPath say where a ClientSecret reference is resolved.

        .EXAMPLE
            (Get-AlwaysBluePublishedApp -TenantId $tid -AppId $appId -Tenants $cfg.Tenants).Apps[0].Assignments

        .EXAMPLE
            (Get-AlwaysBluePublishedApp -TenantId $tid -AlwaysBlueId '3b6c9d2a-8e41-4f7b-a5c3-1d2e3f4a5b62').Apps | Sort-Object CreatedDateTime
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false, DefaultParameterSetName = "AppId")]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $TenantId,

        [Parameter(Mandatory = $true, ParameterSetName = "AppId")]
        [System.String] $AppId,

        [Parameter(Mandatory = $true, ParameterSetName = "AlwaysBlueId")]
        [System.String] $AlwaysBlueId,

        [Parameter(Mandatory = $false)]
        [System.Object[]] $Tenants,

        [Parameter(Mandatory = $false)]
        [System.Collections.IDictionary] $Secrets,

        [Parameter(Mandatory = $false)]
        [System.String] $DpapiPath
    )

    $owned = Connect-AlwaysBlueIntune -TenantId $TenantId -Tenants $Tenants -Secrets $Secrets -DpapiPath $DpapiPath
    try {
        $raw = @()
        if ($PSCmdlet.ParameterSetName -eq "AppId") {
            $app = $null
            try { $app = Get-IntuneWin32App -ID $AppId -ErrorAction "Stop" }
            catch {
                $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB5006" -Message "app $AppId could not be read from tenant $TenantId - $($_.Exception.Message)" -Category "ObjectNotFound" -TargetObject $AppId -InnerException $_.Exception))
            }
            if ($null -eq $app -or -not $app.id) {
                $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB5006" -Message "app $AppId does not exist in tenant $TenantId" -Category "ObjectNotFound" -TargetObject $AppId))
            }
            $raw = @($app)
        }
        else {
            $wanted = $AlwaysBlueId.Trim()
            $listing = @(Invoke-AlwaysBlueGraphGet -Resource "deviceAppManagement/mobileApps?`$filter=isof('microsoft.graph.win32LobApp')")
            $hits = @($listing | Where-Object {
                    $null -ne $_ -and $null -ne $_.PSObject.Properties["notes"] -and $_.notes -and
                    ([System.String]$_.notes).IndexOf($wanted, [System.StringComparison]::OrdinalIgnoreCase) -ge 0 -and
                    (ConvertFrom-AlwaysBlueNotes -Notes ([System.String]$_.notes)).AlwaysBlueId -eq $wanted
                })
            $raw = @(foreach ($h in $hits) { Get-IntuneWin32App -ID ([System.String]$h.id) -ErrorAction "Stop" })
            Write-AlwaysBlueLog -Message "Tenant $TenantId - $($hits.Count) of $($listing.Count) Win32 app(s) carry AlwaysBlueId $wanted"
        }

        $apps = [System.Collections.Generic.List[System.Object]]::new()
        foreach ($a in $raw) {
            if ($null -eq $a -or -not $a.id) { continue }
            $notes = ConvertFrom-AlwaysBlueNotes -Notes $(if ($null -ne $a.PSObject.Properties["notes"]) { [System.String]$a.notes } else { "" })
            $assignments = @(foreach ($x in @(Invoke-AlwaysBlueGraphGet -Resource "deviceAppManagement/mobileApps/$($a.id)/assignments")) {
                    if ($null -eq $x) { continue }
                    $target = $x.target
                    [PSCustomObject]@{
                        Id       = [System.String]$x.id
                        Intent   = [System.String]$x.intent
                        GroupId  = $(if ($null -ne $target -and $null -ne $target.PSObject.Properties["groupId"]) { [System.String]$target.groupId } else { "" })
                        Type     = $(if ($null -ne $target) { ([System.String]$target."@odata.type") -replace '^#microsoft\.graph\.', '' } else { "" })
                        FilterId = $(if ($null -ne $target -and $null -ne $target.PSObject.Properties["deviceAndAppManagementAssignmentFilterId"]) { [System.String]$target.deviceAndAppManagementAssignmentFilterId } else { "" })
                    }
                })
            $apps.Add([PSCustomObject]@{
                    PSTypeName           = "AlwaysBlue.PublishedApp"
                    TenantId             = $TenantId
                    Id                   = [System.String]$a.id
                    DisplayName          = [System.String]$a.displayName
                    Version              = $(if ($null -ne $a.PSObject.Properties["displayVersion"]) { [System.String]$a.displayVersion } else { "" })
                    AlwaysBlueId         = $notes.AlwaysBlueId
                    AlwaysBlueVersion    = $notes.AlwaysBlueVersion
                    Note                 = $notes.Note
                    Notes                = $notes.Raw
                    Assignments          = $assignments
                    ContentVersion       = $(if ($null -ne $a.PSObject.Properties["committedContentVersion"]) { [System.String]$a.committedContentVersion } else { "" })
                    CreatedDateTime      = ConvertTo-AlwaysBlueUtcDateTime -Value $(if ($null -ne $a.PSObject.Properties["createdDateTime"]) { $a.createdDateTime } else { $null })
                    LastModifiedDateTime = ConvertTo-AlwaysBlueUtcDateTime -Value $(if ($null -ne $a.PSObject.Properties["lastModifiedDateTime"]) { $a.lastModifiedDateTime } else { $null })
                    PublishingState      = $(if ($null -ne $a.PSObject.Properties["publishingState"]) { [System.String]$a.publishingState } else { "" })
                })
        }
        $detail = if ($apps.Count -eq 0) { "no app with AlwaysBlueId $AlwaysBlueId in tenant $TenantId" } else {
            "$($apps.Count) app(s) in tenant $($TenantId): " + (($apps | ForEach-Object { "$($_.DisplayName) ($($_.Id), v$($_.AlwaysBlueVersion), $(@($_.Assignments).Count) assignment(s))" }) -join ", ")
        }
        New-AlwaysBlueResult -Status "Succeeded" -Detail $detail -Properties @{
            TenantId = $TenantId
            Query    = $(if ($PSCmdlet.ParameterSetName -eq "AppId") { "AppId $AppId" } else { "AlwaysBlueId $AlwaysBlueId" })
            Apps     = $apps.ToArray()
        }
    }
    finally {
        if ($owned) { Clear-AlwaysBlueWrappToken }
    }
}
