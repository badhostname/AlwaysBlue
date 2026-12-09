function Write-AlwaysBlueJsonFile {
    <#
        .SYNOPSIS
            Serializes an object to a JSON file: UTF-8 without BOM, depth 50, written atomically (temp file then move).
    #>
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Path,

        [Parameter(Mandatory = $true)]
        [System.Object] $InputObject
    )

    $json = $InputObject | ConvertTo-Json -Depth 50
    $directory = [System.IO.Path]::GetDirectoryName($Path)
    if (-not [System.String]::IsNullOrEmpty($directory) -and -not (Test-Path -LiteralPath $directory)) {
        New-Item -ItemType "Directory" -Path $directory -Force | Out-Null
    }
    $tmp = "$Path.tmp"
    [System.IO.File]::WriteAllText($tmp, $json, [System.Text.UTF8Encoding]::new($false))
    [System.IO.File]::Copy($tmp, $Path, $true)
    [System.IO.File]::Delete($tmp)
}
