function Invoke-AlwaysBlueGit {
    <#
        .SYNOPSIS
            Runs git in a folder as "AlwaysBlue <alwaysblue@localhost>" without touching any git configuration, and never throws.

        .DESCRIPTION
            The identity, commit.gpgsign=false, core.autocrlf=false and safe.directory=* are passed with -c for this one call
            only, so a bundle on a share owned by another account commits too and the technician's global config is left alone.
            Returns ExitCode, Output (stdout, trimmed) and Error (stderr, trimmed); $null when git is not installed. A hang is
            cut at TimeoutSeconds (exit code -1). The caller decides what a failure means: bundle history is best-effort.
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $WorkingDirectory,

        [Parameter(Mandatory = $true)]
        [System.String[]] $Arguments,

        [Parameter(Mandatory = $false)]
        [System.Int32] $TimeoutSeconds = 120
    )

    $git = Get-AlwaysBlueGitPath
    if ($null -eq $git) { return $null }

    # .NET Framework's ProcessStartInfo has no ArgumentList: quote each argument the way CommandLineToArgv reads it back.
    function ConvertTo-Argument ([System.String] $Value) {
        if ($Value.Length -gt 0 -and $Value.IndexOfAny([char[]]@(" ", "`t", '"')) -lt 0) { return $Value }
        return '"' + ($Value -replace '(\\*)"', '$1$1\"' -replace '(\\+)$', '$1$1') + '"'
    }
    $base = @("-c", "user.name=AlwaysBlue", "-c", "user.email=alwaysblue@localhost", "-c", "commit.gpgsign=false", "-c", "core.autocrlf=false", "-c", "safe.directory=*")
    $line = (@($base + $Arguments) | ForEach-Object { ConvertTo-Argument $_ }) -join " "

    $info = [System.Diagnostics.ProcessStartInfo]::new()
    $info.FileName = $git
    $info.Arguments = $line
    $info.WorkingDirectory = $WorkingDirectory
    $info.UseShellExecute = $false
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.RedirectStandardInput = $true
    $info.CreateNoWindow = $true
    $info.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0"
    $info.EnvironmentVariables["GIT_OPTIONAL_LOCKS"] = "0"

    $process = $null
    try {
        $process = [System.Diagnostics.Process]::Start($info)
        $process.StandardInput.Close()
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
            try { $process.Kill() } catch { Write-Verbose -Message "git kill: $($_.Exception.Message)" }
            return [PSCustomObject]@{ ExitCode = -1; Output = ""; Error = "git $($Arguments -join ' ') did not finish within $TimeoutSeconds s" }
        }
        $process.WaitForExit()
        return [PSCustomObject]@{ ExitCode = $process.ExitCode; Output = $stdout.Result.Trim(); Error = $stderr.Result.Trim() }
    }
    catch {
        return [PSCustomObject]@{ ExitCode = -1; Output = ""; Error = $_.Exception.Message }
    }
    finally {
        if ($null -ne $process) { $process.Dispose() }
    }
}
