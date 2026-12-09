function Expand-AlwaysBluePlaceholder {
    <#
        .SYNOPSIS
            Expands {{Name}} placeholders with Wrapp's rules, so a bundle filled here matches what the Wrapp GUI's Replace-in-place writes.

        .DESCRIPTION
            Wrapp's twelve built-ins (Company, Name, Version, DotVersion, Language, EXEFile, MSIFile, GUID, Date, Author, TagFolder,
            LocalAppFolder) always replace, even with an empty value; Date defaults to today (yyyy-MM-dd) and Author to the user name.
            AlwaysBlue's own names (SetupFile, InstallArgs, UninstallMatch, UninstallArgs, ProductCode, Sha256, EvalGroup, ...) replace
            whenever Values has them, empty included: AlwaysBlue defines what they mean, and an empty InstallArgs means no arguments.
            Any other key in Values replaces when it has a value and stays literal when empty (a visible TODO); a name not in Values
            stays literal. Single pass, non-recursive: a value containing {{X}} is emitted verbatim.

        .EXAMPLE
            "msiexec /i {{MSIFile}} {{InstallArgs}}" | Expand-AlwaysBluePlaceholder -Values @{ MSIFile = "7z.msi"; InstallArgs = "/qn" }
    #>
    [OutputType([System.String], [System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true, Position = 0, ValueFromPipeline = $true)]
        [AllowNull()]
        [AllowEmptyString()]
        [System.String] $InputObject,

        [Parameter(Mandatory = $false, Position = 1)]
        [System.Collections.IDictionary] $Values = @{},

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter] $Report
    )

    process {
        $text = if ($null -eq $InputObject) { "" } else { $InputObject }
        $replaced = 0
        $leftEmpty = [System.Collections.Generic.List[System.String]]::new()
        $leftUnknown = [System.Collections.Generic.List[System.String]]::new()

        # Case-insensitive lookup over the caller's values.
        $lookup = [System.Collections.Generic.Dictionary[System.String, System.Object]]::new([System.StringComparer]::OrdinalIgnoreCase)
        if ($null -ne $Values) { foreach ($k in $Values.Keys) { $lookup[[System.String]$k] = $Values[$k] } }

        $evaluator = [System.Text.RegularExpressions.MatchEvaluator] {
            param($m)
            $name = $m.Groups["name"].Value
            $isBuiltIn = $script:WrappBuiltInNames -contains $name
            $has = $lookup.ContainsKey($name)
            $value = if ($has) { [System.String]$lookup[$name] } else { $null }

            if ($isBuiltIn) {
                if (-not $has) {
                    if ($name -eq "Date") { $value = (Get-Date).ToString("yyyy-MM-dd") }
                    elseif ($name -eq "Author") { $value = $env:USERNAME }
                    else { $value = "" }
                }
                $script:__abReplaced++
                return [System.String]$value
            }
            if ($has) {
                if ([System.String]::IsNullOrEmpty($value) -and $script:AlwaysBlueNames -notcontains $name) { $script:__abLeftEmpty.Add($name); return $m.Value }
                $script:__abReplaced++
                return $value
            }
            $script:__abLeftUnknown.Add($name)
            return $m.Value
        }

        $script:__abReplaced = 0
        $script:__abLeftEmpty = $leftEmpty
        $script:__abLeftUnknown = $leftUnknown
        $result = [regex]::Replace($text, $script:PlaceholderPattern, $evaluator)
        $replaced = $script:__abReplaced

        if ($Report) {
            [PSCustomObject]@{
                PSTypeName  = "AlwaysBlue.PlaceholderReport"
                Text        = $result
                Replaced    = $replaced
                LeftEmpty   = [System.String[]]$leftEmpty.ToArray()
                LeftUnknown = [System.String[]]$leftUnknown.ToArray()
            }
        }
        else {
            $result
        }
    }
}
