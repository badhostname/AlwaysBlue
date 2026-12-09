function Get-AlwaysBlueGitPath {
    <#
        .SYNOPSIS
            The full path of git.exe on PATH, cached once found; $null when git is not installed (bundle history is then skipped).
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param ()

    if (-not [System.String]::IsNullOrEmpty($script:AlwaysBlueGitPath) -and (Test-Path -LiteralPath $script:AlwaysBlueGitPath -PathType "Leaf")) {
        return $script:AlwaysBlueGitPath
    }
    $command = Get-Command -Name "git.exe" -CommandType "Application" -ErrorAction "SilentlyContinue" | Select-Object -First 1
    if ($null -eq $command) { $command = Get-Command -Name "git" -CommandType "Application" -ErrorAction "SilentlyContinue" | Select-Object -First 1 }
    if ($null -eq $command) { return $null }
    $script:AlwaysBlueGitPath = $command.Source
    return $script:AlwaysBlueGitPath
}
