function Invoke-AlwaysBluePrepareStepDelete {
    <#
        .SYNOPSIS
            Prepare verb Delete: removes the file(s) matching Path (relative to the bundle).
    #>
    [CmdletBinding(SupportsShouldProcess = $false)]
    param ($Step, $Context, $Values, $Label)

    $pathText = Get-AlwaysBlueStepValue -Step $Step -Name "Path"
    $targets = @(Resolve-AlwaysBlueGlob -Glob (Resolve-AlwaysBluePreparePath -Path $pathText -Root $Context["Bundle"] -Values $Values))
    if ($targets.Count -eq 0) { Test-AlwaysBlueStepMissing -Step $Step -Label $Label -What $pathText | Out-Null; return }
    foreach ($t in $targets) {
        Remove-Item -LiteralPath $t -Force
        Write-AlwaysBlueLog -Message "Prepare ${Label}: deleted $t"
    }
}
