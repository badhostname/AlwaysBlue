function Get-AlwaysBlueConditionValueList {
    # in / notIn: Values, else Value split on commas and semicolons; trimmed, blanks dropped.
    param ([System.Object] $Condition)
    $list = Get-AlwaysBlueConditionField $Condition "Values"
    $items = @()
    if ($null -ne $list -and -not ($list -is [System.String])) { $items = @($list | ForEach-Object { [System.String]$_ }) }
    if ($items.Count -eq 0) {
        $text = Get-AlwaysBlueConditionField $Condition "Value"
        if ($null -ne $text) { $items = ([System.String]$text).Split([System.Char[]]@(',', ';')) }
    }
    foreach ($i in $items) { $t = ([System.String]$i).Trim(); if ($t.Length -gt 0) { $t } }
}
