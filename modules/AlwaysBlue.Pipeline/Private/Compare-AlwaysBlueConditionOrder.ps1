function Compare-AlwaysBlueConditionOrder {
    # The list filter's order: dotted versions part by part, then numbers, else text (case-insensitive). -1, 0 or 1.
    param ([System.String] $A, [System.String] $B)
    $dotted = '^[vV]?\d+(\.\d+)+([-_.]\w+)*$'
    if ($A -match $dotted -and $B -match $dotted) {
        $pa = $A.TrimStart([System.Char[]]@('v', 'V')).Split([System.Char[]]@('.', '-', '_'))
        $pb = $B.TrimStart([System.Char[]]@('v', 'V')).Split([System.Char[]]@('.', '-', '_'))
        $count = [System.Math]::Max($pa.Count, $pb.Count)
        for ($i = 0; $i -lt $count; $i++) {
            $sa = if ($i -lt $pa.Count) { $pa[$i] } else { "0" }
            $sb = if ($i -lt $pb.Count) { $pb[$i] } else { "0" }
            [System.Int64] $na = 0; [System.Int64] $nb = 0
            if ([System.Int64]::TryParse($sa, [ref]$na) -and [System.Int64]::TryParse($sb, [ref]$nb)) { $c = $na.CompareTo($nb) }
            else { $c = [System.String]::CompareOrdinal($sa, $sb) }
            if ($c -ne 0) { return [System.Math]::Sign($c) }
        }
        return 0
    }
    $culture = [System.Globalization.CultureInfo]::InvariantCulture
    $style = [System.Globalization.NumberStyles]::Float
    [System.Double] $da = 0; [System.Double] $db = 0
    if ([System.Double]::TryParse($A, $style, $culture, [ref]$da) -and [System.Double]::TryParse($B, $style, $culture, [ref]$db)) {
        return [System.Math]::Sign($da.CompareTo($db))
    }
    return [System.Math]::Sign([System.String]::Compare($A, $B, [System.StringComparison]::OrdinalIgnoreCase))
}
