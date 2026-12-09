function New-AlwaysBlueBundle {
    <#
        .SYNOPSIS
            Starts a new version's bundle from an existing one, the way Wrapp's "Upgrade Installer" does: copy, then settle the binary folder.

        .DESCRIPTION
            The whole source bundle is copied (Script\.git included, so Wrapp's History keeps working). In the binary folder (B\ for Appease,
            Files\ for PSADT) every file is removed except the new installer and whatever the Keep globs name (transforms, patches).
            Version edits come later (Update-AlwaysBlueBundleVersion) so Prepare steps can run in between.
            When git is installed and the new bundle is not a repository yet, Script\ becomes one (git init, the folder the Wrapp GUI
            tracks); Invoke-AlwaysBluePrepare commits the release. Best-effort: without git the bundle is just not versioned (a warning).
            Returns BundlePath, BinaryDir, Repository (the git folder or $null), the old version and setup file, PlacedInstaller, Removed, Kept.

        .EXAMPLE
            New-AlwaysBlueBundle -Source D:\Bundles\7-Zip\24_09 -Destination D:\Bundles\7-Zip\25_01 -DotVersion 25.01 -Installer C:\Temp\7z2501-x64.msi -Keep '*.mst'
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Source,

        [Parameter(Mandatory = $true)]
        [System.String] $Destination,

        [Parameter(Mandatory = $true)]
        [System.String] $DotVersion,

        [Parameter(Mandatory = $false)]
        [System.String] $Installer,

        [Parameter(Mandatory = $false)]
        [System.String[]] $Keep = @(),

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter] $Force
    )

    $sourceConfig = Join-Path -Path (Join-Path -Path $Source -ChildPath "Script") -ChildPath "Config.json"
    if (-not (Test-Path -LiteralPath $sourceConfig -PathType "Leaf")) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB4005" -Message "Source is not a Wrapp bundle: $Source" -Category "ObjectNotFound"))
    }
    if (-not [System.String]::IsNullOrWhiteSpace($Installer) -and -not (Test-Path -LiteralPath $Installer -PathType "Leaf")) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB4005" -Message "Installer not found: $Installer" -Category "ObjectNotFound"))
    }
    if (Test-Path -LiteralPath $Destination) {
        if (-not $Force) { $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB4005" -Message "Bundle folder already exists: $Destination (use -Force)" -Category "ResourceExists")) }
        Remove-Item -LiteralPath $Destination -Recurse -Force
    }

    Write-AlwaysBlueLog -Message "Bundle: copying $Source -> $Destination"
    # A plain .NET copy: Copy-Item -Recurse takes twenty seconds on a PSADT bundle's 200 toolkit files in Windows PowerShell 5.1.
    # Hidden items (Script\.git) and empty folders (Shortcuts, Files) come along; read-only attributes do not.
    $sourceFull = [System.IO.Path]::GetFullPath($Source).TrimEnd("\")
    $destinationFull = [System.IO.Path]::GetFullPath($Destination).TrimEnd("\")
    [System.IO.Directory]::CreateDirectory($destinationFull) | Out-Null
    foreach ($dir in [System.IO.Directory]::EnumerateDirectories($sourceFull, "*", [System.IO.SearchOption]::AllDirectories)) {
        [System.IO.Directory]::CreateDirectory([System.IO.Path]::Combine($destinationFull, $dir.Substring($sourceFull.Length + 1))) | Out-Null
    }
    foreach ($file in [System.IO.Directory]::EnumerateFiles($sourceFull, "*", [System.IO.SearchOption]::AllDirectories)) {
        $target = [System.IO.Path]::Combine($destinationFull, $file.Substring($sourceFull.Length + 1))
        [System.IO.File]::Copy($file, $target, $true)
        [System.IO.File]::SetAttributes($target, [System.IO.FileAttributes]::Normal)
    }

    $config = Get-AlwaysBlueBundleConfig -Bundle $Destination
    if ($null -eq $config.App) { throw [System.IO.InvalidDataException]::new("Config.json has no App section") }
    $binaryDir = Join-Path -Path $Destination -ChildPath (Get-AlwaysBlueBinaryFolder -Config $config)
    if (-not (Test-Path -LiteralPath $binaryDir)) { New-Item -ItemType "Directory" -Path $binaryDir -Force | Out-Null }

    $placed = if ([System.String]::IsNullOrWhiteSpace($Installer)) { $null } else { [System.IO.Path]::GetFileName($Installer) }
    $oldSetup = $null
    foreach ($candidate in @([System.String]$config.App.MSIFile, [System.String]$config.App.EXEFile)) {
        if (-not [System.String]::IsNullOrWhiteSpace($candidate)) { $oldSetup = $candidate; break }
    }

    $keepSet = [System.Collections.Generic.HashSet[System.String]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($g in $Keep) { foreach ($f in @(Resolve-AlwaysBlueGlob -Glob (Join-Path -Path $binaryDir -ChildPath $g))) { $keepSet.Add($f) | Out-Null } }
    $removed = [System.Collections.Generic.List[System.String]]::new()
    $kept = [System.Collections.Generic.List[System.String]]::new()
    foreach ($file in @(Get-ChildItem -LiteralPath $binaryDir -Recurse -File)) {
        $rel = Get-AlwaysBlueRelativePath -Root $binaryDir -Path $file.FullName
        if ($keepSet.Contains($file.FullName)) { $kept.Add($rel); continue }
        if ($null -ne $placed -and [System.String]::Equals($file.Name, $placed, [System.StringComparison]::OrdinalIgnoreCase)) { continue }
        Remove-Item -LiteralPath $file.FullName -Force
        $removed.Add($rel)
    }
    if ($removed.Count -gt 0) { Write-AlwaysBlueLog -Message "Bundle: removed $($removed.Count) old binary file(s): $($removed -join ', ')" }
    if ($kept.Count -gt 0) { Write-AlwaysBlueLog -Message "Bundle: kept $($kept -join ', ')" }

    if ($null -ne $placed) {
        Copy-Item -LiteralPath $Installer -Destination (Join-Path -Path $binaryDir -ChildPath $placed) -Force
        Write-AlwaysBlueLog -Message "Bundle: placed $placed in $([System.IO.Path]::GetFileName($binaryDir))\"
    }

    $repository = $null
    try { $repository = Initialize-AlwaysBlueBundleRepository -Bundle $Destination }
    catch { Write-AlwaysBlueLog -Message "Bundle: git history could not be set up for $Destination ($($_.Exception.Message))" -Level "Warn" }

    New-AlwaysBlueResult -Status "Succeeded" -Detail "bundle copied to $Destination" -Properties @{
        BundlePath      = $Destination
        BinaryDir       = $binaryDir
        Repository      = $repository
        OldDotVersion   = [System.String]$config.App.DotVersion
        OldVersion      = [System.String]$config.App.Version
        OldSetupFile    = $oldSetup
        PlacedInstaller = $placed
        Removed         = [System.String[]]$removed.ToArray()
        Kept            = [System.String[]]$kept.ToArray()
    }
}
