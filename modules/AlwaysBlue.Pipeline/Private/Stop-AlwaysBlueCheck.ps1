function Stop-AlwaysBlueCheck {
    # An integrity check failed: the download goes to the quarantine (as Test-AlwaysBlueDownload does) and the cmdlet ends with the AB code.
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)] [System.String] $Path,
        [Parameter(Mandatory = $false)] [System.String] $QuarantinePath,
        [Parameter(Mandatory = $true)] [System.String] $Code,
        [Parameter(Mandatory = $true)] [System.String] $Message,
        [Parameter(Mandatory = $true)] [System.Management.Automation.PSCmdlet] $Cmdlet
    )
    $suffix = ""
    if (-not [System.String]::IsNullOrWhiteSpace($QuarantinePath) -and (Test-Path -LiteralPath $Path -PathType "Leaf")) {
        try {
            if (-not (Test-Path -LiteralPath $QuarantinePath)) { New-Item -ItemType "Directory" -Path $QuarantinePath -Force | Out-Null }
            $dest = Join-Path -Path $QuarantinePath -ChildPath ([System.IO.Path]::GetFileName($Path))
            Move-Item -LiteralPath $Path -Destination $dest -Force
            $record = "$Path.alwaysblue.json"
            if (Test-Path -LiteralPath $record -PathType "Leaf") { Move-Item -LiteralPath $record -Destination "$dest.alwaysblue.json" -Force }
            $suffix = ". File quarantined at $dest"
        }
        catch { $suffix = ". Quarantine failed: $($_.Exception.Message)" }
    }
    $Cmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code $Code -Message ($Message + $suffix) -Category "SecurityError" -TargetObject $Path))
}
