function Initialize-AlwaysBlueBundleRepository {
    <#
        .SYNOPSIS
            Makes a bundle a git repository the way the Wrapp GUI does (git init in Script\, a .gitignore for Wrapp's .lock and logs),
            when it is not one already. Best-effort: returns the repository folder, or $null (with a warning) when git is missing or fails.
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Bundle
    )

    $existing = Get-AlwaysBlueBundleRepository -Bundle $Bundle
    if ($null -ne $existing) { return $existing }
    if ($null -eq (Get-AlwaysBlueGitPath)) {
        Write-AlwaysBlueLog -Message "Bundle: git is not installed; no history is kept for $Bundle" -Level "Warn"
        return $null
    }

    $scriptDir = Join-Path -Path $Bundle -ChildPath "Script"
    if (-not (Test-Path -LiteralPath $scriptDir -PathType "Container")) { return $null }
    $r = Invoke-AlwaysBlueGit -WorkingDirectory $scriptDir -Arguments @("init", "-q")
    if ($null -eq $r -or $r.ExitCode -ne 0) {
        Write-AlwaysBlueLog -Message "Bundle: git init failed in $scriptDir ($(if ($r) { $r.Error } else { 'git not found' })); no history is kept" -Level "Warn"
        return $null
    }
    $ignoreFile = Join-Path -Path $scriptDir -ChildPath ".gitignore"
    if (-not (Test-Path -LiteralPath $ignoreFile -PathType "Leaf")) {
        [System.IO.File]::WriteAllText($ignoreFile, ".lock`n*.log`n", [System.Text.UTF8Encoding]::new($false))
    }
    Write-AlwaysBlueLog -Message "Bundle: git repository initialised in $scriptDir"
    return $scriptDir
}
