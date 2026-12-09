function Expand-AlwaysBlueArchive {
    <#
        .SYNOPSIS
            Expands a .zip (Expand-Archive), .cab (expand.exe) or .7z (7z.exe) archive into a folder.
    #>
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Path,

        [Parameter(Mandatory = $true)]
        [System.String] $Destination
    )

    if (-not (Test-Path -LiteralPath $Destination)) { New-Item -ItemType "Directory" -Path $Destination -Force | Out-Null }
    $extension = [System.IO.Path]::GetExtension($Path).ToLowerInvariant()
    switch ($extension) {
        ".zip" {
            $previous = $global:ProgressPreference
            $global:ProgressPreference = "SilentlyContinue"
            try { Expand-Archive -LiteralPath $Path -DestinationPath $Destination -Force -ErrorAction "Stop" }
            finally { $global:ProgressPreference = $previous }
        }
        ".cab" {
            $output = & "$env:SystemRoot\System32\expand.exe" -R $Path -F:* $Destination 2>&1
            if ($LASTEXITCODE -ne 0) { throw "expand.exe exited with $LASTEXITCODE for ${Path}: $output" }
        }
        ".7z" {
            $sevenZip = Join-Path -Path $env:ProgramFiles -ChildPath "7-Zip\7z.exe"
            if (-not (Test-Path -LiteralPath $sevenZip)) { $sevenZip = "7z.exe" }
            $output = & $sevenZip x -y "-o$Destination" $Path 2>&1
            if ($LASTEXITCODE -ne 0) { throw "7z.exe exited with $LASTEXITCODE for ${Path}: $output" }
        }
        default {
            throw [System.NotSupportedException]::new("Cannot expand $extension archives (zip, cab and 7z are supported)")
        }
    }
}
