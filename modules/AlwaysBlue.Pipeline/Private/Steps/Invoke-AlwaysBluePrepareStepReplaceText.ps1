function Invoke-AlwaysBluePrepareStepReplaceText {
    <#
        .SYNOPSIS
            Prepare verb ReplaceText: regex Find replaced by Replace (placeholders expanded) in File (relative to the bundle).
    #>
    [CmdletBinding(SupportsShouldProcess = $false)]
    param ($Step, $Context, $Values, $Label)

    $fileText = Get-AlwaysBlueStepValue -Step $Step -Name "File"
    $file = Resolve-AlwaysBluePreparePath -Path $fileText -Root $Context["Bundle"] -Values $Values
    if (-not (Test-Path -LiteralPath $file -PathType "Leaf")) { Test-AlwaysBlueStepMissing -Step $Step -Label $Label -What $fileText | Out-Null; return }
    $find = Get-AlwaysBlueStepValue -Step $Step -Name "Find"
    $replace = Expand-AlwaysBluePlaceholder -InputObject ([System.String](Get-AlwaysBlueStepValue -Step $Step -Name "Replace")) -Values $Values
    $text = Get-Content -LiteralPath $file -Raw
    $rx = [regex]::new($find, [System.Text.RegularExpressions.RegexOptions]::Multiline, [System.TimeSpan]::FromSeconds(5))
    $count = $rx.Matches($text).Count
    if ($count -eq 0) { Test-AlwaysBlueStepMissing -Step $Step -Label $Label -What "pattern '$find' in $fileText" | Out-Null; return }
    [System.IO.File]::WriteAllText($file, $rx.Replace($text, $replace), [System.Text.UTF8Encoding]::new($false))
    Write-AlwaysBlueLog -Message "Prepare ${Label}: $count replacement(s) in $([System.IO.Path]::GetFileName($file))"
}
