function ConvertTo-AlwaysBlueVersion {
    <#
        .SYNOPSIS
            Parses a vendor version string under one of four schemes into a comparable object.

        .DESCRIPTION
            Vendor versions are not SemVer. The catalog entry names a scheme:
              SystemVersion  dotted numeric parts, optional leading "v" ("8.8.1", "26.001.21662", "1.2.3.4")
              SemVer         SemVer 2.0 with prerelease and build metadata ("1.4.0-beta.2+sha.abc")
              Pattern        a regex with named groups major, minor, patch, build and optionally prerelease;
                             trailing groups that did not match are dropped, a gap before a later group reads as zero
              Date           a date; year, month, day become the parts
            Returns Raw, Scheme, Parts ([long[]]), Prerelease ($null for a release) and DotVersion. Parts are what compares; DotVersion is
            what bundles, folder names and app names show: for SystemVersion the vendor's own digits ("26.05" stays 26.05, a leading
            "v" dropped), for the other schemes the parts joined by dots.

        .EXAMPLE
            ConvertTo-AlwaysBlueVersion -Version "26.001.21662" -Scheme SystemVersion
            Parts 26, 1, 21662; DotVersion "26.001.21662".

        .EXAMPLE
            ConvertTo-AlwaysBlueVersion -Version "2026.10b" -Scheme Pattern -Pattern '^(?<major>\d{4})\.(?<minor>\d+)(?<prerelease>[a-z])?$'
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true, Position = 0, ValueFromPipeline = $true)]
        [AllowEmptyString()]
        [System.String] $Version,

        [Parameter(Mandatory = $false, Position = 1)]
        [ValidateSet("SystemVersion", "SemVer", "Pattern", "Date")]
        [System.String] $Scheme = "SystemVersion",

        [Parameter(Mandatory = $false)]
        [System.String] $Pattern
    )

    process {
        $text = if ($null -eq $Version) { "" } else { $Version.Trim() }
        if ($text.Length -eq 0) {
            $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB2004" -Message "Version is empty" -Category "InvalidData"))
        }
        $parts = [System.Collections.Generic.List[long]]::new()
        $prerelease = $null
        $dotVersion = $null

        switch ($Scheme) {
            "SystemVersion" {
                $t = if ($text.StartsWith("v") -or $text.StartsWith("V")) { $text.Substring(1) } else { $text }
                foreach ($piece in $t.Split(".")) {
                    $n = 0L
                    if ($piece -notmatch '^\d+$' -or -not [System.Int64]::TryParse($piece, [ref]$n)) {
                        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB2004" -Message "'$text' is not a dotted numeric version" -Category "InvalidData"))
                    }
                    $parts.Add($n)
                }
                $dotVersion = $t
            }
            "SemVer" {
                $rx = '^v?(?<major>0|[1-9]\d*)\.(?<minor>0|[1-9]\d*)\.(?<patch>0|[1-9]\d*)(?:-(?<pre>[0-9A-Za-z.-]+))?(?:\+(?<build>[0-9A-Za-z.-]+))?$'
                $m = [regex]::Match($text, $rx)
                if (-not $m.Success) {
                    $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB2004" -Message "'$text' is not SemVer 2.0" -Category "InvalidData"))
                }
                $parts.Add([long]$m.Groups["major"].Value)
                $parts.Add([long]$m.Groups["minor"].Value)
                $parts.Add([long]$m.Groups["patch"].Value)
                if ($m.Groups["pre"].Success) { $prerelease = $m.Groups["pre"].Value }
            }
            "Pattern" {
                if ([System.String]::IsNullOrWhiteSpace($Pattern)) {
                    $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB2004" -Message "Pattern scheme needs a regex" -Category "InvalidArgument"))
                }
                try { $m = [regex]::Match($text, $Pattern, [System.Text.RegularExpressions.RegexOptions]::CultureInvariant, [System.TimeSpan]::FromSeconds(1)) }
                catch { $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB2004" -Message "Invalid pattern: $($_.Exception.Message)" -Category "InvalidArgument")) }
                if (-not $m.Success) {
                    $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB2004" -Message "'$text' does not match the version pattern" -Category "InvalidData"))
                }
                if (-not $m.Groups["major"].Success) {
                    $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB2004" -Message "The pattern must define a 'major' group" -Category "InvalidArgument"))
                }
                $slots = [System.Collections.Generic.List[System.Object]]::new()
                foreach ($g in @("major", "minor", "patch", "build")) {
                    $grp = $m.Groups[$g]
                    if (-not $grp.Success -or $grp.Value.Length -eq 0) { $slots.Add($null); continue }
                    $n = 0L
                    if (-not [System.Int64]::TryParse($grp.Value, [ref]$n)) {
                        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB2004" -Message "Group '$g' matched '$($grp.Value)', which is not numeric" -Category "InvalidData"))
                    }
                    $slots.Add($n)
                }
                while ($slots.Count -gt 1 -and $null -eq $slots[$slots.Count - 1]) { $slots.RemoveAt($slots.Count - 1) }
                foreach ($s in $slots) { $parts.Add($(if ($null -eq $s) { 0L } else { [long]$s })) }
                if ($m.Groups["prerelease"].Success -and $m.Groups["prerelease"].Value.Length -gt 0) { $prerelease = $m.Groups["prerelease"].Value }
            }
            "Date" {
                $d = [System.DateTime]::MinValue
                $styles = [System.Globalization.DateTimeStyles]::AssumeUniversal -bor [System.Globalization.DateTimeStyles]::AdjustToUniversal
                if (-not [System.DateTime]::TryParse($text, [System.Globalization.CultureInfo]::InvariantCulture, $styles, [ref]$d)) {
                    $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB2004" -Message "'$text' is not a date" -Category "InvalidData"))
                }
                $parts.Add([long]$d.Year); $parts.Add([long]$d.Month); $parts.Add([long]$d.Day)
            }
        }

        [PSCustomObject]@{
            PSTypeName = "AlwaysBlue.Version"
            Raw        = $text
            Scheme     = $Scheme
            Parts      = [long[]]$parts.ToArray()
            Prerelease = $prerelease
            DotVersion = $(if ($null -ne $dotVersion) { $dotVersion } else { (($parts | ForEach-Object { $_.ToString([System.Globalization.CultureInfo]::InvariantCulture) }) -join ".") })
        }
    }
}
