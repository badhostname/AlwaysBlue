function Set-AlwaysBlueBundleEnvironment {
    <#
        .SYNOPSIS
            Fills a Wrapp bundle's environment sections (IntuneTenant, SCCMSite, Domain) from AlwaysBlue's configuration and routes
            packages that name no tenant or site.

        .DESCRIPTION
            A Wrapp bundle carries where it publishes: IntuneTenant.<tenant id>, SCCMSite.<site code> and Domain.<fqdn> in Config.json,
            and a TenantId on each IntunePackager package (SiteCode on each SCCMPackager package). A bundle authored in the Wrapp GUI
            already has them, because the GUI seeds them from its settings and defaults.local.json whenever it loads a bundle. A bundle
            from an AlwaysBlue built-in template has none. This does what the Wrapp GUI does on load, from alwaysblue.json instead:

            - An entry the bundle lacks is added in Wrapp's shape. An entry it has keeps every value; only its empty fields are filled.
              The bundle's author wins.
            - No secret is ever written: ClientSecret stays as the bundle has it, or "". A tenant whose AlwaysBlue AuthFlow is
              ClientSecret or ManagedIdentity is written as Interactive: AlwaysBlue acquires the token and injects it at publish
              time, and Wrapp's validation would refuse a ClientSecret entry without the plaintext secret.
            - Every domain's AppFolder (the bundle's own and the added ones) is computed from the bundle's real folder, as
              Wrapp 1.0.15 writes it at every save (Get-AlwaysBlueDomainAppFolder): the bundle's parent folder relative to that
              domain's isDistPath when the bundle is under it, else the two folder names above the bundle, else
              <Company>\<Name> as folder names (-FolderNameSpaces, Wrapp's setting of that name, says how spaces are written).
              alwaysblue.json's AppFolder is not used: it must describe where the bundle really is.
            - A package with no TenantId is routed the way the Wrapp GUI routes it when it loads such a bundle: its legacy
              TargetTenants, else the tenant whose old-layout Assignments name it. Else the policy's TargetTenants (copied once per
              extra tenant), else the only tenant there is. With several to choose from and no choice made, it stays unrouted
              with a warning: AlwaysBlue never guesses between Dev and Prod. SCCM packages likewise with SiteCode and Deployments.

            Returns one AlwaysBlue.Result: TenantsAdded, SitesAdded, DomainsAdded, Routed (package -> target), Unrouted.

        .PARAMETER Tenants
            Objects with Key (tenant id), Name, AuthFlow, ClientId, CertThumbprint, Domain, and optionally Comment, Architecture,
            MinimumSupportedWindowsRelease, IntuneWinPath, ScopeTags. alwaysblue.json's Tenants.

        .PARAMETER Sites
            Objects with Key (site code), AppFolder, DeploymentGroups, and optionally Comment. alwaysblue.json's Sites.

        .PARAMETER Domains
            Objects with Key (FQDN), IsDistPath, AppFolder, TagFolder. alwaysblue.json's Domains.

        .EXAMPLE
            $cfg = Get-Content .\alwaysblue.json -Raw | ConvertFrom-Json
            Set-AlwaysBlueBundleEnvironment -Bundle D:\Bundles\7-Zip\25_01 -Tenants $cfg.Tenants -Sites $cfg.Sites -Domains $cfg.Domains
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Bundle,

        [Parameter(Mandatory = $false)]
        [System.Object[]] $Tenants = @(),

        [Parameter(Mandatory = $false)]
        [System.Object[]] $Sites = @(),

        [Parameter(Mandatory = $false)]
        [System.Object[]] $Domains = @(),

        [Parameter(Mandatory = $false)]
        [System.String[]] $TargetTenants,

        [Parameter(Mandatory = $false)]
        [System.String[]] $TargetSites,

        [Parameter(Mandatory = $false)]
        [ValidateSet("Spaces", "Underscores")]
        [System.String] $FolderNameSpaces = "Spaces"
    )

    function Get-Field ($Object, [System.String] $Name, $Default = "") {
        if ($null -eq $Object) { return $Default }
        $p = $Object.PSObject.Properties | Where-Object { $_.Name -eq $Name } | Select-Object -First 1
        if ($null -eq $p -or $null -eq $p.Value) { return $Default }
        return $p.Value
    }
    function Get-Section ($Config, [System.String] $Name, [System.String] $Comment) {
        $s = Get-Field $Config $Name $null
        if ($null -eq $s) {
            $s = [PSCustomObject]@{ Comment = $Comment }
            $Config | Add-Member -NotePropertyName $Name -NotePropertyValue $s -Force
        }
        return $s
    }
    # Adds the entry, or fills the empty fields of the one already there. Returns $true when it was added.
    function Merge-Entry ($Section, [System.String] $Key, [System.Collections.Specialized.OrderedDictionary] $Wanted) {
        $existing = Get-Field $Section $Key $null
        if ($null -eq $existing) {
            $Section | Add-Member -NotePropertyName $Key -NotePropertyValue ([PSCustomObject]$Wanted) -Force
            return $true
        }
        foreach ($k in $Wanted.Keys) {
            if ($k -eq "ClientSecret") { continue }   # never touched: the bundle's sentinel stays, nothing new is written
            $current = Get-Field $existing $k $null
            $isEmpty = $null -eq $current -or ($current -is [System.String] -and [System.String]::IsNullOrWhiteSpace($current)) -or ($current -is [System.Array] -and $current.Count -eq 0)
            if ($isEmpty) { $existing | Add-Member -NotePropertyName $k -NotePropertyValue $Wanted[$k] -Force }
        }
        return $false
    }

    $config = Get-AlwaysBlueBundleConfig -Bundle $Bundle
    $company = [System.String](Get-Field $config.App "Company")
    $name = [System.String](Get-Field $config.App "Name")
    $bundleDirectory = $PSCmdlet.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Bundle)

    $tenantSection = Get-Section $config "IntuneTenant" "Tenant specific details/configuration"
    $siteSection = Get-Section $config "SCCMSite" "Site-specific SCCM related details"
    $domainSection = Get-Section $config "Domain" "Domain specific details"
    # What the bundle's author already set up, before anything is added: their tenants and sites route first.
    $ownTenants = @($tenantSection.PSObject.Properties | Where-Object { $_.Name -ne "Comment" -and $_.Value -is [System.Management.Automation.PSCustomObject] } | ForEach-Object { $_.Name })
    $ownSites = @($siteSection.PSObject.Properties | Where-Object { $_.Name -ne "Comment" -and $_.Value -is [System.Management.Automation.PSCustomObject] } | ForEach-Object { $_.Name })
    $tenantsAdded = [System.Collections.Generic.List[System.String]]::new()
    $sitesAdded = [System.Collections.Generic.List[System.String]]::new()
    $domainsAdded = [System.Collections.Generic.List[System.String]]::new()

    foreach ($t in @($Tenants)) {
        $key = [System.String](Get-Field $t "Key")
        if ([System.String]::IsNullOrWhiteSpace($key)) { continue }
        # ClientSecret and ManagedIdentity are AlwaysBlue's flows: it gets the token itself and injects it, and Wrapp then
        # sees a signed-in Interactive tenant. Written as ClientSecret, Wrapp's validation would refuse the bundle (no
        # plaintext secret, by design); ManagedIdentity is not a Wrapp flow at all.
        $flow = [System.String](Get-Field $t "AuthFlow" "Interactive")
        if ($flow -in @("ClientSecret", "ManagedIdentity")) { $flow = "Interactive" }
        $wanted = [ordered]@{
            Name                           = [System.String](Get-Field $t "Name")
            Comment                        = [System.String](Get-Field $t "Comment")
            Domain                         = [System.String](Get-Field $t "Domain")
            ClientID                       = [System.String](Get-Field $t "ClientId" (Get-Field $t "ClientID"))
            AuthFlow                       = $flow
            ClientSecret                   = ""
            CertThumbprint                 = [System.String](Get-Field $t "CertThumbprint")
            Architecture                   = [System.String](Get-Field $t "Architecture" "x64")
            MinimumSupportedWindowsRelease = [System.String](Get-Field $t "MinimumSupportedWindowsRelease")
            IntuneWinPath                  = [System.String](Get-Field $t "IntuneWinPath")
            IconFolder                     = [System.String](Get-Field $t "IconFolder")
            ScopeTags                      = [System.String[]]@(Get-Field $t "ScopeTags" @())
        }
        if (Merge-Entry $tenantSection $key $wanted) { $tenantsAdded.Add($key) }
    }
    foreach ($s in @($Sites)) {
        $key = [System.String](Get-Field $s "Key")
        if ([System.String]::IsNullOrWhiteSpace($key)) { continue }
        $wanted = [ordered]@{
            Comment          = [System.String](Get-Field $s "Comment")
            AppFolder        = [System.String](Get-Field $s "AppFolder")
            DeploymentGroups = [System.String[]]@(Get-Field $s "DeploymentGroups" @())
            IconFolder       = [System.String](Get-Field $s "IconFolder")
        }
        if (Merge-Entry $siteSection $key $wanted) { $sitesAdded.Add($key) }
    }
    foreach ($d in @($Domains)) {
        $key = [System.String](Get-Field $d "Key")
        if ([System.String]::IsNullOrWhiteSpace($key)) { continue }
        $wanted = [ordered]@{
            isDistPath = [System.String](Get-Field $d "IsDistPath" (Get-Field $d "isDistPath"))
            AppFolder  = ""
            TagFolder  = [System.String](Get-Field $d "TagFolder")
        }
        if (Merge-Entry $domainSection $key $wanted) { $domainsAdded.Add($key) }
    }
    # Every domain's AppFolder from the bundle's real folder, as Wrapp writes it at every save (BundleService.CreateBundleAsync):
    # descriptive, but it must be true wherever the release was written.
    foreach ($entry in @($domainSection.PSObject.Properties)) {
        if ($entry.Name -eq "Comment" -or $entry.Value -isnot [System.Management.Automation.PSCustomObject]) { continue }
        $appFolder = Get-AlwaysBlueDomainAppFolder -Bundle $bundleDirectory -DistributionRoot ([System.String](Get-Field $entry.Value "isDistPath")) -Company $company -Name $name -FolderNameSpaces $FolderNameSpaces
        if ([System.String]::IsNullOrEmpty($appFolder)) { continue }
        $current = $entry.Value.PSObject.Properties | Where-Object { $_.Name -eq "AppFolder" } | Select-Object -First 1
        if ($null -eq $current) { $entry.Value | Add-Member -NotePropertyName "AppFolder" -NotePropertyValue $appFolder }
        else { $current.Value = $appFolder }
    }

    # Routing: a package that names no tenant (site). In order, mirroring what the Wrapp GUI does when it loads such a bundle:
    #  1. its legacy TargetTenants list (first entry), Intune only;
    #  2. the tenant (site) whose old-layout Assignments (Deployments) name the package, by PackageId or AppName;
    #  3. the policy's targets: every one of them, the package copied once per extra target (an explicit choice);
    #  4. the only candidate: the bundle's single tenant (site), else alwaysblue.json's single one.
    # Anything else stays unrouted with a warning: AlwaysBlue never guesses between several tenants, so a bundle that names
    # Dev and Prod is not published to both because nobody chose.
    $routed = [System.Collections.Generic.List[System.String]]::new()
    $unrouted = [System.Collections.Generic.List[System.String]]::new()
    $configuredTenants = @($Tenants | ForEach-Object { [System.String](Get-Field $_ "Key") } | Where-Object { $_ })
    $configuredSites = @($Sites | ForEach-Object { [System.String](Get-Field $_ "Key") } | Where-Object { $_ })
    $routes = @(
        @{ Section = "IntunePackager"; Key = "TenantId"; Env = $tenantSection; Legacy = "Assignments"; Targets = @($TargetTenants | Where-Object { $_ }); Own = $ownTenants; Configured = $configuredTenants; Noun = "tenant"; Policy = "Publish.Intune.Tenants" },
        @{ Section = "SCCMPackager"; Key = "SiteCode"; Env = $siteSection; Legacy = "Deployments"; Targets = @($TargetSites | Where-Object { $_ }); Own = $ownSites; Configured = $configuredSites; Noun = "site"; Policy = "Publish.ConfigMgr.Sites" }
    )
    foreach ($route in $routes) {
        $packager = Get-Field $config.Script $route.Section $null
        if ($null -eq $packager) { continue }
        $single = if (@($route.Own).Count -eq 1) { $route.Own[0] } elseif (@($route.Own).Count -eq 0 -and @($route.Configured).Count -eq 1) { $route.Configured[0] } else { $null }
        $result = [System.Collections.Generic.List[System.Object]]::new()
        foreach ($p in @(Get-Field $packager "Packages" @())) {
            if ($null -eq $p) { continue }
            if (-not [System.String]::IsNullOrWhiteSpace([System.String](Get-Field $p $route.Key))) { $result.Add($p); continue }
            $appName = [System.String](Get-Field $p "AppName")
            $packageId = [System.String](Get-Field $p "PackageId")

            $targets = @()
            $legacyTargets = @(Get-Field $p "TargetTenants" @() | Where-Object { $_ })
            if ($route.Key -eq "TenantId" -and $legacyTargets.Count -gt 0) { $targets = @($legacyTargets[0]) }
            if ($targets.Count -eq 0) {
                foreach ($entry in $route.Env.PSObject.Properties) {
                    if ($entry.Name -eq "Comment" -or $entry.Value -isnot [System.Management.Automation.PSCustomObject]) { continue }
                    $names = @(Get-Field $entry.Value $route.Legacy @() | Where-Object { $_ -and ((($packageId) -and [System.String]$_.PackageId -eq $packageId) -or [System.String]$_.AppName -eq $appName) })
                    if ($names.Count -gt 0) { $targets = @($entry.Name); break }
                }
            }
            if ($targets.Count -eq 0 -and @($route.Targets).Count -gt 0) { $targets = @($route.Targets) }
            if ($targets.Count -eq 0 -and $null -ne $single) { $targets = @($single) }

            if ($targets.Count -eq 0) {
                $candidates = if (@($route.Own).Count -gt 0) { $route.Own } else { $route.Configured }
                if (@($candidates).Count -gt 1) {
                    $unrouted.Add($appName)
                    Write-AlwaysBlueLog -Message "Environment: '$appName' names no $($route.Noun) and there are $(@($candidates).Count) to choose from ($($candidates -join ', ')); set the policy's $($route.Policy) to choose" -Level "Warn"
                }
                $result.Add($p)
                continue
            }
            $first = $true
            foreach ($target in $targets) {
                $copy = if ($first) { $p } else { $p | ConvertTo-Json -Depth 32 | ConvertFrom-Json }
                $copy | Add-Member -NotePropertyName $route.Key -NotePropertyValue $target -Force
                $result.Add($copy)
                $routed.Add("$($route.Section): $appName -> $target")
                $first = $false
            }
        }
        $packager | Add-Member -NotePropertyName "Packages" -NotePropertyValue $result.ToArray() -Force
    }

    Write-AlwaysBlueJsonFile -Path (Join-Path -Path (Join-Path -Path $Bundle -ChildPath "Script") -ChildPath "Config.json") -InputObject $config
    $summary = @()
    if ($tenantsAdded.Count) { $summary += "tenants added: $($tenantsAdded -join ', ')" }
    if ($sitesAdded.Count) { $summary += "sites added: $($sitesAdded -join ', ')" }
    if ($domainsAdded.Count) { $summary += "domains added: $($domainsAdded -join ', ')" }
    if ($routed.Count) { $summary += "routed: $($routed -join '; ')" }
    $detail = if ($summary.Count) { $summary -join "; " } else { "environment already complete" }
    Write-AlwaysBlueLog -Message "Environment: $detail"
    New-AlwaysBlueResult -Status "Succeeded" -Detail $detail -Properties @{
        TenantsAdded = $tenantsAdded.ToArray()
        SitesAdded   = $sitesAdded.ToArray()
        DomainsAdded = $domainsAdded.ToArray()
        Routed       = $routed.ToArray()
        Unrouted     = $unrouted.ToArray()
    }
}
