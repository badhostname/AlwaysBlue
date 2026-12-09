# The YAML subset reader behind ConvertFrom-AlwaysBlueWinGetYaml. Scalars stay strings.
# Readers that can yield a list return it boxed ([PSCustomObject]@{ Value = ... }) so a one-item or empty
# list survives the pipeline as a list; callers read .Value.

# Moves past blank lines, comment lines and document markers.
function Skip-YamlInsignificant ($State) {
    while ($State.Index -lt $State.Lines.Count) {
        $t = $State.Lines[$State.Index].Text
        if ($t.Length -eq 0 -or $t.StartsWith("#") -or $t -eq "---" -or $t -eq "...") { $State.Index++ } else { break }
    }
}

function Read-YamlNode ($State, [System.Int32] $Indent) {
    Skip-YamlInsignificant $State
    if ($State.Index -ge $State.Lines.Count) { return [PSCustomObject]@{ Value = $null } }
    $line = $State.Lines[$State.Index]
    if ($line.Indent -lt $Indent) { return [PSCustomObject]@{ Value = $null } }
    if (Test-YamlSequenceItem $line.Text) { return (Read-YamlSequence $State $line.Indent) }
    return [PSCustomObject]@{ Value = (Read-YamlMapping $State $line.Indent) }
}

function Test-YamlSequenceItem ([System.String] $Text) {
    return ($Text -eq "-" -or $Text.StartsWith("- "))
}

function Read-YamlSequence ($State, [System.Int32] $Indent) {
    $items = [System.Collections.Generic.List[System.Object]]::new()
    while ($true) {
        Skip-YamlInsignificant $State
        if ($State.Index -ge $State.Lines.Count) { break }
        $line = $State.Lines[$State.Index]
        if ($line.Indent -ne $Indent -or -not (Test-YamlSequenceItem $line.Text)) { break }
        $rest = if ($line.Text.Length -gt 1) { $line.Text.Substring(2) } else { "" }
        $restTrimmed = $rest.TrimStart(" ")
        if ($restTrimmed.Length -eq 0 -or $restTrimmed.StartsWith("#")) {
            $State.Index++
            $items.Add((Read-YamlNode $State ($Indent + 1)).Value)
        }
        elseif ($null -ne (Split-YamlKey $restTrimmed)) {
            # "- Key: value" starts a mapping whose keys line up with "Key": rewrite this line as that first key.
            $offset = $Indent + 2 + ($rest.Length - $restTrimmed.Length)
            $State.Lines[$State.Index] = [PSCustomObject]@{ Raw = $line.Raw; Indent = $offset; Text = $restTrimmed }
            $items.Add((Read-YamlMapping $State $offset))
        }
        else {
            $State.Index++
            $items.Add((ConvertFrom-YamlScalar $restTrimmed).Value)
        }
    }
    return [PSCustomObject]@{ Value = $items.ToArray() }
}

function Read-YamlMapping ($State, [System.Int32] $Indent) {
    $map = [ordered]@{}
    while ($true) {
        Skip-YamlInsignificant $State
        if ($State.Index -ge $State.Lines.Count) { break }
        $line = $State.Lines[$State.Index]
        if ($line.Indent -ne $Indent -or (Test-YamlSequenceItem $line.Text)) { break }
        $pair = Split-YamlKey $line.Text
        if ($null -eq $pair) { throw "[AB2004] YAML line $($State.Index + 1) is not 'Key: value': $($line.Text)" }
        $State.Index++
        $value = $pair.Value
        if ($value.Length -eq 0 -or $value.StartsWith("#")) {
            Skip-YamlInsignificant $State
            $next = if ($State.Index -lt $State.Lines.Count) { $State.Lines[$State.Index] } else { $null }
            if ($null -eq $next) { $map[$pair.Key] = $null }
            elseif ($next.Indent -gt $Indent) { $map[$pair.Key] = (Read-YamlNode $State $next.Indent).Value }
            elseif ($next.Indent -eq $Indent -and (Test-YamlSequenceItem $next.Text)) { $map[$pair.Key] = (Read-YamlSequence $State $Indent).Value }
            else { $map[$pair.Key] = $null }
        }
        elseif ($value -match '^[|>][+-]?$') {
            $map[$pair.Key] = Read-YamlBlockScalar $State $Indent $value
        }
        else {
            $scalar = (ConvertFrom-YamlScalar $value).Value
            # A plain scalar may continue on deeper-indented lines (folded with spaces).
            if ($scalar -is [System.String] -and -not ($value.StartsWith("'") -or $value.StartsWith('"') -or $value.StartsWith("["))) {
                while ($State.Index -lt $State.Lines.Count) {
                    $n = $State.Lines[$State.Index]
                    if ($n.Text.Length -eq 0 -or $n.Indent -le $Indent -or $n.Text.StartsWith("#")) { break }
                    $scalar = "$scalar $($n.Text)"
                    $State.Index++
                }
            }
            $map[$pair.Key] = $scalar
        }
    }
    return $map
}

# "Key: value" -> @{ Key; Value }, or $null when the text is not a mapping entry.
function Split-YamlKey ([System.String] $Text) {
    $key = $null; $rest = $null
    if ($Text.StartsWith('"') -or $Text.StartsWith("'")) {
        $q = $Text[0]
        $end = $Text.IndexOf($q, 1)
        if ($end -lt 0) { return $null }
        $after = $Text.Substring($end + 1)
        if (-not ($after -eq ":" -or $after.StartsWith(": "))) { return $null }
        $key = $Text.Substring(1, $end - 1)
        $rest = $after.Substring(1)
    }
    else {
        $m = [System.Text.RegularExpressions.Regex]::Match($Text, '^([^\s:#"''\[\]{},][^:#]*?)\s*:(\s|$)')
        if (-not $m.Success) { return $null }
        $key = $m.Groups[1].Value
        $rest = $Text.Substring($m.Length - $m.Groups[2].Length)
    }
    return [PSCustomObject]@{ Key = $key; Value = $rest.Trim() }
}

function Read-YamlBlockScalar ($State, [System.Int32] $Indent, [System.String] $Header) {
    $raw = [System.Collections.Generic.List[System.String]]::new()
    $blockIndent = -1
    while ($State.Index -lt $State.Lines.Count) {
        $line = $State.Lines[$State.Index]
        if ($line.Text.Length -eq 0) { $raw.Add(""); $State.Index++; continue }
        if ($line.Indent -le $Indent) { break }
        if ($blockIndent -lt 0) { $blockIndent = $line.Indent }
        if ($line.Indent -lt $blockIndent) { break }
        $raw.Add($line.Raw.TrimEnd().Substring($blockIndent))
        $State.Index++
    }
    # Trailing blank lines belong to chomping, not to the text.
    $trailing = 0
    while ($raw.Count -gt 0 -and $raw[$raw.Count - 1].Length -eq 0) { $raw.RemoveAt($raw.Count - 1); $trailing++ }
    if ($Header.StartsWith(">")) {
        $sb = [System.Text.StringBuilder]::new()
        for ($i = 0; $i -lt $raw.Count; $i++) {
            $l = $raw[$i]
            if ($i -gt 0) {
                $prev = $raw[$i - 1]
                if ($l.Length -eq 0 -or $prev.Length -eq 0 -or $l.StartsWith(" ") -or $prev.StartsWith(" ")) { [void]$sb.Append("`n") } else { [void]$sb.Append(" ") }
            }
            [void]$sb.Append($l)
        }
        $text = $sb.ToString() -replace "\n\n", "`n"
    }
    else { $text = $raw -join "`n" }
    if ($Header.EndsWith("-")) { return $text }
    if ($Header.EndsWith("+")) { return $text + ("`n" * ($trailing + 1)) }
    return $text + "`n"
}

# A scalar or an inline [a, b] list, boxed: .Value is a string, $null, or an array.
function ConvertFrom-YamlScalar ([System.String] $Value) {
    $v = $Value.Trim()
    if ($v.StartsWith("[")) {
        $close = $v.LastIndexOf("]")
        $inner = if ($close -gt 0) { $v.Substring(1, $close - 1) } else { $v.Substring(1) }
        $items = [System.Collections.Generic.List[System.Object]]::new()
        if ($inner.Trim().Length -gt 0) {
            foreach ($part in $inner -split ",") { $items.Add((Get-YamlScalarText $part)) }
        }
        return [PSCustomObject]@{ Value = $items.ToArray() }
    }
    return [PSCustomObject]@{ Value = (Get-YamlScalarText $v) }
}

# One scalar: quotes removed and escapes read, a trailing comment dropped; ~ and null are $null.
function Get-YamlScalarText ([System.String] $Value) {
    $v = $Value.Trim()
    if ($v.StartsWith("'")) {
        $end = $v.LastIndexOf("'")
        if ($end -le 0) { return $v.Substring(1) }
        return $v.Substring(1, $end - 1).Replace("''", "'")
    }
    if ($v.StartsWith('"')) {
        $end = $v.Length - 1
        while ($end -gt 0 -and $v[$end] -ne '"') { $end-- }
        if ($end -le 0) { return $v.Substring(1) }
        $inner = $v.Substring(1, $end - 1)
        return [System.Text.RegularExpressions.Regex]::Replace($inner, '\\(u[0-9A-Fa-f]{4}|x[0-9A-Fa-f]{2}|.)', {
                param($m)
                $e = $m.Groups[1].Value
                switch -CaseSensitive ($e[0]) {
                    'n' { "`n" } 't' { "`t" } 'r' { "`r" } '0' { [System.String][System.Char]0 }
                    'u' { [System.String][System.Char][System.Convert]::ToInt32($e.Substring(1), 16) }
                    'x' { [System.String][System.Char][System.Convert]::ToInt32($e.Substring(1), 16) }
                    default { $e }
                }
            })
    }
    # A comment after a plain value starts at " #".
    $hash = $v.IndexOf(" #")
    if ($hash -ge 0) { $v = $v.Substring(0, $hash).TrimEnd() }
    if ($v -eq "~" -or $v -eq "null") { return $null }
    return $v
}