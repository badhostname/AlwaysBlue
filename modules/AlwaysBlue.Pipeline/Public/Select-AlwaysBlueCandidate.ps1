function Select-AlwaysBlueCandidate {
    <#
        .SYNOPSIS
            Picks the one object to take from an app function's output: the highest version among those matching the catalog's Select filter.

        .DESCRIPTION
            Select is a hashtable of property name to required value (case-insensitive, exact); an empty value means "any",
            an object without the property does not match. Where adds conditions with other operators, all of which must
            hold: objects with Property, Op and Value (or Values), such as @{ Property = 'Version'; Op = 'lt'; Value = '2.0' }
            or @{ Property = 'Type'; Op = 'in'; Values = 'msi', 'exe' } (see Test-AlwaysBlueSelectCondition). Ignore removes versions never taken (exact, case-insensitive, or a
            prefix with a trailing * such as "157.*") before the newest is picked, so an ignored newest version falls back to the
            next-newest instead of skipping the app; Test-AlwaysBlueVersionPolicy keeps its own Ignore check as a backstop.
            MinReleaseAgeDays holds back releases whose Date is younger (objects without a Date pass). Versions parse under the
            scheme; unparsable ones are left out. When several objects carry the highest version (one per architecture
            or installer scope, as winget lists them), Prefer ranks them: for each property in order, the earlier its
            value in the list the better, and a value not listed comes after every listed one. The default prefers x64,
            then neutral, x86, arm64, arm, and a machine-wide installer over one with no scope, then a per-user one; a
            property Select already pins ranks every match the same. Remaining ties break on file name.
            A Version of "RateLimited" (Evergreen's GitHub rate-limit marker) fails with AB2002.
            Returns Candidate (the chosen input object or $null), Reason, Waiting (every match too young), Matches and Ignored
            (the versions the Ignore list removed).

        .EXAMPLE
            Get-EvergreenApp -Name GoogleChrome | Select-AlwaysBlueCandidate -Select @{ Channel = 'Extended'; Architecture = 'x64'; Type = 'zip' } -Ignore '157.*'
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $false, ValueFromPipeline = $true)]
        [System.Object[]] $InputObject,

        [Parameter(Mandatory = $false)]
        [System.Collections.IDictionary] $Select = @{},

        [Parameter(Mandatory = $false)]
        [AllowNull()]
        [AllowEmptyCollection()]
        [System.Object[]] $Where = @(),

        [Parameter(Mandatory = $false)]
        [ValidateSet("SystemVersion", "SemVer", "Pattern", "Date")]
        [System.String] $Scheme = "SystemVersion",

        [Parameter(Mandatory = $false)]
        [System.String] $Pattern,

        [Parameter(Mandatory = $false)]
        [System.Int32] $MinReleaseAgeDays = 0,

        [Parameter(Mandatory = $false)]
        [AllowEmptyCollection()]
        [System.String[]] $Ignore = @(),

        [Parameter(Mandatory = $false)]
        [System.DateTime] $Now = [System.DateTime]::UtcNow,

        [Parameter(Mandatory = $false)]
        [System.Collections.IDictionary] $Prefer = ([ordered]@{
                Architecture = @("x64", "neutral", "x86", "arm64", "arm")
                Scope        = @("machine", "", "user")
            })
    )

    begin {
        $all = [System.Collections.Generic.List[System.Object]]::new()
        function New-Selection ($Candidate, $Reason, $Waiting, $Matches, $Ignored) {
            [PSCustomObject]@{
                PSTypeName = "AlwaysBlue.Selection"
                Candidate  = $Candidate
                Reason     = $Reason
                Waiting    = [System.Boolean]$Waiting
                Matches    = [System.Object[]]$Matches
                Ignored    = [System.String[]]@($Ignored)
            }
        }
        # Exact (case-insensitive) or, with a trailing *, a prefix: "157.*" ignores 157.0.7 and 157.1; "157" ignores only 157.
        function Test-Ignored ([System.String] $Version, [System.String[]] $Patterns) {
            foreach ($p in $Patterns) {
                if ([System.String]::IsNullOrWhiteSpace($p)) { continue }
                $pat = $p.Trim()
                if ($pat.EndsWith("*")) {
                    if ($Version.StartsWith($pat.TrimEnd("*"), [System.StringComparison]::OrdinalIgnoreCase)) { return $true }
                }
                elseif ([System.String]::Equals($Version, $pat, [System.StringComparison]::OrdinalIgnoreCase)) { return $true }
            }
            return $false
        }
        # Negative when A is preferred over B by the Prefer lists, positive when B is, 0 when they rank the same.
        function Compare-Preference ($A, $B, [System.Collections.IDictionary] $Lists) {
            if ($null -eq $Lists) { return 0 }
            foreach ($key in $Lists.Keys) {
                $order = @($Lists[$key] | ForEach-Object { ([System.String]$_).Trim().ToLowerInvariant() })
                $ra = Get-PreferenceRank $A $key $order
                $rb = Get-PreferenceRank $B $key $order
                if ($ra -ne $rb) { return ($ra - $rb) }
            }
            return 0
        }
        function Get-PreferenceRank ($Object, [System.String] $Key, [System.String[]] $Order) {
            $prop = $Object.PSObject.Properties[$Key]
            $value = if ($null -eq $prop -or $null -eq $prop.Value) { "" } else { ([System.String]$prop.Value).Trim().ToLowerInvariant() }
            $at = [System.Array]::IndexOf($Order, $value)
            if ($at -lt 0) { return $Order.Count }
            return $at
        }
    }

    process {
        foreach ($o in $InputObject) { if ($null -ne $o) { $all.Add($o) } }
    }

    end {
        foreach ($o in $all) {
            if ([System.String]::Equals([System.String]$o.Version, "RateLimited", [System.StringComparison]::OrdinalIgnoreCase)) {
                $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB2002" -Message "The GitHub API rate limit is exhausted (set GitHubToken)" -Category "ResourceUnavailable"))
            }
        }

        $matched = [System.Collections.Generic.List[System.Object]]::new()
        foreach ($o in $all) {
            $ok = $true
            if ($null -ne $Select) {
                foreach ($key in $Select.Keys) {
                    $wanted = [System.String]$Select[$key]
                    if ([System.String]::IsNullOrWhiteSpace($wanted)) { continue }
                    $prop = $o.PSObject.Properties[$key]
                    if ($null -eq $prop -or -not [System.String]::Equals(([System.String]$prop.Value).Trim(), $wanted.Trim(), [System.StringComparison]::OrdinalIgnoreCase)) { $ok = $false; break }
                }
            }
            if ($ok -and $null -ne $Where) {
                foreach ($condition in $Where) {
                    if ($null -eq $condition) { continue }
                    if (-not (Test-AlwaysBlueSelectCondition -InputObject $o -Condition $condition)) { $ok = $false; break }
                }
            }
            if ($ok) { $matched.Add($o) }
        }
        if ($matched.Count -eq 0) {
            $keys = @($Select.Keys | Where-Object { -not [System.String]::IsNullOrWhiteSpace([System.String]$Select[$_]) })
            $conditions = @($Where | Where-Object { $null -ne $_ })
            $filter = ((@($keys | ForEach-Object { "$_=$($Select[$_])" }) + @($conditions | ForEach-Object { Format-AlwaysBlueSelectCondition $_ })) -join ", ")
            $keys = @($keys) + @($conditions | ForEach-Object { [System.String](Get-AlwaysBlueConditionField $_ "Property") } | Where-Object { $_ -and $keys -notcontains $_ })
            # What the candidates do offer for each filtered property, so the fix is plain (iZArc: x64 asked, x86 offered).
            $offered = @(foreach ($key in $keys) {
                    $values = @($all | ForEach-Object {
                            $p = $_.PSObject.Properties[$key]
                            if ($null -eq $p -or [System.String]::IsNullOrWhiteSpace([System.String]$p.Value)) { "(none)" } else { ([System.String]$p.Value).Trim() }
                        } | Sort-Object -Unique)
                    "$key offered: $($values -join ', ')"
                })
            $reason = "No candidate matched the filter { $filter } among $($all.Count)"
            if ($offered.Count -gt 0) { $reason += " ($($offered -join '; '))" }
            return (New-Selection $null $reason $false @() @())
        }

        $ignored = [System.Collections.Generic.List[System.String]]::new()
        if ($null -ne $Ignore -and $Ignore.Count -gt 0) {
            $kept = [System.Collections.Generic.List[System.Object]]::new()
            foreach ($o in $matched) {
                $v = ([System.String]$o.Version).Trim()
                if (Test-Ignored $v $Ignore) { if (-not $ignored.Contains($v)) { $ignored.Add($v) } } else { $kept.Add($o) }
            }
            if ($ignored.Count -gt 0) { Write-AlwaysBlueLog -Message "Select: ignoring $($ignored -join ', ') (Version.Ignore)" }
            if ($kept.Count -eq 0) {
                return (New-Selection $null "Every matching candidate is on the Ignore list ($($ignored -join ', '))" $false $matched.ToArray() $ignored.ToArray())
            }
            $matched = $kept
        }

        if ($MinReleaseAgeDays -gt 0) {
            $cutoff = $Now.AddDays(-$MinReleaseAgeDays)
            $aged = [System.Collections.Generic.List[System.Object]]::new()
            foreach ($o in $matched) {
                $dateProp = $o.PSObject.Properties["Date"]
                $d = [System.DateTime]::MinValue
                $hasDate = $null -ne $dateProp -and $null -ne $dateProp.Value -and [System.DateTime]::TryParse([System.String]$dateProp.Value, [System.Globalization.CultureInfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::AssumeUniversal, [ref]$d)
                if (-not $hasDate -or $d.ToUniversalTime() -le $cutoff.ToUniversalTime()) { $aged.Add($o) }
            }
            if ($aged.Count -eq 0) {
                $newest = $matched | Sort-Object -Property { [System.DateTime]$_.Date } -Descending | Select-Object -First 1
                $age = ($Now.ToUniversalTime() - ([System.DateTime]$newest.Date).ToUniversalTime()).TotalDays
                return (New-Selection $null ("{0} was released {1:F1} days ago; waiting for {2}" -f $newest.Version, $age, $MinReleaseAgeDays) $true $matched.ToArray() $ignored.ToArray())
            }
            $matched = $aged
        }

        $parsed = [System.Collections.Generic.List[System.Object]]::new()
        $unparsable = [System.Collections.Generic.List[System.String]]::new()
        foreach ($o in $matched) {
            try {
                $v = ConvertTo-AlwaysBlueVersion -Version ([System.String]$o.Version) -Scheme $Scheme -Pattern $Pattern
                $parsed.Add([PSCustomObject]@{ Object = $o; Version = $v })
            }
            catch { $unparsable.Add("$($o.Version) ($($_.Exception.Message -replace '^\[AB\d{4}\] ', ''))") }
        }
        if ($parsed.Count -eq 0) {
            return (New-Selection $null "No candidate version parses under scheme ${Scheme}: $($unparsable -join '; ')" $false $matched.ToArray() $ignored.ToArray())
        }

        $best = $parsed[0]
        for ($i = 1; $i -lt $parsed.Count; $i++) {
            $c = Compare-AlwaysBlueVersion -ReferenceVersion $parsed[$i].Version.Raw -DifferenceVersion $best.Version.Raw -Scheme $Scheme -Pattern $Pattern
            if ($c -gt 0) { $best = $parsed[$i] }
            elseif ($c -eq 0) {
                $pref = Compare-Preference $parsed[$i].Object $best.Object $Prefer
                if ($pref -lt 0) { $best = $parsed[$i]; continue }
                if ($pref -gt 0) { continue }
                $nameA = [System.String]$parsed[$i].Object.Filename; if (-not $nameA) { $nameA = [System.String]$parsed[$i].Object.URI }
                $nameB = [System.String]$best.Object.Filename; if (-not $nameB) { $nameB = [System.String]$best.Object.URI }
                if ([System.String]::Compare($nameA, $nameB, [System.StringComparison]::OrdinalIgnoreCase) -lt 0) { $best = $parsed[$i] }
            }
        }
        $reason = if ($matched.Count -eq 1) { "Single match" } else { "Highest of $($parsed.Count) matching versions" }
        if ($ignored.Count -gt 0) { $reason += " ($($ignored.Count) ignored: $($ignored -join ', '))" }
        return (New-Selection $best.Object $reason $false $matched.ToArray() $ignored.ToArray())
    }
}
