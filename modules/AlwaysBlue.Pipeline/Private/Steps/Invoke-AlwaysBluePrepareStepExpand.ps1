function Invoke-AlwaysBluePrepareStepExpand {
    <#
        .SYNOPSIS
            Prepare verb Expand: expands an archive (zip, cab, 7z) named by Source into the folder named by To.
    #>
    [CmdletBinding(SupportsShouldProcess = $false)]
    param ($Step, $Context, $Values, $Label)

    $sources = @(Resolve-AlwaysBlueGlob -Glob (Resolve-AlwaysBluePreparePath -Path (Get-AlwaysBlueStepValue -Step $Step -Name "Source") -Root $Context["Staging"] -Values $Values))
    if ($sources.Count -eq 0) { Test-AlwaysBlueStepMissing -Step $Step -Label $Label -What (Get-AlwaysBlueStepValue -Step $Step -Name "Source") | Out-Null; return }
    $to = Resolve-AlwaysBluePreparePath -Path (Get-AlwaysBlueStepValue -Step $Step -Name "To") -Root $Context["Bundle"] -Values $Values
    foreach ($archive in $sources) {
        Expand-AlwaysBlueArchive -Path $archive -Destination $to
        Write-AlwaysBlueLog -Message "Prepare ${Label}: expanded $([System.IO.Path]::GetFileName($archive)) into $to"
    }
}
