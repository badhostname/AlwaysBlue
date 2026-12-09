function Expand-AlwaysBlueMailTemplate {
    <#
        .SYNOPSIS
            Renders a mail template: {{Token}} from the model, {{#each List}}...{{/each}} once per item.

        .DESCRIPTION
            Tokens are looked up case-insensitively in the model (a hashtable or dictionary). Inside an each block
            {{.}} is the item itself (a string), {{Prop}} is the item's key or property, and a name the item does not
            have falls back to the model. An unknown token stays literal, so a typo is visible in the mail. A list that
            is missing or empty renders nothing. Blocks do not nest. With -Html every value is HTML-encoded; the
            template's own markup is left alone.
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [AllowEmptyString()]
        [System.String] $Template,

        [Parameter(Mandatory = $false)]
        [System.Collections.IDictionary] $Model = @{},

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter] $Html
    )

    $tokenPattern = '\{\{(?<name>\.|[A-Za-z0-9_-]+)\}\}'
    $eachPattern = '(?s)\{\{#each\s+(?<name>[A-Za-z0-9_-]+)\s*\}\}(?<body>.*?)\{\{/each\}\}'

    # Innermost scope first. A string item answers "." only; a dictionary answers by key (any case); anything else by property.
    $resolve = {
        param([System.String] $Name, [System.Object[]] $Scopes)
        if ($Name -eq ".") { return @{ Found = $true; Value = $Scopes[0] } }
        foreach ($scope in $Scopes) {
            if ($null -eq $scope) { continue }
            if ($scope -is [System.Collections.IDictionary]) {
                foreach ($key in $scope.Keys) { if ([System.String]$key -eq $Name) { return @{ Found = $true; Value = $scope[$key] } } }
                continue
            }
            if ($scope -is [System.String] -or $scope -is [System.ValueType]) { continue }
            $prop = $scope.PSObject.Properties[$Name]
            if ($null -ne $prop) { return @{ Found = $true; Value = $prop.Value } }
        }
        return @{ Found = $false; Value = $null }
    }

    $stringify = {
        param($Value)
        if ($null -eq $Value) { return "" }
        if ($Value -is [System.String]) { return $Value }
        if ($Value -is [System.Boolean]) { if ($Value) { return "yes" } else { return "no" } }
        if ($Value -is [System.DateTimeOffset]) { return $Value.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'") }
        if ($Value -is [System.DateTime]) { return $Value.ToString("yyyy-MM-dd HH:mm") }
        if ($Value -is [System.Collections.IDictionary]) { return ((@($Value.Keys) | ForEach-Object { "$_=$($Value[$_])" }) -join ", ") }
        if ($Value -is [System.Collections.IEnumerable]) { return (@($Value | ForEach-Object { [System.String]$_ }) -join ", ") }
        return [System.String]$Value
    }

    $renderTokens = {
        param([System.String] $Text, [System.Object[]] $Scopes)
        $sb = [System.Text.StringBuilder]::new()
        $last = 0
        foreach ($m in [regex]::Matches($Text, $tokenPattern)) {
            $null = $sb.Append($Text, $last, $m.Index - $last)
            $r = & $resolve $m.Groups["name"].Value $Scopes
            if ($r.Found) {
                $s = & $stringify $r.Value
                if ($Html) { $s = [System.Net.WebUtility]::HtmlEncode($s) }
                $null = $sb.Append($s)
            }
            else {
                $null = $sb.Append($m.Value)
            }
            $last = $m.Index + $m.Length
        }
        $null = $sb.Append($Text, $last, $Text.Length - $last)
        return $sb.ToString()
    }

    $modelScopes = [System.Object[]]@($Model)
    $out = [System.Text.StringBuilder]::new()
    $last = 0
    foreach ($block in [regex]::Matches($Template, $eachPattern)) {
        $null = $out.Append((& $renderTokens $Template.Substring($last, $block.Index - $last) $modelScopes))
        $r = & $resolve $block.Groups["name"].Value $modelScopes
        $items = @()
        if ($r.Found -and $null -ne $r.Value) {
            if ($r.Value -is [System.String]) { $items = @($r.Value) } else { $items = @($r.Value) }
        }
        $body = $block.Groups["body"].Value
        foreach ($item in $items) {
            $scopes = [System.Object[]]::new(2)
            $scopes[0] = $item
            $scopes[1] = $Model
            $null = $out.Append((& $renderTokens $body $scopes))
        }
        $last = $block.Index + $block.Length
    }
    $null = $out.Append((& $renderTokens $Template.Substring($last) $modelScopes))
    return $out.ToString()
}
