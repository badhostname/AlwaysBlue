function Save-AlwaysBlueBundleCommit {
    <#
        .SYNOPSIS
            Commits everything in a bundle's repository (Script\) as "AlwaysBlue <alwaysblue@localhost>" and returns the commit's SHA.
            Best-effort: $null (with a warning) when the bundle is not a repository, git is missing or the commit fails; nothing to commit
            returns the current HEAD.
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Bundle,

        [Parameter(Mandatory = $true)]
        [System.String] $Message
    )

    $repo = Get-AlwaysBlueBundleRepository -Bundle $Bundle
    if ($null -eq $repo) { return $null }
    $lock = Join-Path -Path (Join-Path -Path $repo -ChildPath ".git") -ChildPath "index.lock"
    if ((Test-Path -LiteralPath $lock -PathType "Leaf") -and ((Get-Item -LiteralPath $lock).LastWriteTimeUtc -lt [System.DateTime]::UtcNow.AddSeconds(-30))) {
        Remove-Item -LiteralPath $lock -Force -ErrorAction "SilentlyContinue"
    }

    $add = Invoke-AlwaysBlueGit -WorkingDirectory $repo -Arguments @("add", "-A")
    if ($null -eq $add) { return $null }
    if ($add.ExitCode -ne 0) {
        Write-AlwaysBlueLog -Message "Bundle: git add failed in $repo ($($add.Error)); the release is not committed" -Level "Warn"
        return $null
    }
    $commit = Invoke-AlwaysBlueGit -WorkingDirectory $repo -Arguments @("commit", "-q", "--no-verify", "-m", $Message)
    $head = Get-AlwaysBlueGitHead -Path $repo
    if ($commit.ExitCode -ne 0) {
        $text = "$($commit.Output) $($commit.Error)"
        if ($null -ne $head -and $text -match "nothing to commit|nothing added to commit|no changes added") {
            Write-AlwaysBlueLog -Message "Bundle: nothing new to commit in $repo (HEAD $($head.Substring(0, 7)))"
            return $head
        }
        Write-AlwaysBlueLog -Message "Bundle: git commit failed in $repo ($($text.Trim())); the release is not committed" -Level "Warn"
        return $null
    }
    if ($null -ne $head) { Write-AlwaysBlueLog -Message "Bundle: committed $($head.Substring(0, 7)) '$Message' in $repo" }
    return $head
}
