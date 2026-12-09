function Invoke-AlwaysBlueCheckTextVersion {
    <#
        .SYNOPSIS
            Check verb TextVersion: the version a regular expression's first group finds in a text file (In, inside Archive
            when given), such as Chrome Enterprise's VERSION file. Pattern defaults to a dotted number. Returns the version.
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param ($Check, $Context)

    $file = @(Resolve-AlwaysBlueCheckFile -Check $Check -Context $Context)[0]
    $pattern = Get-AlwaysBlueStepValue -Step $Check -Name "Pattern"
    if ([System.String]::IsNullOrWhiteSpace($pattern)) { $pattern = '(\d+(?:\.\d+)+)' }
    $text = Get-Content -LiteralPath $file -Raw
    $m = [System.Text.RegularExpressions.Regex]::Match($text, $pattern, [System.Text.RegularExpressions.RegexOptions]::Multiline, [System.TimeSpan]::FromSeconds(2))
    if (-not $m.Success) { throw "no version matches '$pattern' in $([System.IO.Path]::GetFileName($file))" }
    $value = if ($m.Groups.Count -gt 1) { $m.Groups[1].Value } else { $m.Value }
    return $value.Trim()
}
