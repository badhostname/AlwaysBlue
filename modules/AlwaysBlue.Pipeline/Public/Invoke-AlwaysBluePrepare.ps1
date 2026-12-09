function Invoke-AlwaysBluePrepare {
    <#
        .SYNOPSIS
            The whole Prepare stage in one call: upgrade a bundle to a new version, run the catalog's Prepare steps, apply the version, write the marker.

        .DESCRIPTION
            Packaging is a catalog entry's Packaging block (as ConvertFrom-Json gives it): Prepare.PlaceInstaller (default true), Prepare.Keep,
            Prepare.SetupFile, Prepare.Steps, InstallArgs, Placeholders. In order: New-AlwaysBlueBundle (copy Source to Destination, place the
            installer, settle the binary folder), a clean staging folder, each step through Invoke-AlwaysBluePrepareStep, the installer file
            resolved (SetupFile glob in the binary folder, else the placed installer), Update-AlwaysBlueBundleVersion, the icon, a warning for
            placeholders still literal, and Script\AlwaysBlue.json with version, hash and source. Staging is removed afterwards; a failed bundle
            stays for diagnosis.

            The icon: -IconFile is an image the orchestrator resolved from the Catalog's metadata (PNG or JPEG by its bytes; the cached
            file is <app>.icon). Set-AlwaysBlueBundleIcon copies it to Icon\<App.Name>.png (or .jpg) and names it in Config.json
            (App.IconFile, IconUserChosen, the packages' empty IconFile and Icon fields). A bundle that already carries an icon (a
            Wrapp-authored template, the previous version) keeps it unless -IconChosen says a technician picked this image for the app
            in AlwaysBlue. An icon that is missing or not an image warns and never fails the run. {{Icon}} in a step is the image's path;
            a SetIcon step is the explicit form. The result's IconFile is the bundle's icon (relative, Icon\x.png), null when it has none.

            As the Wrapp GUI does at save: Shortcuts\Install.lnk and Uninstall.lnk are written when missing (Set-AlwaysBlueBundleShortcut;
            a shortcut the bundle carries is kept unless it is an earlier Wrapp default), every Domain's AppFolder is computed from the
            bundle's real folder (Set-AlwaysBlueBundleEnvironment, with -Environment), and with -IntuneWinOutput the .intunewin folder is
            recorded as Script.IntunePackager.Output.

            Then, after the marker: the scripts are signed when -SigningThumbprint is given (Set-AlwaysBlueScriptSignature; a script that
            cannot be signed fails the run with AB9005), and the release is committed to the bundle's git history ("AlwaysBlue: <Name> <DotVersion>"
            by AlwaysBlue <alwaysblue@localhost>; best-effort, never failing the run). The marker records TemplateCommit (HEAD of the source
            bundle's repository when it has one) and BundleCommit (the release's commit). When the previous version was filled from a
            template whose HEAD has moved since, Prepare warns "template changed since the last release".

        .EXAMPLE
            $packaging = (Get-Content .\catalog\GoogleChrome.json -Raw | ConvertFrom-Json).Packaging
            Invoke-AlwaysBluePrepare -Packaging $packaging -Installer C:\dl\googlechromeenterprisebundle64.zip -DotVersion 156.0.8078.48 `
                -Source \\fs\bundles\Chrome\template -Destination D:\Bundles\Chrome\156_0_8078_48 -Name GoogleChrome -Company Google
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.Object] $Packaging,

        [Parameter(Mandatory = $true)]
        [System.String] $Installer,

        [Parameter(Mandatory = $true)]
        [System.String] $DotVersion,

        [Parameter(Mandatory = $true)]
        [System.String] $Source,

        [Parameter(Mandatory = $true)]
        [System.String] $Destination,

        [Parameter(Mandatory = $false)]
        [System.String] $Previous,

        [Parameter(Mandatory = $true)]
        [System.String] $Name,

        [Parameter(Mandatory = $true)]
        [System.String] $Company,

        # The application's display name (the policy's DisplayName), for a bundle that names none itself (a built-in template).
        # -Name stays the policy's name: the marker and the step context use it.
        [Parameter(Mandatory = $false)]
        [System.String] $DisplayName,

        [Parameter(Mandatory = $false)]
        [System.String] $Sha256,

        [Parameter(Mandatory = $false)]
        [System.Guid] $AlwaysBlueId = [System.Guid]::Empty,

        [Parameter(Mandatory = $false)]
        [System.String] $CatalogDir,

        [Parameter(Mandatory = $false)]
        [System.String] $StagingPath,

        [Parameter(Mandatory = $false)]
        [System.Collections.IDictionary] $Placeholders = @{},

        [Parameter(Mandatory = $false)]
        [System.String] $RunId,

        # Tenants, Sites, Domains (alwaysblue.json's) and TargetTenants, TargetSites (the policy's): passed to
        # Set-AlwaysBlueBundleEnvironment after the version fill, so the bundle carries where it publishes.
        [Parameter(Mandatory = $false)]
        [System.Object] $Environment,

        # Detection mode to use when the policy says FromTemplate: a built-in template's own (New-AlwaysBlueTemplateBundle's
        # DefaultDetection), since it has no detection of its own to keep.
        [Parameter(Mandatory = $false)]
        [System.String] $DefaultDetectionMode,

        # The built-in template the policy uses (Packaging.Source BuiltIn), with -TemplatesPath. A release upgraded from the
        # previous version's bundle is not reassembled from the template, but its default detection still applies: without it an
        # MSI's detection would keep the previous version's ProductCode. Read from <TemplatesPath>\<name>\template.json when
        # -DefaultDetectionMode is not given.
        [Parameter(Mandatory = $false)]
        [System.String] $BuiltInTemplate,

        [Parameter(Mandatory = $false)]
        [System.String] $TemplatesPath,

        # Code signing (Features.SignScripts): the thumbprint of a code-signing certificate in CurrentUser\My or LocalMachine\My.
        # Script\*.ps1 and Invoke-AppDeployToolkit.ps1 are signed as the last step, after the marker is written.
        [Parameter(Mandatory = $false)]
        [System.String] $SigningThumbprint,

        [Parameter(Mandatory = $false)]
        [System.String] $TimestampServer,

        # The app's icon as an image file (PNG or JPEG; the Catalog's cache names it <app>.icon), resolved by the orchestrator from the
        # metadata. Absent or missing: the bundle keeps whatever icon it has. Steps see it as {{Icon}}.
        [Parameter(Mandatory = $false)]
        [System.String] $IconFile,

        # A technician chose this icon for the app in AlwaysBlue: it replaces the icon the template or the previous bundle carries.
        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter] $IconChosen,

        # The folder the .intunewin is wrapped to (the Package stage's output folder). Recorded as Script.IntunePackager.Output
        # (Path and Root = the absolute folder, Source Custom, Layout Direct), so Wrapp's own packaging at Publish wraps there too.
        # Absent: the bundle's Output block is left as it is.
        [Parameter(Mandatory = $false)]
        [System.String] $IntuneWinOutput
    )

    function Get-Spec ($Object, $Name, $Default) {
        if ($null -eq $Object) { return $Default }
        $p = $Object.PSObject.Properties[$Name]
        if ($null -eq $p -or $null -eq $p.Value) { return $Default }
        return $p.Value
    }
    $prepare = Get-Spec $Packaging "Prepare" $null
    $placeInstaller = [System.Boolean](Get-Spec $prepare "PlaceInstaller" $true)
    $keep = [System.String[]]@(Get-Spec $prepare "Keep" @())
    $setupGlob = [System.String](Get-Spec $prepare "SetupFile" "")
    $steps = @(Get-Spec $prepare "Steps" @())
    $installArgs = [System.String](Get-Spec $Packaging "InstallArgs" "")
    $extra = Get-Spec $Packaging "Placeholders" $null

    $wrappVersion = ConvertTo-AlwaysBlueWrappVersion -DotVersion $DotVersion
    $sourceKind = if (-not [System.String]::IsNullOrWhiteSpace($Previous) -and [System.String]::Equals([System.IO.Path]::GetFullPath($Previous), [System.IO.Path]::GetFullPath($Source), [System.StringComparison]::OrdinalIgnoreCase)) { "previous version" } else { "template" }

    # What this release is filled from, for the marker: the source's commit when it is a repository (a Wrapp-authored template or the
    # previous version), null for a built-in template seed. A template whose HEAD moved since the previous release is worth a look.
    $templateCommit = $null
    $templateChanged = $false
    try {
        $templateCommit = Get-AlwaysBlueGitHead -Path (Get-AlwaysBlueBundleRepository -Bundle $Source)
        if ($sourceKind -eq "template" -and -not [System.String]::IsNullOrWhiteSpace($Previous)) {
            $previousMarker = (Test-AlwaysBlueBundle -Path $Previous).Marker
            $previousTemplate = if ($null -ne $previousMarker -and $null -ne $previousMarker.PSObject.Properties["TemplateCommit"]) { [System.String]$previousMarker.TemplateCommit } else { "" }
            if (-not [System.String]::IsNullOrWhiteSpace($previousTemplate) -and -not [System.String]::IsNullOrWhiteSpace($templateCommit) -and -not [System.String]::Equals($previousTemplate, $templateCommit, [System.StringComparison]::OrdinalIgnoreCase)) {
                $templateChanged = $true
                Write-AlwaysBlueLog -Message "Prepare: template changed since the last release ($Source is at $($templateCommit.Substring(0, 7)); the previous version was filled from $($previousTemplate.Substring(0, [System.Math]::Min(7, $previousTemplate.Length)))). Review the bundle before it ships." -Level "Warn"
            }
        }
    }
    catch { Write-AlwaysBlueLog -Message "Prepare: bundle history could not be read ($($_.Exception.Message))" -Level "Warn" }

    $bundleParams = @{ Source = $Source; Destination = $Destination; DotVersion = $DotVersion; Keep = $keep; Force = $true }
    if ($placeInstaller) { $bundleParams["Installer"] = $Installer }
    $upgrade = New-AlwaysBlueBundle @bundleParams
    $binaryDir = $upgrade.BinaryDir

    $staging = if ([System.String]::IsNullOrWhiteSpace($StagingPath)) { Join-Path -Path (Join-Path -Path ([System.IO.Path]::GetDirectoryName($Destination.TrimEnd("\"))) -ChildPath "_staging") -ChildPath $wrappVersion } else { $StagingPath }
    if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
    New-Item -ItemType "Directory" -Path $staging -Force | Out-Null

    $config = $upgrade | Select-Object -ExpandProperty "BundlePath" | ForEach-Object { Get-AlwaysBlueBundleConfig -Bundle $_ }
    $placedIsMsi = $null -ne $upgrade.PlacedInstaller -and (@(".msi", ".msp") -contains [System.IO.Path]::GetExtension($upgrade.PlacedInstaller).ToLowerInvariant())
    $values = @{
        Company      = $(if (Test-AlwaysBlueUnset $config.App.Company) { $Company } else { [System.String]$config.App.Company })
        Name         = $(if (Test-AlwaysBlueUnset $config.App.Name) { $(if ([System.String]::IsNullOrWhiteSpace($DisplayName)) { $Name } else { $DisplayName }) } else { [System.String]$config.App.Name })
        Version      = $wrappVersion
        DotVersion   = $DotVersion
        Language     = $(if (Test-AlwaysBlueUnset $config.App.Language) { "" } else { [System.String]$config.App.Language })
        GUID         = $(if (Test-AlwaysBlueUnset $config.App.GUID) { "" } else { [System.String]$config.App.GUID })
        EXEFile      = $(if ($null -ne $upgrade.PlacedInstaller -and -not $placedIsMsi) { $upgrade.PlacedInstaller } else { "" })
        MSIFile      = $(if ($placedIsMsi) { $upgrade.PlacedInstaller } else { "" })
        InstallArgs  = $installArgs
        # The built-in templates' uninstall knobs; empty = the script's own fallback ("<Name>*", the entry's quiet uninstall).
        UninstallMatch = ""
        UninstallArgs  = ""
        Sha256       = [System.String]$Sha256
        AlwaysBlueId = $(if ($AlwaysBlueId -ne [System.Guid]::Empty) { $AlwaysBlueId.ToString() } else { "" })
        Installer    = $Installer
        Staging      = $staging
        Bundle       = $upgrade.BundlePath
        Binaries     = $binaryDir
        Previous     = [System.String]$Previous
        Icon         = [System.String]$IconFile
    }
    if ($null -ne $extra) { foreach ($p in $extra.PSObject.Properties) { $values[$p.Name] = [System.String]$p.Value } }
    if ($null -ne $Placeholders) { foreach ($k in $Placeholders.Keys) { $values[[System.String]$k] = [System.String]$Placeholders[$k] } }
    # Wrapp's endpoint folders (its seed defaults): built-ins always replace, so an unsupplied value would blank {{TagFolder}}
    # in the Appease.ps1 and DetectScript.ps1 a built-in template copies from Wrapp.
    if ([System.String]::IsNullOrWhiteSpace($values["TagFolder"])) { $values["TagFolder"] = 'C:\Wrapp\Tag' }
    if ([System.String]::IsNullOrWhiteSpace($values["LocalAppFolder"])) { $values["LocalAppFolder"] = 'C:\Wrapp\Apps' }

    $context = @{
        Installer = $Installer; Staging = $staging; Bundle = $upgrade.BundlePath; Binaries = $binaryDir; Previous = $Previous
        Version = $wrappVersion; DotVersion = $DotVersion; Name = $Name; Company = $Company; Sha256 = $Sha256; CatalogDir = $CatalogDir
        Icon = [System.String]$IconFile
    }

    try {
        $stepsRun = 0
        for ($i = 0; $i -lt $steps.Count; $i++) {
            Write-AlwaysBlueLog -Message "Prepare: step $($i + 1) of $($steps.Count) ($(Get-AlwaysBlueStepValue -Step $steps[$i] -Name 'Do'))"
            Invoke-AlwaysBluePrepareStep -Step $steps[$i] -Context $context -Values $values
            $stepsRun++
        }

        $setupFile = $upgrade.PlacedInstaller
        if (-not [System.String]::IsNullOrWhiteSpace($setupGlob)) {
            $glob = Expand-AlwaysBluePlaceholder -InputObject $setupGlob -Values $values
            $found = @(Resolve-AlwaysBlueGlob -Glob (Join-Path -Path $binaryDir -ChildPath $glob))
            if ($found.Count -eq 0) { $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB4004" -Message "Prepare.SetupFile '$setupGlob' matched nothing in $binaryDir" -Category "ObjectNotFound")) }
            if ($found.Count -gt 1) { $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB4004" -Message "Prepare.SetupFile '$setupGlob' matched $($found.Count) files; it must name one" -Category "InvalidData")) }
            $setupFile = Get-AlwaysBlueRelativePath -Root $binaryDir -Path $found[0]
        }
        if ([System.String]::IsNullOrWhiteSpace($setupFile)) {
            $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB4004" -Message "No installer in the binary folder: set Prepare.PlaceInstaller or Prepare.SetupFile" -Category "InvalidData"))
        }
        $values["SetupFile"] = $setupFile
        # The installer a step extracted is the one the scripts must name: EXEFile/MSIFile follow the resolved setup file.
        if (@(".msi", ".msp") -contains [System.IO.Path]::GetExtension($setupFile).ToLowerInvariant()) { $values["MSIFile"] = $setupFile; $values["EXEFile"] = "" }
        else { $values["EXEFile"] = $setupFile; $values["MSIFile"] = "" }

        $null = Update-AlwaysBlueBundleVersion -Bundle $upgrade.BundlePath -DotVersion $DotVersion -SetupFile $setupFile -OldDotVersion $upgrade.OldDotVersion -OldVersion $upgrade.OldVersion -Placeholders $values

        # Shortcuts\Install.lnk and Uninstall.lnk, as the Wrapp GUI writes them: only the missing (or Wrapp-superseded) ones; a
        # shortcut that cannot be written is a warning.
        try { $null = Set-AlwaysBlueBundleShortcut -Bundle $upgrade.BundlePath }
        catch { Write-AlwaysBlueLog -Message "Prepare: shortcuts not written ($($_.Exception.Message))" -Level "Warn" }

        # The icon, after the fill (App.Name is final by now, and it names the file). Never the end of a run: a bundle without an
        # icon still installs; Intune shows a blank tile until the next release.
        $iconResult = $null
        if (-not [System.String]::IsNullOrWhiteSpace($IconFile)) {
            if (Test-Path -LiteralPath $IconFile -PathType "Leaf") {
                try {
                    $iconResult = Set-AlwaysBlueBundleIcon -Bundle $upgrade.BundlePath -Path $IconFile -Force:$IconChosen
                    Write-AlwaysBlueLog -Message "Prepare: icon $($iconResult.Detail)"
                }
                catch { Write-AlwaysBlueLog -Message "Prepare: the icon could not be set ($($_.Exception.Message)); the bundle keeps what it had" -Level "Warn" }
            }
            else { Write-AlwaysBlueLog -Message "Prepare: icon file not found: $IconFile; the bundle keeps what it had" -Level "Warn" }
        }

        if ($null -ne $Environment) {
            $envParams = @{ Bundle = $upgrade.BundlePath }
            foreach ($k in @("Tenants", "Sites", "Domains", "TargetTenants", "TargetSites")) {
                $v = Get-Spec $Environment $k $null
                if ($null -ne $v) { $envParams[$k] = @($v) }
            }
            $null = Set-AlwaysBlueBundleEnvironment @envParams
        }

        if (-not [System.String]::IsNullOrWhiteSpace($IntuneWinOutput)) {
            $null = Set-AlwaysBlueIntuneWinOutput -Bundle $upgrade.BundlePath -Path $IntuneWinOutput
        }

        $detection = Get-Spec $Packaging "Detection" $null
        $detectionMode = [System.String](Get-Spec $detection "Mode" "FromTemplate")
        if ([System.String]::IsNullOrWhiteSpace($DefaultDetectionMode) -and -not [System.String]::IsNullOrWhiteSpace($BuiltInTemplate) -and -not [System.String]::IsNullOrWhiteSpace($TemplatesPath)) {
            $DefaultDetectionMode = Get-AlwaysBlueTemplateDefaultDetection -Template $BuiltInTemplate -TemplatesPath $TemplatesPath
        }
        if (([System.String]::IsNullOrWhiteSpace($detectionMode) -or $detectionMode -eq "FromTemplate") -and -not [System.String]::IsNullOrWhiteSpace($DefaultDetectionMode)) {
            $detectionMode = $DefaultDetectionMode
            # A template's default Msi detection only applies to an MSI release (psadt-v4 takes either installer): an EXE keeps the
            # template's detection and the policy should choose FileVersion or RegistryDisplayVersion.
            if ($detectionMode -eq "Msi" -and -not [System.String]::IsNullOrWhiteSpace($setupFile) -and (@(".msi", ".msp") -notcontains [System.IO.Path]::GetExtension($setupFile).ToLowerInvariant())) {
                Write-AlwaysBlueLog -Message "Prepare: the template's default Msi detection does not apply to $setupFile; set Packaging.Detection.Mode to FileVersion or RegistryDisplayVersion" -Level "Warn"
                $detectionMode = "FromTemplate"
            }
        }
        if (-not [System.String]::IsNullOrWhiteSpace($detectionMode) -and $detectionMode -ne "FromTemplate") {
            $detParams = @{ Bundle = $upgrade.BundlePath; Mode = $detectionMode; DotVersion = $DotVersion }
            $pattern = [System.String](Get-Spec $detection "DisplayNamePattern" "")
            $detPath = [System.String](Get-Spec $detection "Path" "")
            if ($pattern) { $detParams["DisplayNamePattern"] = Expand-AlwaysBluePlaceholder -InputObject $pattern -Values $values }
            if ($detPath) { $detParams["Path"] = Expand-AlwaysBluePlaceholder -InputObject $detPath -Values $values }
            $null = Set-AlwaysBlueDetection @detParams
        }

        $null = Remove-AlwaysBlueUnfilledAssignment -Bundle $upgrade.BundlePath

        # What the bundle ships with: the icon set above, else one a step or the source bundle left (an existing file under the bundle).
        $bundleIcon = $null
        if ($null -ne $iconResult) { $bundleIcon = [System.String]$iconResult.IconFile }
        else {
            $finalApp = (Get-AlwaysBlueBundleConfig -Bundle $upgrade.BundlePath).App
            $named = if ($null -ne $finalApp -and $null -ne $finalApp.PSObject.Properties["IconFile"]) { [System.String]$finalApp.IconFile } else { "" }
            if (-not (Test-AlwaysBlueUnset $named) -and -not [System.IO.Path]::IsPathRooted($named) -and $named -notmatch '(^|[\\/])\.\.([\\/]|$)' -and (Test-Path -LiteralPath (Join-Path -Path $upgrade.BundlePath -ChildPath $named) -PathType "Leaf")) { $bundleIcon = $named }
        }

        $info = Test-AlwaysBlueBundle -Path $upgrade.BundlePath
        if ($info.AllPlaceholders.Count -gt 0) {
            Write-AlwaysBlueLog -Message "Prepare: placeholders still literal after the fill: $($info.AllPlaceholders -join ', ') (unknown names, or values left empty)" -Level "Warn"
        }
        foreach ($s in $info.StaleVersions) {
            Write-AlwaysBlueLog -Message "Prepare: $($s.Field) still says $($s.Found) ('$($s.Value)'); fix it in the template or previous bundle, the upgrade only replaces the bundle's own version" -Level "Warn"
        }

        $marker = [PSCustomObject]@{
            App          = $Name
            AlwaysBlueId = $AlwaysBlueId.ToString()
            Version      = $DotVersion
            DotVersion   = $DotVersion
            WrappVersion = $wrappVersion
            Sha256       = [System.String]$Sha256
            Installer    = $setupFile
            Source       = $Source
            SourceKind   = $sourceKind
            PreparedUtc  = [System.DateTime]::UtcNow.ToString("o")
            RunId        = [System.String]$RunId
            TemplateCommit = $templateCommit
            BundleCommit = $null
        }
        $markerPath = Join-Path -Path (Join-Path -Path $upgrade.BundlePath -ChildPath "Script") -ChildPath "AlwaysBlue.json"
        Write-AlwaysBlueJsonFile -Path $markerPath -InputObject $marker

        # Signing last: every script is final now (the marker is not a script and stays unsigned).
        $signing = $null
        if (-not [System.String]::IsNullOrWhiteSpace($SigningThumbprint)) {
            $signParams = @{ Bundle = $upgrade.BundlePath; Thumbprint = $SigningThumbprint.Trim() }
            if (-not [System.String]::IsNullOrWhiteSpace($TimestampServer)) { $signParams["TimestampServer"] = $TimestampServer }
            $signing = Set-AlwaysBlueScriptSignature @signParams
            if ($signing.Status -ne "Succeeded") {
                $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9005" -Message "Scripts could not be signed: $($signing.Detail)" -Category "SecurityError" -TargetObject $upgrade.BundlePath))
            }
        }

        # The release's commit (best-effort). The commit's own id cannot be inside the commit: the marker is rewritten with it afterwards,
        # so the working tree is one file ahead of HEAD until the next release (or the Wrapp GUI) commits.
        $bundleCommit = $null
        try { $bundleCommit = Save-AlwaysBlueBundleCommit -Bundle $upgrade.BundlePath -Message "AlwaysBlue: $Name $DotVersion" }
        catch { Write-AlwaysBlueLog -Message "Prepare: the release could not be committed ($($_.Exception.Message))" -Level "Warn" }
        if (-not [System.String]::IsNullOrWhiteSpace($bundleCommit)) {
            $marker.BundleCommit = $bundleCommit
            Write-AlwaysBlueJsonFile -Path $markerPath -InputObject $marker
        }
    }
    finally {
        try { if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction "SilentlyContinue" } } catch { Write-Verbose -Message "staging cleanup: $($_.Exception.Message)" }
    }

    New-AlwaysBlueResult -Status "Succeeded" -Detail "bundle at $($upgrade.BundlePath) (from the $sourceKind; installer $setupFile)" -Properties @{
        BundlePath      = $upgrade.BundlePath
        BinaryDir       = $binaryDir
        SetupFile       = $setupFile
        SourceKind      = $sourceKind
        StepsRun        = $stepsRun
        Marker          = $marker
        TemplateCommit  = $templateCommit
        BundleCommit    = $bundleCommit
        TemplateChanged = $templateChanged
        Signed          = $(if ($null -ne $signing) { [System.String[]]$signing.Signed } else { $null })
        IconFile        = $bundleIcon
    }
}
