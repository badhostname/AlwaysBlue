function Invoke-AlwaysBluePrepareStepRename {
    <#
        .SYNOPSIS
            Prepare verb Rename: renames the one file matching Path to NewName (placeholders allowed).
    #>
    [CmdletBinding(SupportsShouldProcess = $false)]
    param ($Step, $Context, $Values, $Label)

    $pathText = Get-AlwaysBlueStepValue -Step $Step -Name "Path"
    $targets = @(Resolve-AlwaysBlueGlob -Glob (Resolve-AlwaysBluePreparePath -Path $pathText -Root $Context["Bundle"] -Values $Values))
    if ($targets.Count -eq 0) { Test-AlwaysBlueStepMissing -Step $Step -Label $Label -What $pathText | Out-Null; return }
    if ($targets.Count -gt 1) { throw "Rename matched $($targets.Count) files; it needs exactly one" }
    $newName = Expand-AlwaysBluePlaceholder -InputObject (Get-AlwaysBlueStepValue -Step $Step -Name "NewName") -Values $Values
    $dest = Join-Path -Path ([System.IO.Path]::GetDirectoryName($targets[0])) -ChildPath $newName
    Move-Item -LiteralPath $targets[0] -Destination $dest -Force
    Write-AlwaysBlueLog -Message "Prepare ${Label}: renamed $([System.IO.Path]::GetFileName($targets[0])) -> $newName"
}
