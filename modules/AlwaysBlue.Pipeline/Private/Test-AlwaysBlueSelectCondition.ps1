function Test-AlwaysBlueSelectCondition {
    <#
        .SYNOPSIS
            Whether an object passes one condition of a policy's Where filter (Property, Op, Value, Values).

        .DESCRIPTION
            The operators and rules are the list filter's, and the C# preview's (SelectFilter in AlwaysBlue.Core):
            eq, ne, contains, startsWith, endsWith, matches (a .NET regex), in and notIn (Values, or a comma or
            semicolon list in Value), gt, ge, lt, le, exists, notExists. Text compares case-insensitively; a blank or
            missing property is no value. gt/ge/lt/le compare dotted values part by part as versions (1.10 after 1.9),
            then numbers (invariant culture), else text. A condition with nothing to compare with counts as "any".
            Both readings are checked against tests/Shared/select-conditions.json.
    #>
    [OutputType([System.Boolean])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)] [AllowNull()] [System.Object] $InputObject,
        [Parameter(Mandatory = $true)] [System.Object] $Condition
    )

    $property = ([System.String](Get-AlwaysBlueConditionField $Condition "Property")).Trim()
    $op = ([System.String](Get-AlwaysBlueConditionField $Condition "Op")).Trim()
    if ([System.String]::IsNullOrEmpty($op)) { $op = "eq" }
    $expected = Get-AlwaysBlueConditionField $Condition "Value"
    if ($null -ne $expected) { $expected = ([System.String]$expected).Trim() }
    $values = @(Get-AlwaysBlueConditionValueList $Condition)

    $known = @("eq", "ne", "contains", "startsWith", "endsWith", "matches", "in", "notIn", "gt", "ge", "lt", "le", "exists", "notExists")
    if ($known -cnotcontains $op) {
        throw (New-AlwaysBlueErrorRecord -Code "AB4001" -Message "Unknown filter operator '$op' (use $($known -join ', '))" -Category "InvalidArgument")
    }

    # Nothing to compare with: "any", as an empty Select value.
    $unary = $op -ceq "exists" -or $op -ceq "notExists"
    $multi = $op -ceq "in" -or $op -ceq "notIn"
    if ([System.String]::IsNullOrEmpty($property)) { return $true }
    if (-not $unary -and $multi -and $values.Count -eq 0) { return $true }
    if (-not $unary -and -not $multi -and [System.String]::IsNullOrEmpty($expected)) { return $true }

    $actual = $null
    if ($null -ne $InputObject) {
        $prop = $InputObject.PSObject.Properties[$property]
        if ($null -ne $prop -and $null -ne $prop.Value -and -not [System.String]::IsNullOrWhiteSpace([System.String]$prop.Value)) {
            $actual = ([System.String]$prop.Value).Trim()
        }
    }

    if ($op -ceq "exists") { return ($null -ne $actual) }
    if ($op -ceq "notExists") { return ($null -eq $actual) }
    if ($null -eq $actual) { return ($op -ceq "ne" -or $op -ceq "notIn") }

    $ic = [System.StringComparison]::OrdinalIgnoreCase
    switch -CaseSensitive ($op) {
        "eq" { return [System.String]::Equals($actual, $expected, $ic) }
        "ne" { return -not [System.String]::Equals($actual, $expected, $ic) }
        "contains" { return ($actual.IndexOf($expected, $ic) -ge 0) }
        "startsWith" { return $actual.StartsWith($expected, $ic) }
        "endsWith" { return $actual.EndsWith($expected, $ic) }
        "matches" {
            try {
                $options = [System.Text.RegularExpressions.RegexOptions]::IgnoreCase -bor [System.Text.RegularExpressions.RegexOptions]::CultureInvariant
                return [System.Text.RegularExpressions.Regex]::IsMatch($actual, $expected, $options, [System.TimeSpan]::FromMilliseconds(250))
            }
            catch { return $false }
        }
        "in" { foreach ($v in $values) { if ([System.String]::Equals($actual, $v, $ic)) { return $true } }; return $false }
        "notIn" { foreach ($v in $values) { if ([System.String]::Equals($actual, $v, $ic)) { return $false } }; return $true }
        "gt" { return ((Compare-AlwaysBlueConditionOrder $actual $expected) -gt 0) }
        "ge" { return ((Compare-AlwaysBlueConditionOrder $actual $expected) -ge 0) }
        "lt" { return ((Compare-AlwaysBlueConditionOrder $actual $expected) -lt 0) }
        "le" { return ((Compare-AlwaysBlueConditionOrder $actual $expected) -le 0) }
    }
    return $false
}
