function ConvertFrom-AlwaysBlueChocolateyVerification {
    <#
        .SYNOPSIS
            Reads the vendor download URLs and checksums from a package's legal\VERIFICATION.txt.

        .DESCRIPTION
            A package that embeds its installer (no download at install time) must say in VERIFICATION.txt where the
            moderators can download the same file and which checksum it has. Most follow the community template:

                32-Bit: <https://vendor.example/app.exe>
                64-Bit: <https://vendor.example/app-x64.exe>
                checksum type: sha256
                checksum32: 6435A470...
                checksum64: FD99E86F...

            Returns one object per URL with Architecture (from the label, else the file name), Url, Checksum and
            ChecksumType. Links to licence files and web pages (no installer extension) are left out. Free text that
            does not follow the template returns nothing.
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [AllowEmptyString()]
        [System.String] $Text
    )

    $installerExt = '\.(exe|msi|msix|msixbundle|appx|appxbundle|zip|7z)$'
    $checksumType = $null
    $checksums = @{}
    $found = [System.Collections.Generic.List[System.Object]]::new()
    foreach ($line in ($Text -split "`r?`n")) {
        if ($line -match '(?i)checksum\s*type\s*:\s*(\w+)') { $checksumType = $Matches[1].ToLowerInvariant(); continue }
        if ($line -match '(?i)checksum\s*(32|64)?\s*:\s*([0-9a-f]{32,128})\b') {
            $slot = if ($Matches[1]) { $Matches[1] } else { "any" }
            $checksums[$slot] = $Matches[2]
            continue
        }
        foreach ($m in [System.Text.RegularExpressions.Regex]::Matches($line, '<?(https?://[^\s<>]+)>?')) {
            $url = $m.Groups[1].Value.TrimEnd('.', ',', ')')
            $path = $url
            try { $path = ([System.Uri]$url).AbsolutePath } catch { $path = $url }
            if ($path -notmatch $installerExt) { continue }
            $label = $line.Substring(0, $m.Index)
            $arch = Get-AlwaysBlueChocolateyArchitecture -Text $label -Default ""
            if (-not $arch) { $arch = Get-AlwaysBlueChocolateyArchitecture -Text ([System.IO.Path]::GetFileName($path)) }
            $found.Add([PSCustomObject]@{ Architecture = $arch; Url = $url })
        }
    }
    foreach ($f in $found) {
        $slot = switch ($f.Architecture) { "x64" { "64" } "x86" { "32" } default { "any" } }
        $sum = $checksums[$slot]
        if (-not $sum -and $found.Count -eq 1) { $sum = @($checksums.Values)[0] }
        [PSCustomObject]@{
            Architecture = $f.Architecture
            Url          = $f.Url
            Checksum     = $sum
            ChecksumType = $checksumType
        }
    }
}
