function Format-AlwaysBlueSelectCondition {
    # Version less than "2.0"; Type is one of ("msi", "exe"); ProductCode has a value. The C# Describe's words.
    param ([System.Object] $Condition)
    $labels = @{ eq = "is"; ne = "is not"; in = "is one of"; notIn = "is none of"; contains = "contains"; startsWith = "starts with"; endsWith = "ends with"
        matches = "matches (regex)"; gt = "greater than"; ge = "at least"; lt = "less than"; le = "at most"; exists = "has a value"; notExists = "is empty"
    }
    $property = [System.String](Get-AlwaysBlueConditionField $Condition "Property")
    $op = [System.String](Get-AlwaysBlueConditionField $Condition "Op")
    $label = if ($labels.ContainsKey($op)) { $labels[$op] } else { $op }
    if ($op -ceq "exists" -or $op -ceq "notExists") { return "$property $label" }
    if ($op -ceq "in" -or $op -ceq "notIn") { return "$property $label ($((@(Get-AlwaysBlueConditionValueList $Condition) | ForEach-Object { '"' + $_ + '"' }) -join ', '))" }
    return "$property $label `"$(Get-AlwaysBlueConditionField $Condition 'Value')`""
}
