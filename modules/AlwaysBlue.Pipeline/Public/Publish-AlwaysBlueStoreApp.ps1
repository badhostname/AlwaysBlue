function Publish-AlwaysBlueStoreApp {
    <#
        .SYNOPSIS
            Puts a Microsoft Store app in Intune (the Microsoft Store app (new) type) by its product ID, and assigns it to
            the evaluation group. No download, no package: Intune installs it from the Store and keeps it up to date.

        .DESCRIPTION
            Per tenant, signed in the way the Win32 publish is (Connect-AlwaysBlueIntune: the tenant's AuthFlow from
            alwaysblue.json, or a session already there):
            1. Looks for a Store app with the same product ID (packageIdentifier). One found is used as it is, never
               duplicated (Existing = $true): Intune already keeps it current.
            2. Otherwise creates it (winGetApp): display name, publisher, description, information and privacy URLs, the
               icon, the install context (system or user) and AlwaysBlue's lineage in Notes (AlwaysBlueId, AlwaysBlueVersion).
            3. Assigns it to -AssignmentGroup (a group name or id) with -Intent, unless that group is assigned already.
            -Validate signs in and reads (the existing app, the group) and changes nothing: the dry run.

            Returns one AlwaysBlue.Result with Apps: TenantId, Id, Name, Existing, Created, Assigned (the group id, when
            this call added the assignment). AB5001 when Graph refuses a write, AB4007 when the group cannot be found,
            AB9xxx when a tenant cannot be signed in to.

        .EXAMPLE
            Publish-AlwaysBlueStoreApp -ProductId 9WZDNCRFJ3PZ -DisplayName "Company Portal" -Publisher "Microsoft Corporation" -TenantIds $tid -Tenants $cfg.Tenants -AssignmentGroup "AB-Eval-CompanyPortal" -Validate
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [ValidatePattern('^[A-Za-z0-9]{12,14}$')]
        [System.String] $ProductId,

        [Parameter(Mandatory = $true)]
        [System.String] $DisplayName,

        [Parameter(Mandatory = $false)]
        [System.String] $Publisher = "",

        [Parameter(Mandatory = $false)]
        [System.String] $Description = "",

        [Parameter(Mandatory = $false)]
        [System.String] $InformationUrl,

        [Parameter(Mandatory = $false)]
        [System.String] $PrivacyUrl,

        [Parameter(Mandatory = $false)]
        [System.String] $IconUrl,

        [Parameter(Mandatory = $false)]
        [ValidateSet("system", "user")]
        [System.String] $RunAsAccount = "system",

        [Parameter(Mandatory = $true)]
        [ValidateNotNullOrEmpty()]
        [System.String[]] $TenantIds,

        [Parameter(Mandatory = $false)]
        [System.String] $AssignmentGroup,

        [Parameter(Mandatory = $false)]
        [ValidateSet("available", "required")]
        [System.String] $Intent = "available",

        [Parameter(Mandatory = $false)]
        [System.String] $AlwaysBlueId,

        [Parameter(Mandatory = $false)]
        [System.String] $Version,

        [Parameter(Mandatory = $false)]
        [System.Object[]] $Tenants,

        [Parameter(Mandatory = $false)]
        [System.Collections.IDictionary] $Secrets,

        [Parameter(Mandatory = $false)]
        [System.String] $DpapiPath,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter] $Validate
    )

    $id = $ProductId.ToUpperInvariant()
    $apps = [System.Collections.Generic.List[System.Object]]::new()
    $lines = [System.Collections.Generic.List[System.String]]::new()
    $icon = $null
    $iconTried = $false

    foreach ($tenantId in $TenantIds) {
        $owned = Connect-AlwaysBlueIntune -TenantId $tenantId -Tenants $Tenants -Secrets $Secrets -DpapiPath $DpapiPath
        try {
            $existing = @(Invoke-AlwaysBlueGraphGet -Resource "deviceAppManagement/mobileApps?`$filter=isof('microsoft.graph.winGetApp')" |
                    Where-Object { $null -ne $_ -and $null -ne $_.PSObject.Properties["packageIdentifier"] -and ([System.String]$_.packageIdentifier) -eq $id })

            $groupId = $null
            if (-not [System.String]::IsNullOrWhiteSpace($AssignmentGroup)) {
                $ids = @(Resolve-AlwaysBlueGroupId -Group $AssignmentGroup)
                if ($ids.Count -ne 1) {
                    $why = if ($ids.Count -eq 0) { "no group is named" } else { "$($ids.Count) groups are named" }
                    $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB4007" -Message "tenant $($tenantId): $why '$AssignmentGroup'; set the evaluation group to an existing group's name or id" -Category "ObjectNotFound" -TargetObject $AssignmentGroup))
                }
                $groupId = $ids[0]
            }

            $appId = $null
            $created = $false
            if ($existing.Count -gt 0) {
                $appId = [System.String]$existing[0].id
                $lines.Add("tenant $($tenantId): $DisplayName is already in Intune as $appId$(if ($existing.Count -gt 1) { " ($($existing.Count) Store apps share the product ID; the first is used)" })")
            }
            elseif ($Validate) {
                $lines.Add("tenant $($tenantId): would add $DisplayName ($id) as a Microsoft Store app")
            }
            else {
                if (-not $iconTried) { $icon = Get-AlwaysBlueImageContent -Url $IconUrl; $iconTried = $true }
                $notes = [ordered]@{ AlwaysBlueId = $AlwaysBlueId; AlwaysBlueVersion = $Version; Note = "Microsoft Store app $id, published by AlwaysBlue" } | ConvertTo-Json -Compress
                $body = [ordered]@{
                    "@odata.type"         = "#microsoft.graph.winGetApp"
                    displayName           = $DisplayName
                    description           = $(if ($Description) { $Description } else { $DisplayName })
                    publisher             = $(if ($Publisher) { $Publisher } else { "Unknown" })
                    packageIdentifier     = $id
                    installExperience     = [ordered]@{ "@odata.type" = "#microsoft.graph.winGetAppInstallExperience"; runAsAccount = $RunAsAccount }
                    notes                 = $notes
                    isFeatured            = $false
                }
                if ($InformationUrl -match '^https?://') { $body["informationUrl"] = $InformationUrl }
                if ($PrivacyUrl -match '^https?://') { $body["privacyInformationUrl"] = $PrivacyUrl }
                if ($null -ne $icon) { $body["largeIcon"] = [ordered]@{ "@odata.type" = "#microsoft.graph.mimeContent"; type = $icon.Type; value = $icon.Value } }
                $new = Invoke-AlwaysBlueGraphWrite -Method "Post" -Resource "deviceAppManagement/mobileApps" -Body $body
                $appId = [System.String]$new.id
                if (-not $appId) {
                    $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB5001" -Message "tenant $($tenantId): Graph created no app id for $DisplayName ($id)" -Category "InvalidResult"))
                }
                $created = $true
                $lines.Add("tenant $($tenantId): added $DisplayName ($id) as $appId")
                Write-AlwaysBlueLog -Message "Tenant $tenantId - Microsoft Store app $id created as $appId"
            }

            $assigned = $null
            if ($null -ne $groupId) {
                $already = $false
                if ($appId) {
                    $already = @(Invoke-AlwaysBlueGraphGet -Resource "deviceAppManagement/mobileApps/$appId/assignments" | Where-Object {
                            $null -ne $_ -and $null -ne $_.target -and $null -ne $_.target.PSObject.Properties["groupId"] -and ([System.String]$_.target.groupId) -eq $groupId
                        }).Count -gt 0
                }
                if ($already) { $lines.Add("tenant $($tenantId): already assigned to $AssignmentGroup") }
                elseif ($Validate) { $lines.Add("tenant $($tenantId): would assign it to $AssignmentGroup ($Intent)") }
                else {
                    $assignment = [ordered]@{
                        "@odata.type" = "#microsoft.graph.mobileAppAssignment"
                        intent        = $Intent
                        target        = [ordered]@{ "@odata.type" = "#microsoft.graph.groupAssignmentTarget"; groupId = $groupId }
                        settings      = [ordered]@{ "@odata.type" = "#microsoft.graph.winGetAppAssignmentSettings"; notifications = "showAll" }
                    }
                    $null = Invoke-AlwaysBlueGraphWrite -Method "Post" -Resource "deviceAppManagement/mobileApps/$appId/assignments" -Body $assignment
                    $assigned = $groupId
                    $lines.Add("tenant $($tenantId): assigned to $AssignmentGroup ($Intent)")
                }
            }

            $apps.Add([PSCustomObject]@{
                    TenantId = $tenantId
                    Id       = $appId
                    Name     = $DisplayName
                    Existing = $existing.Count -gt 0
                    Created  = $created
                    Assigned = $assigned
                })
        }
        finally {
            if ($owned) { Clear-AlwaysBlueWrappToken }
        }
    }

    New-AlwaysBlueResult -Status "Succeeded" -Detail ($lines -join "; ") -Properties @{
        ProductId = $id
        Validated = [System.Boolean]$Validate
        Apps      = $apps.ToArray()
    }
}
