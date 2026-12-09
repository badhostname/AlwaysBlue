function Publish-AlwaysBluePackage {
    <#
        .SYNOPSIS
            Publishes a prepared Wrapp bundle to Intune and/or ConfigMgr through Wrapp.Packager's Invoke-WrappPackaging - the same call the Wrapp GUI's Run makes.

        .DESCRIPTION
            The bundle's Script\Config.json decides what is published and where: each IntunePackager package goes to its TenantId, each
            SCCMPackager package to its SiteCode, in the mode the package names (UpdateMode Create, Update or UpdateContent), with the
            supersedence, dependencies and assignments the package carries. Wrapp.Packager does the work, so a bundle behaves exactly
            as it does when run from the Wrapp GUI or Invoke-WrappPackaging.

            Authentication, per routed tenant, from -Tenants (alwaysblue.json's Tenants):
            - ClientCert, Interactive, DeviceCode: Wrapp's own (Connect-WrappIntune from the bundle's IntuneTenant entry; the
              CertThumbprint and ClientID are filled in from -Tenants when the bundle lacks them).
            - ClientSecret and ManagedIdentity: Wrapp cannot run them without a plaintext secret in Config.json (or at all), so the
              "secret:<name>" reference is resolved (-Secrets: Provider, Vault, Path; -DpapiPath), a token is acquired with
              Get-AlwaysBlueGraphToken and injected through Wrapp's $Global:WrappTokenMap contract before Invoke-WrappPackaging;
              the bundle's IntuneTenant entry is set to AuthFlow Interactive so Wrapp's validation passes and Connect-WrappIntune
              short-circuits on the injected token. The entries are removed again in a finally. Nothing secret is written to
              Config.json or the log.
            A token the caller injected itself into $Global:WrappTokenMap is used as it is.

            On top of the packager this cmdlet:
            - drops the content encryption keys the packager emits for the Wrapp GUI's key store (never logged, never returned);
            - turns progress (WrappStep) objects into log lines;
            - records what it published in the bundle's Script\AlwaysBlue.json (Published: TenantId, AppName, AppId, PublishedUtc),
              which Undo-AlwaysBluePublish -Bundle reads;
            - emits one AlwaysBlue.Result: Target, Validate, Apps (Name, Id, TenantId), Sites, LogFiles, Collisions, Errors, InjectedTenants;
            - throws AB4007 when no enabled package is routed to a tenant or site, AB5002 when every failed pass failed only on a collision (the app is already there),
              AB5003 when a ConfigMgr pass failed, AB5001 for any other failed pass, AB9004 without Wrapp.Packager, AB9xxx when a secret or token cannot be had.

            -Validate is Wrapp's validation mode: it signs in and reads (tenant, collisions) but changes nothing.

        .EXAMPLE
            Publish-AlwaysBluePackage -Bundle D:\Bundles\Google\Chrome\156_0_8078_48 -Validate

        .EXAMPLE
            Publish-AlwaysBluePackage -Bundle $bundle -Target Intune -TenantIds $tid -Tenants $cfg.Tenants -Secrets @{ Provider = 'Dpapi' } -DpapiPath D:\AlwaysBlue\State\secrets
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Bundle,

        [Parameter(Mandatory = $false)]
        [ValidateSet("Intune", "SCCM", "Both")]
        [System.String] $Target = "Intune",

        [Parameter(Mandatory = $false)]
        [System.String[]] $TenantIds,

        [Parameter(Mandatory = $false)]
        [System.String[]] $SiteCodes,

        [Parameter(Mandatory = $false)]
        [System.String[]] $PackageNames,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter] $Validate,

        [Parameter(Mandatory = $false)]
        [System.String] $LogPath,

        [Parameter(Mandatory = $false)]
        [System.Object[]] $Tenants,

        [Parameter(Mandatory = $false)]
        [System.Collections.IDictionary] $Secrets,

        [Parameter(Mandatory = $false)]
        [System.String] $DpapiPath
    )

    if (-not (Get-Command -Name "Invoke-WrappPackaging" -ErrorAction "SilentlyContinue")) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9004" -Message "Invoke-WrappPackaging is not available: import Wrapp.Packager (and IntuneWin32App) first" -Category "NotInstalled"))
    }

    $configPath = Join-Path -Path $Bundle -ChildPath "Script\Config.json"
    $config = Get-AlwaysBlueBundleConfig -Bundle $Bundle

    # Refuse up front when nothing would be published, so a bundle without routing fails loudly instead of "succeeding" empty.
    $routed = @()
    $intuneRouted = @()
    if ($Target -in @("Intune", "Both")) {
        $intuneRouted = @(Get-AlwaysBlueRoutedPackage -Packages $config.Script.IntunePackager.Packages -RouteKey "TenantId" -Filter $TenantIds -PackageNames $PackageNames)
        $routed += $intuneRouted
    }
    if ($Target -in @("SCCM", "Both")) {
        $routed += @(Get-AlwaysBlueRoutedPackage -Packages $config.Script.SCCMPackager.Packages -RouteKey "SiteCode" -Filter $SiteCodes -PackageNames $PackageNames)
    }
    if ($routed.Count -eq 0) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB4007" -Message "No enabled $Target package in $configPath is routed to a $(if ($Target -eq 'SCCM') { 'site (SiteCode)' } else { 'tenant (TenantId)' })$(if ($TenantIds -or $SiteCodes) { ' in the filter' }): set it in the Wrapp GUI or in AlwaysBlue's environment defaults" -Category "InvalidData" -TargetObject $Bundle))
    }
    Write-AlwaysBlueLog -Message ("{0} {1} package(s) to {2}: {3}" -f $(if ($Validate) { "Validating" } else { "Publishing" }), $routed.Count, $Target, (($routed | ForEach-Object { "$($_.Name) -> $($_.Route)" }) -join ", "))

    # Per routed tenant: either Wrapp signs in from the bundle's IntuneTenant entry, or AlwaysBlue acquires the token and injects it.
    $injected = [System.Collections.Generic.List[System.String]]::new()
    $configChanged = $false
    foreach ($tenantId in @($intuneRouted | ForEach-Object { $_.Route } | Select-Object -Unique)) {
        $tenant = Get-AlwaysBlueTenantConfig -Tenants $Tenants -TenantId $tenantId
        if ($null -eq $tenant) { continue }
        $flow = [System.String]$tenant.AuthFlow
        $entry = $null
        if ($null -ne $config.PSObject.Properties["IntuneTenant"] -and $null -ne $config.IntuneTenant) {
            $property = $config.IntuneTenant.PSObject.Properties[$tenantId]
            if ($null -ne $property -and $property.Value -is [System.Management.Automation.PSCustomObject]) { $entry = $property.Value }
        }
        $clientId = [System.String]$tenant.ClientId
        $thumbprint = [System.String]$tenant.CertThumbprint

        if ($flow -in @("ClientSecret", "ManagedIdentity")) {
            $token = Get-AlwaysBlueTenantToken -Tenant $tenant -Secrets $Secrets -DpapiPath $DpapiPath
            $map = Get-Variable -Scope "Global" -Name "WrappTokenMap" -ValueOnly -ErrorAction "SilentlyContinue"
            if ($map -isnot [System.Collections.IDictionary]) {
                $map = @{}
                Set-Variable -Scope "Global" -Name "WrappTokenMap" -Value $map
            }
            $map[$tenantId] = ConvertTo-AlwaysBlueWrappTokenEntry -Token $token
            $injected.Add($tenantId)
            # Wrapp validates the bundle's AuthFlow (ClientSecret needs a plaintext secret, ManagedIdentity does not exist there):
            # with the token injected, Interactive passes validation and Connect-WrappIntune short-circuits on the token.
            if ($null -ne $entry) {
                if ([System.String]$entry.AuthFlow -ne "Interactive") { $entry | Add-Member -NotePropertyName "AuthFlow" -NotePropertyValue "Interactive" -Force; $configChanged = $true }
                if ($clientId -and [System.String]::IsNullOrWhiteSpace([System.String]$entry.ClientID)) { $entry | Add-Member -NotePropertyName "ClientID" -NotePropertyValue $clientId -Force; $configChanged = $true }
            }
            Write-AlwaysBlueLog -Message "Tenant $tenantId - token acquired ($flow) and injected for Wrapp.Packager"
        }
        elseif ($null -ne $entry) {
            # Wrapp's own flows: make sure the bundle entry carries what Connect-WrappIntune needs.
            if ($flow -and [System.String]::IsNullOrWhiteSpace([System.String]$entry.AuthFlow)) { $entry | Add-Member -NotePropertyName "AuthFlow" -NotePropertyValue $flow -Force; $configChanged = $true }
            if ($clientId -and [System.String]::IsNullOrWhiteSpace([System.String]$entry.ClientID)) { $entry | Add-Member -NotePropertyName "ClientID" -NotePropertyValue $clientId -Force; $configChanged = $true }
            if ($thumbprint -and [System.String]::IsNullOrWhiteSpace([System.String]$entry.CertThumbprint)) { $entry | Add-Member -NotePropertyName "CertThumbprint" -NotePropertyValue $thumbprint -Force; $configChanged = $true }
            Write-AlwaysBlueLog -Message "Tenant $tenantId - Wrapp.Packager signs in ($(if ($flow) { $flow } else { 'bundle AuthFlow' }))"
        }
    }
    if ($configChanged) { Set-AlwaysBlueBundleConfig -Bundle $Bundle -Config $config }

    $params = @{ ConfigPath = $configPath; Target = $Target }
    if ($TenantIds) { $params["TenantIds"] = $TenantIds }
    if ($SiteCodes) { $params["SiteCodes"] = $SiteCodes }
    if ($PackageNames) { $params["PackageNames"] = $PackageNames }
    if ($Validate) { $params["Validate"] = $true }
    if ($LogPath) { $params["LogPath"] = $LogPath }

    $aggregate = $null
    try {
        Invoke-WrappPackaging @params | ForEach-Object {
            if ($null -eq $_) { return }
            $type = if ($null -ne $_.PSObject.Properties["_Type"]) { [System.String]$_._Type } else { "" }
            if ($type -eq "EncryptionKeys") { return }   # content keys for the Wrapp GUI's key store: secrets, dropped here
            if ($type -eq "WrappStep") {
                Write-AlwaysBlueLog -Message ("{0} {1}{2}{3}" -f $_.Step, $_.Kind, $(if ($_.Package -and $_.Package -ne "*") { " [$($_.Package)]" } else { "" }), $(if ($_.Detail) { ": $($_.Detail)" } else { "" }))
                return
            }
            if ($null -ne $_.PSObject.Properties["TenantResults"]) { $aggregate = $_ }
        }
    }
    finally {
        # Our tokens never outlive the call; Wrapp's own per-pass promotion is cleared too in case it threw before its finally.
        if ($injected.Count -gt 0) { Clear-AlwaysBlueWrappToken -TenantIds $injected.ToArray() }
    }
    if ($null -eq $aggregate) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB5001" -Message "Invoke-WrappPackaging returned no result for $configPath" -Category "InvalidResult" -TargetObject $Bundle))
    }

    $apps = [System.Collections.Generic.List[System.Object]]::new()
    $logs = [System.Collections.Generic.List[System.String]]::new()
    $collisions = 0
    $otherFailure = $false
    foreach ($tenant in @($aggregate.TenantResults.Keys)) {
        $r = $aggregate.TenantResults[$tenant]
        if ($null -eq $r) { $otherFailure = $true; continue }
        if ($r.LogFile) { $logs.Add([System.String]$r.LogFile) }
        $tenantCollisions = @($r.Collisions).Count
        $collisions += $tenantCollisions
        if (-not $r.Success) {
            # A pass that failed only because the app already exists is a collision; anything else is a real failure.
            $nonCollision = @(@($r.Errors) | Where-Object { [System.String]$_ -notmatch "Collision" })
            if ($tenantCollisions -eq 0 -or $nonCollision.Count -gt 0) { $otherFailure = $true }
        }
        if ($null -ne $r.DeployedApps) {
            foreach ($name in @($r.DeployedApps.Keys)) {
                $deployed = $r.DeployedApps[$name]
                $id = foreach ($p in @("Id", "id", "ID")) { if ($null -ne $deployed -and $null -ne $deployed.PSObject.Properties[$p] -and $deployed.$p) { [System.String]$deployed.$p; break } }
                $apps.Add([PSCustomObject]@{ Name = [System.String]$name; Id = $id; TenantId = [System.String]$tenant })
            }
        }
    }
    $sites = @(foreach ($site in @($aggregate.SiteResults.Keys)) {
        $s = $aggregate.SiteResults[$site]
        if ($null -ne $s -and $s.LogFile) { $logs.Add([System.String]$s.LogFile) }
        [PSCustomObject]@{ SiteCode = [System.String]$site; Success = [System.Boolean]($null -ne $s -and $s.Success) }
    })
    $errors = [System.String[]]@($aggregate.Errors | ForEach-Object { [System.String]$_ })

    if (-not $aggregate.Success) {
        $failedSite = @($sites | Where-Object { -not $_.Success }).Count -gt 0
        $code = if ($collisions -gt 0 -and -not $otherFailure -and -not $failedSite -and -not $Validate) { "AB5002" } elseif ($failedSite) { "AB5003" } else { "AB5001" }
        $first = if ($errors.Count -gt 0) { $errors[0] } else { "a $Target pass failed" }
        $more = if ($errors.Count -gt 1) { " (+$($errors.Count - 1) more; see $($logs -join ', '))" } else { "" }
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code $code -Message "$first$more" -Category "InvalidResult" -TargetObject $Bundle))
    }

    # Remember the publication in the bundle, so Undo-AlwaysBluePublish -Bundle and a technician can find the apps without the state store.
    $withIds = @($apps | Where-Object { -not [System.String]::IsNullOrWhiteSpace($_.Id) })
    if (-not $Validate -and $withIds.Count -gt 0) {
        try {
            $marker = Get-AlwaysBlueBundleMarker -Bundle $Bundle
            if ($null -ne $marker) {
                $published = @(if ($null -ne $marker.PSObject.Properties["Published"]) { @($marker.Published) | Where-Object { $null -ne $_ } })
                foreach ($a in $withIds) {
                    $published = @($published | Where-Object { -not ([System.String]$_.TenantId -eq $a.TenantId -and [System.String]$_.AppName -eq $a.Name) })
                    $published += [PSCustomObject]@{ TenantId = $a.TenantId; AppName = $a.Name; AppId = $a.Id; PublishedUtc = [System.DateTime]::UtcNow.ToString("o") }
                }
                $marker | Add-Member -NotePropertyName "Published" -NotePropertyValue @($published) -Force
                Set-AlwaysBlueBundleMarker -Bundle $Bundle -Marker $marker
            }
        }
        catch {
            Write-AlwaysBlueLog -Message "Could not record the publication in Script\AlwaysBlue.json: $($_.Exception.Message)" -Level "Warn"
        }
    }

    $verb = if ($Validate) { "validated" } else { "published" }
    $detail = if ($apps.Count -gt 0) { "$verb $($apps.Count) app(s): $(($apps | ForEach-Object { "$($_.Name) ($($_.Id))" }) -join ', ')" } else { "$verb for $Target" }
    New-AlwaysBlueResult -Status "Succeeded" -Detail $detail -Properties @{
        Target          = $Target
        Validate        = [System.Boolean]$Validate
        Apps            = $apps.ToArray()
        Sites           = $sites
        LogFiles        = $logs.ToArray()
        Collisions      = $collisions
        Errors          = $errors
        InjectedTenants = $injected.ToArray()
    }
}
