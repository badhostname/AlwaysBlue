function Copy-AlwaysBluePrepareFiles {
    <#
        .SYNOPSIS
            The Copy and Move verbs share this: resolve Source (glob, relative to staging), resolve To (relative to the bundle), copy or move.
            One source and a To that has an extension and is not an existing folder means To names the destination file.
    #>
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)] $Step,
        [Parameter(Mandatory = $true)] $Context,
        [Parameter(Mandatory = $true)] $Values,
        [Parameter(Mandatory = $true)] $Label,
        [Parameter(Mandatory = $false)] [System.Boolean] $Move = $false
    )

    $sourceText = Get-AlwaysBlueStepValue -Step $Step -Name "Source"
    $sources = @(Resolve-AlwaysBlueGlob -Glob (Resolve-AlwaysBluePreparePath -Path $sourceText -Root $Context["Staging"] -Values $Values))
    if ($sources.Count -eq 0) { Test-AlwaysBlueStepMissing -Step $Step -Label $Label -What $sourceText | Out-Null; return }
    $to = Resolve-AlwaysBluePreparePath -Path (Get-AlwaysBlueStepValue -Step $Step -Name "To") -Root $Context["Bundle"] -Values $Values
    $toIsFile = ($sources.Count -eq 1) -and -not (Test-Path -LiteralPath $to -PathType "Container") -and [System.IO.Path]::HasExtension($to)
    foreach ($src in $sources) {
        $dest = if ($toIsFile) { $to } else { Join-Path -Path $to -ChildPath ([System.IO.Path]::GetFileName($src)) }
        $destDir = [System.IO.Path]::GetDirectoryName($dest)
        if (-not (Test-Path -LiteralPath $destDir)) { New-Item -ItemType "Directory" -Path $destDir -Force | Out-Null }
        if ($Move) { Move-Item -LiteralPath $src -Destination $dest -Force } else { Copy-Item -LiteralPath $src -Destination $dest -Force }
        Write-AlwaysBlueLog -Message ("Prepare ${Label}: {0} {1} -> {2}" -f $(if ($Move) { "moved" } else { "copied" }), $src, $dest)
    }
}
