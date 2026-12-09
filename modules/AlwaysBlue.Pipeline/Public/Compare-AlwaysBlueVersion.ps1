function Compare-AlwaysBlueVersion {
    <#
        .SYNOPSIS
            Compares two version strings under a scheme: -1 when Reference is lower, 0 when equal, 1 when higher.

        .DESCRIPTION
            Parts are compared numerically, a missing part counts as zero ("8.8" equals "8.8.0").
            A release outranks any prerelease of the same numbers; prerelease identifiers compare SemVer-style
            (numeric identifiers compare as numbers and rank below alphanumeric ones).

        .EXAMPLE
            Compare-AlwaysBlueVersion -ReferenceVersion "8.8.1" -DifferenceVersion "8.8" -Scheme SystemVersion
            1
    #>
    [OutputType([System.Int32])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true, Position = 0)]
        [System.String] $ReferenceVersion,

        [Parameter(Mandatory = $true, Position = 1)]
        [System.String] $DifferenceVersion,

        [Parameter(Mandatory = $false)]
        [ValidateSet("SystemVersion", "SemVer", "Pattern", "Date")]
        [System.String] $Scheme = "SystemVersion",

        [Parameter(Mandatory = $false)]
        [System.String] $Pattern
    )

    $a = ConvertTo-AlwaysBlueVersion -Version $ReferenceVersion -Scheme $Scheme -Pattern $Pattern
    $b = ConvertTo-AlwaysBlueVersion -Version $DifferenceVersion -Scheme $Scheme -Pattern $Pattern

    $n = [System.Math]::Max($a.Parts.Length, $b.Parts.Length)
    for ($i = 0; $i -lt $n; $i++) {
        $x = if ($i -lt $a.Parts.Length) { $a.Parts[$i] } else { 0L }
        $y = if ($i -lt $b.Parts.Length) { $b.Parts[$i] } else { 0L }
        if ($x -ne $y) { if ($x -lt $y) { return -1 } else { return 1 } }
    }
    if ($null -eq $a.Prerelease -and $null -eq $b.Prerelease) { return 0 }
    if ($null -eq $a.Prerelease) { return 1 }
    if ($null -eq $b.Prerelease) { return -1 }

    $ai = $a.Prerelease.Split(".")
    $bi = $b.Prerelease.Split(".")
    $m = [System.Math]::Min($ai.Length, $bi.Length)
    for ($i = 0; $i -lt $m; $i++) {
        $av = 0L; $bv = 0L
        $an = [System.Int64]::TryParse($ai[$i], [ref]$av)
        $bn = [System.Int64]::TryParse($bi[$i], [ref]$bv)
        $c = 0
        if ($an -and $bn) { $c = $av.CompareTo($bv) }
        elseif ($an) { $c = -1 }
        elseif ($bn) { $c = 1 }
        else { $c = [System.String]::CompareOrdinal($ai[$i], $bi[$i]) }
        if ($c -ne 0) { return [System.Math]::Sign($c) }
    }
    return [System.Math]::Sign($ai.Length.CompareTo($bi.Length))
}
