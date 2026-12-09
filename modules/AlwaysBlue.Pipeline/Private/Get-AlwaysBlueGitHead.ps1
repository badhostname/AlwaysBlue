function Get-AlwaysBlueGitHead {
    <#
        .SYNOPSIS
            The commit a repository's HEAD points at (full SHA), or $null when the folder is not a repository, has no commit yet or git is missing.
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $false)]
        [AllowNull()]
        [AllowEmptyString()]
        [System.String] $Path
    )

    if ([System.String]::IsNullOrWhiteSpace($Path) -or -not (Test-Path -LiteralPath (Join-Path -Path $Path -ChildPath ".git"))) { return $null }
    $r = Invoke-AlwaysBlueGit -WorkingDirectory $Path -Arguments @("rev-parse", "--verify", "--quiet", "HEAD") -TimeoutSeconds 30
    if ($null -eq $r -or $r.ExitCode -ne 0 -or $r.Output -notmatch '^[0-9a-f]{40}$') { return $null }
    return $r.Output
}
