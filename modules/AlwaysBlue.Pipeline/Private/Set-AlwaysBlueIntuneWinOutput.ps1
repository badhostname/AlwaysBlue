function Set-AlwaysBlueIntuneWinOutput {
    <#
        .SYNOPSIS
            Records where the bundle's .intunewin goes: Script.IntunePackager.Output in Config.json, as Wrapp 1.0.15 writes it.

        .DESCRIPTION
            Wrapp's IntuneWinOutput (GUI) writes Output { Path, Source, Root, Layout } at every save, and the module's
            Resolve-WrappIntuneWinOutput reads only Path. AlwaysBlue writes the folder it wraps to as a bundle's own choice:
            Path = the absolute folder, Source = Custom, Root = the folder, Layout = Direct (the file goes in the folder itself),
            so Invoke-WrappPackaging at Publish wraps there too rather than into its own fallback beside the bundle. An Output
            block already there is replaced; a bundle without Script.IntunePackager is left alone (Status Skipped).
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Bundle,

        [Parameter(Mandatory = $true)]
        [System.String] $Path
    )

    # Absolute, against the PowerShell location (not the process's current directory) for a relative value.
    $folder = [System.IO.Path]::GetFullPath($PSCmdlet.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path.Trim())).TrimEnd("\", "/")
    if ($folder.EndsWith(":")) { $folder += "\" }
    $config = Get-AlwaysBlueBundleConfig -Bundle $Bundle
    $scriptSection = if ($null -ne $config.PSObject.Properties["Script"]) { $config.Script } else { $null }
    $packager = if ($null -ne $scriptSection -and $null -ne $scriptSection.PSObject.Properties["IntunePackager"]) { $scriptSection.IntunePackager } else { $null }
    if ($null -eq $packager) {
        Write-AlwaysBlueLog -Message "Bundle: no Script.IntunePackager section; the .intunewin output folder is not recorded"
        return (New-AlwaysBlueResult -Status "Skipped" -Detail "no Script.IntunePackager section" -Properties @{ Path = $null })
    }

    # Wrapp's property order (IntuneOutputSection): Path, Source, Root, Layout.
    $output = [PSCustomObject][ordered]@{ Path = $folder; Source = "Custom"; Root = $folder; Layout = "Direct" }
    $existing = $packager.PSObject.Properties["Output"]
    if ($null -eq $existing) { $packager | Add-Member -MemberType "NoteProperty" -Name "Output" -Value $output }
    else { $existing.Value = $output }
    Set-AlwaysBlueBundleConfig -Bundle $Bundle -Config $config

    Write-AlwaysBlueLog -Message "Bundle: .intunewin output folder $folder (Script.IntunePackager.Output)"
    New-AlwaysBlueResult -Status "Succeeded" -Detail "output folder $folder" -Properties @{ Path = $folder }
}
