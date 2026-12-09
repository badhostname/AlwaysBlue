<#
.SYNOPSIS
    Flags help entries in HelpContent.xaml that may be unclear, inconsistent
    or unused, for a person (or the review-help-text skill) to judge.

.DESCRIPTION
    Reads every <sys:String x:Key="Help.*"> entry and reports suspects; it
    never edits the file. Checks:

      Unreferenced   the key appears nowhere in the GUI's XAML or C# (it may
                     still be built in code from parts: check before removing)
      Jargon         an internal word a technician should not need (from
                     scripts/help-terms.json "avoid", with the preferred words)
      Glossary       a word the glossary says to write another way
                     ("prefer" in help-terms.json)
      Long           a tooltip over -MaxTooltip chars (pages are exempt: an
                     .Overview key, or an entry that starts with a # heading)
      Duplicate      the same text under several keys
      Ending         a tooltip that does not end with . ? ! ) or :
      ErrorCode      an AB error code shown to the user without words

    -SelfTest runs the checks on a small built-in dictionary and exits 1 if
    any expected finding is missing; scripts/Test-Change.ps1 and CI run it.

.EXAMPLE
    powershell -File scripts/Find-HelpTextIssues.ps1
    powershell -File scripts/Find-HelpTextIssues.ps1 -Check Jargon,Glossary -OutFile $env:TEMP\help.json
    powershell -File scripts/Find-HelpTextIssues.ps1 -SelfTest
#>
[CmdletBinding()]
param(
    [string] $HelpFile,
    [string] $TermsFile,
    [string[]] $Check = @('Unreferenced', 'Jargon', 'Glossary', 'Long', 'Duplicate', 'Ending', 'ErrorCode'),
    [int] $MaxTooltip = 320,
    [string] $OutFile,
    [switch] $SelfTest
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
if (-not $HelpFile) { $HelpFile = Join-Path $root 'src\AlwaysBlue.GUI\Help\HelpContent.xaml' }
if (-not $TermsFile) { $TermsFile = Join-Path $root 'scripts\help-terms.json' }
$Check = @($Check | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })

$xamlNs = 'http://schemas.microsoft.com/winfx/2006/xaml'

function Read-HelpEntryList([string] $Path) {
    $doc = New-Object System.Xml.XmlDocument
    $doc.PreserveWhitespace = $true
    $doc.Load($Path)
    $entries = New-Object System.Collections.Generic.List[object]
    foreach ($node in $doc.DocumentElement.ChildNodes) {
        if ($node.NodeType -ne [System.Xml.XmlNodeType]::Element -or $node.LocalName -ne 'String') { continue }
        $key = $node.GetAttribute('Key', $xamlNs)
        if ($key -notlike 'Help.*') { continue }
        $entries.Add([pscustomobject]@{ Key = $key; Text = $node.InnerText.Trim() })
    }
    return $entries
}

function Read-ReferenceText([string] $GuiRoot, [string] $Exclude) {
    $text = New-Object System.Text.StringBuilder
    Get-ChildItem -Path $GuiRoot -Recurse -Include *.xaml, *.cs |
        Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' -and $_.FullName -ne $Exclude } |
        ForEach-Object { [void]$text.AppendLine([System.IO.File]::ReadAllText($_.FullName)) }
    return $text.ToString()
}

function Get-Excerpt([string] $Text, [int] $At, [int] $Width = 60) {
    $start = [Math]::Max(0, $At - [int]($Width / 2))
    $len = [Math]::Min($Width, $Text.Length - $start)
    return ($Text.Substring($start, $len) -replace '\s+', ' ').Trim()
}

function Find-HelpIssue($Entries, [string] $References, $Terms, [string[]] $Checks, [int] $Max) {
    $found = New-Object System.Collections.Generic.List[object]
    $add = {
        param($Key, $Kind, $Detail, $Excerpt)
        $found.Add([pscustomobject]@{ Key = $Key; Check = $Kind; Detail = $Detail; Excerpt = $Excerpt })
    }

    foreach ($e in $Entries) {
        # A page (an info-icon overview, or any entry that opens with a heading) may be long and needs no full stop.
        $isOverview = ($e.Key -like '*.Overview') -or ($e.Text.StartsWith('#'))

        if ($Checks -contains 'Unreferenced' -and $null -ne $References -and $References.IndexOf($e.Key, [StringComparison]::Ordinal) -lt 0) {
            & $add $e.Key 'Unreferenced' 'No XAML or C# file names this key (it may be built from parts in code).' ''
        }

        if ($Checks -contains 'Jargon') {
            foreach ($prop in $Terms.avoid.PSObject.Properties) {
                $m = [regex]::Match($e.Text, '(?i)\b' + $prop.Name + '\b')
                if ($m.Success) { & $add $e.Key 'Jargon' ("'{0}': {1}" -f $m.Value, $prop.Value) (Get-Excerpt $e.Text $m.Index) }
            }
        }

        if ($Checks -contains 'Glossary') {
            foreach ($rule in $Terms.prefer) {
                $m = [regex]::Match($e.Text, $rule.pattern)
                if ($m.Success) { & $add $e.Key 'Glossary' ("'{0}': {1}" -f $m.Value, $rule.say) (Get-Excerpt $e.Text $m.Index) }
            }
        }

        if ($Checks -contains 'Long' -and -not $isOverview -and $e.Text.Length -gt $Max) {
            & $add $e.Key 'Long' ("{0} characters; a tooltip over {1} is hard to read at a glance." -f $e.Text.Length, $Max) (Get-Excerpt $e.Text 0)
        }

        if ($Checks -contains 'Ending' -and -not $isOverview -and $e.Text.Length -gt 0 -and $e.Text -notmatch '[\.\?\!\):]$') {
            & $add $e.Key 'Ending' 'The tooltip does not end with a full stop.' (Get-Excerpt $e.Text ($e.Text.Length - 30))
        }

        if ($Checks -contains 'ErrorCode') {
            $m = [regex]::Match($e.Text, '\bAB\d{4}\b')
            if ($m.Success) { & $add $e.Key 'ErrorCode' ("'{0}' is shown to the user: say what it means in words beside it." -f $m.Value) (Get-Excerpt $e.Text $m.Index) }
        }
    }

    if ($Checks -contains 'Duplicate') {
        $Entries | Where-Object { $_.Text.Length -gt 20 } | Group-Object Text | Where-Object { $_.Count -gt 1 } | ForEach-Object {
            $keys = ($_.Group | ForEach-Object { $_.Key }) -join ', '
            foreach ($g in $_.Group) { & $add $g.Key 'Duplicate' ("Same text as: {0}" -f $keys) (Get-Excerpt $g.Text 0) }
        }
    }
    return $found
}

$terms = Get-Content -LiteralPath $TermsFile -Raw | ConvertFrom-Json

if ($SelfTest) {
    $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('ab-help-selftest-{0}.xaml' -f [guid]::NewGuid().ToString('N'))
    @'
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:sys="clr-namespace:System;assembly=System.Runtime">
    <sys:String x:Key="Help.Test.Used">Opens the Catalog.</sys:String>
    <sys:String x:Key="Help.Test.Jargon">The orchestrator retries the stage.</sys:String>
    <sys:String x:Key="Help.Test.NoStop">Opens the folder</sys:String>
    <sys:String x:Key="Help.Test.Code">Fails with AB4006 when the path is long.</sys:String>
    <sys:String x:Key="Help.Test.DupA">Shows every version the vendor offers today.</sys:String>
    <sys:String x:Key="Help.Test.DupB">Shows every version the vendor offers today.</sys:String>
</ResourceDictionary>
'@ | Set-Content -LiteralPath $tmp -Encoding UTF8
    try {
        $entries = Read-HelpEntryList $tmp
        $issues = Find-HelpIssue $entries 'Help.Test.Used Help.Test.Jargon' $terms @('Unreferenced', 'Jargon', 'Glossary', 'Long', 'Duplicate', 'Ending', 'ErrorCode') $MaxTooltip
        $expected = @(
            @{ Key = 'Help.Test.NoStop'; Check = 'Unreferenced' },
            @{ Key = 'Help.Test.Jargon'; Check = 'Jargon' },
            @{ Key = 'Help.Test.NoStop'; Check = 'Ending' },
            @{ Key = 'Help.Test.Code'; Check = 'ErrorCode' },
            @{ Key = 'Help.Test.DupA'; Check = 'Duplicate' }
        )
        $missing = @($expected | Where-Object { $x = $_; -not ($issues | Where-Object { $_.Key -eq $x.Key -and $_.Check -eq $x.Check }) })
        $unexpected = @($issues | Where-Object { $_.Key -eq 'Help.Test.Used' })
        if ($entries.Count -ne 6 -or $missing.Count -gt 0 -or $unexpected.Count -gt 0) {
            Write-Host ("Self-test FAILED: {0} entries read, missing {1}, unexpected {2}" -f $entries.Count,
                (($missing | ForEach-Object { "$($_.Key)/$($_.Check)" }) -join ' '), (($unexpected | ForEach-Object { "$($_.Key)/$($_.Check)" }) -join ' ')) -ForegroundColor Red
            exit 1
        }
        Write-Host 'Find-HelpTextIssues self-test passed.'
        exit 0
    }
    finally {
        Remove-Item -LiteralPath $tmp -ErrorAction SilentlyContinue
    }
}

$entries = Read-HelpEntryList $HelpFile
$refs = if ($Check -contains 'Unreferenced') { Read-ReferenceText (Join-Path $root 'src\AlwaysBlue.GUI') ([System.IO.Path]::GetFullPath($HelpFile)) } else { $null }
$issues = Find-HelpIssue $entries $refs $terms $Check $MaxTooltip

if ($OutFile) {
    $issues | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $OutFile -Encoding UTF8
    Write-Host ("Wrote {0} findings to {1}" -f @($issues).Count, $OutFile)
}
else {
    $issues | Sort-Object Check, Key | Format-Table -AutoSize -Wrap Check, Key, Detail, Excerpt | Out-String -Width 220 | Write-Host
}
Write-Host ("{0} help entries, {1} findings: {2}" -f $entries.Count, @($issues).Count,
    (($issues | Group-Object Check | Sort-Object Name | ForEach-Object { '{0} {1}' -f $_.Count, $_.Name }) -join ', '))
