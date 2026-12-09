function Get-AlwaysBlueInstallerVersion {
    <#
        .SYNOPSIS
            Reads the versions an installer carries, whatever its type: an .msi's ProductVersion, an .exe or .dll's
            version resource (ProductVersion, then FileVersion), an .msix or .appx package's Identity version (and
            their bundles'). Returns one entry per version found (Version as dotted numbers, From saying where it was
            read), empty when the file carries none: an .msp, a .zip or other archive, an .exe without a version
            resource, or a version of only zeros.
    #>
    [OutputType([System.Object[]])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Path,

        # An MSI's properties when the caller has read them already (Test-AlwaysBlueDownload does).
        [Parameter(Mandatory = $false)]
        [System.Collections.IDictionary] $MsiProperties
    )

    $raw = [System.Collections.Generic.List[System.Object]]::new()
    $extension = [System.IO.Path]::GetExtension($Path).ToLowerInvariant()
    switch ($extension) {
        ".msi" {
            $props = $MsiProperties
            if ($null -eq $props) { $props = Get-AlwaysBlueMsiProperty -Path $Path -Name "ProductVersion" }
            $raw.Add(@{ Text = $props["ProductVersion"]; From = "MSI ProductVersion" })
        }
        { @(".exe", ".dll") -contains $_ } {
            $info = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($Path)
            $raw.Add(@{ Text = $info.ProductVersion; From = "file ProductVersion" })
            $raw.Add(@{ Text = $info.FileVersion; From = "file FileVersion" })
        }
        { @(".msix", ".appx", ".msixbundle", ".appxbundle") -contains $_ } {
            Add-Type -AssemblyName "System.IO.Compression.FileSystem"
            $zip = [System.IO.Compression.ZipFile]::OpenRead($Path)
            try {
                $entry = $zip.GetEntry("AppxManifest.xml")
                if ($null -eq $entry) { $entry = $zip.GetEntry("AppxMetadata/AppxBundleManifest.xml") }
                if ($null -ne $entry) {
                    # A downloaded manifest: no DTD, no external entities.
                    $settings = New-Object -TypeName "System.Xml.XmlReaderSettings"
                    $settings.DtdProcessing = [System.Xml.DtdProcessing]::Prohibit
                    $settings.XmlResolver = $null
                    $stream = $entry.Open()
                    try {
                        $reader = [System.Xml.XmlReader]::Create($stream, $settings)
                        $doc = New-Object -TypeName "System.Xml.XmlDocument"
                        $doc.Load($reader)
                    }
                    finally { $stream.Dispose() }
                    $identity = $doc.SelectSingleNode("/*[local-name()='Package' or local-name()='Bundle']/*[local-name()='Identity']")
                    if ($null -ne $identity) { $raw.Add(@{ Text = $identity.GetAttribute("Version"); From = "package Identity version" }) }
                }
            }
            finally { $zip.Dispose() }
        }
    }

    # Vendors write "1, 2, 3, 4", "8.7.4 (64-bit)" or "v2.1": keep the leading dotted numbers, drop what only repeats.
    $found = [System.Collections.Generic.List[System.Object]]::new()
    foreach ($r in $raw) {
        if ([System.String]::IsNullOrWhiteSpace($r.Text)) { continue }
        $m = [System.Text.RegularExpressions.Regex]::Match([System.String]$r.Text, '\d+(\s*[.,]\s*\d+)+')
        if (-not $m.Success) { continue }
        $version = [System.Text.RegularExpressions.Regex]::Replace($m.Value, '\s*[.,]\s*', '.')
        if ($version -notmatch '[1-9]') { continue }
        if (@($found | Where-Object { $_.Version -eq $version }).Count -gt 0) { continue }
        $found.Add([PSCustomObject]@{ Version = $version; From = $r.From })
    }
    return $found.ToArray()
}
