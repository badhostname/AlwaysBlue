function Set-AlwaysBlueBundleIcon {
    <#
        .SYNOPSIS
            Gives a Wrapp bundle its icon: copies an image into <Bundle>\Icon and names it in Script\Config.json the way Wrapp does.

        .DESCRIPTION
            The image's type is read from its first bytes (PNG 89 50 4E 47, JPEG FF D8 FF), never from its name: the Catalog's
            cached icon is <app>.icon. The copy is Icon\<Name or App.Name, invalid file-name characters replaced>.png or .jpg;
            anything that is not PNG or JPEG fails with AB4004 (Intune's New-IntuneWin32AppIcon accepts nothing else).
            Config.json then gets App.IconFile = "Icon\<file>" (a backslash, Wrapp's form), App.IconUserChosen = true, and the
            same path in every Script.IntunePackager.Packages[].IconFile and Script.SCCMPackager.Packages[].Icon that is empty or
            missing (with -Force: all of them); a section the bundle lacks is left alone. Without -Force a bundle whose
            App.IconFile already names a file under it keeps that icon (Status Skipped).

        .EXAMPLE
            Set-AlwaysBlueBundleIcon -Bundle D:\Bundles\7-Zip\25_01 -Path C:\AB\Metadata\Icons\7zip.7zip.icon
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Bundle,

        [Parameter(Mandatory = $true)]
        [System.String] $Path,

        [Parameter(Mandatory = $false)]
        [System.String] $Name,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter] $Force
    )

    if (-not (Test-Path -LiteralPath $Path -PathType "Leaf")) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB4004" -Message "Icon file not found: $Path" -Category "ObjectNotFound" -TargetObject $Path))
    }

    # The image type from its first bytes: a cached icon carries no image extension, and a renamed .ico must not get through.
    $header = [System.Byte[]]::new(4)
    $read = 0
    $stream = [System.IO.File]::Open($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
    try { $read = $stream.Read($header, 0, 4) } finally { $stream.Dispose() }
    $extension = $null
    if ($read -ge 4 -and $header[0] -eq 0x89 -and $header[1] -eq 0x50 -and $header[2] -eq 0x4E -and $header[3] -eq 0x47) { $extension = ".png" }
    elseif ($read -ge 3 -and $header[0] -eq 0xFF -and $header[1] -eq 0xD8 -and $header[2] -eq 0xFF) { $extension = ".jpg" }
    if ($null -eq $extension) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB4004" -Message "Icon '$Path' is not a PNG or JPEG image; Intune accepts PNG and JPEG only" -Category "InvalidData" -TargetObject $Path))
    }

    $config = Get-AlwaysBlueBundleConfig -Bundle $Bundle
    $app = $config.App
    if ($null -eq $app) { throw [System.IO.InvalidDataException]::new("Config.json has no App section") }

    function Get-Prop ($Object, $PropName) {
        if ($null -eq $Object) { return $null }
        $p = $Object.PSObject.Properties[$PropName]
        if ($null -eq $p) { return $null }
        return $p.Value
    }
    function Set-Prop ($Object, $PropName, $Value) {
        $p = $Object.PSObject.Properties[$PropName]
        if ($null -eq $p) { $Object | Add-Member -MemberType "NoteProperty" -Name $PropName -Value $Value } else { $p.Value = $Value }
    }
    function Get-Items ($Object, $PropName) {
        $v = Get-Prop $Object $PropName
        if ($null -eq $v) { return @() }
        return @($v)
    }

    $bundleRoot = [System.IO.Path]::GetFullPath($Bundle)
    $current = [System.String](Get-Prop $app "IconFile")
    $hadIcon = -not (Test-AlwaysBlueUnset $current)
    if ($hadIcon -and -not $Force) {
        # Wrapp's reading: a relative path that stays inside the bundle. A rooted one, or one that climbs out, names nothing here.
        $inside = -not [System.IO.Path]::IsPathRooted($current) -and $current -notmatch '(^|[\\/])\.\.([\\/]|$)'
        if ($inside -and (Test-Path -LiteralPath (Join-Path -Path $bundleRoot -ChildPath $current) -PathType "Leaf")) {
            Write-AlwaysBlueLog -Message "Bundle: icon kept ($current)"
            return (New-AlwaysBlueResult -Status "Skipped" -Detail "bundle already has $current" -Properties @{ IconFile = $current; Replaced = $false })
        }
    }

    # The file stem: the caller's name, else the app's, with what a file name cannot hold replaced (spaces stay, as Wrapp keeps them).
    $stem = if ([System.String]::IsNullOrWhiteSpace($Name)) { [System.String](Get-Prop $app "Name") } else { $Name }
    if (Test-AlwaysBlueUnset $stem) { $stem = [System.IO.Path]::GetFileNameWithoutExtension($Path) }
    foreach ($c in [System.IO.Path]::GetInvalidFileNameChars()) { $stem = $stem.Replace($c, "_") }
    $stem = $stem.Trim().TrimEnd(".")
    if ([System.String]::IsNullOrWhiteSpace($stem)) { $stem = "Icon" }

    $iconDir = Join-Path -Path $bundleRoot -ChildPath "Icon"
    if (-not (Test-Path -LiteralPath $iconDir -PathType "Container")) { New-Item -ItemType "Directory" -Path $iconDir -Force | Out-Null }
    $target = Join-Path -Path $iconDir -ChildPath "$stem$extension"
    if (-not [System.String]::Equals([System.IO.Path]::GetFullPath($Path), $target, [System.StringComparison]::OrdinalIgnoreCase)) {
        Copy-Item -LiteralPath $Path -Destination $target -Force
    }
    $relative = "Icon\$stem$extension"

    Set-Prop $app "IconFile" $relative
    Set-Prop $app "IconUserChosen" $true
    $fields = 0
    $scriptSection = Get-Prop $config "Script"
    foreach ($pkg in (Get-Items (Get-Prop $scriptSection "IntunePackager") "Packages")) {
        if ($Force -or (Test-AlwaysBlueUnset (Get-Prop $pkg "IconFile"))) { Set-Prop $pkg "IconFile" $relative; $fields++ }
    }
    foreach ($pkg in (Get-Items (Get-Prop $scriptSection "SCCMPackager") "Packages")) {
        if ($Force -or (Test-AlwaysBlueUnset (Get-Prop $pkg "Icon"))) { Set-Prop $pkg "Icon" $relative; $fields++ }
    }
    Set-AlwaysBlueBundleConfig -Bundle $Bundle -Config $config

    $detail = if ($hadIcon -and $current -ne $relative) { "$relative replaced $current ($fields package field(s) set)" } else { "$relative set ($fields package field(s) set)" }
    Write-AlwaysBlueLog -Message "Bundle: icon $detail from $Path"
    New-AlwaysBlueResult -Status "Succeeded" -Detail $detail -Properties @{
        IconFile = $relative
        Replaced = $hadIcon
    }
}
