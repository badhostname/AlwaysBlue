function Get-AlwaysBlueConditionField {
    # A hashtable's own Keys/Values members would answer for a missing key ($h.Values is every value): read keys only.
    param ([System.Object] $Condition, [System.String] $Name)
    if ($null -eq $Condition) { return $null }
    if ($Condition -is [System.Collections.IDictionary]) {
        foreach ($k in $Condition.Keys) { if ([System.String]::Equals([System.String]$k, $Name, [System.StringComparison]::OrdinalIgnoreCase)) { return $Condition[$k] } }
        return $null
    }
    $p = $Condition.PSObject.Properties[$Name]
    if ($null -eq $p) { return $null }
    return $p.Value
}
