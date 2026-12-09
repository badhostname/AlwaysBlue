function Resolve-AlwaysBlueGlob {
    <#
        .SYNOPSIS
            Files matching a glob. The fixed part of the path is the base folder; the rest may hold * and ?,
            and "**" matches any depth: "B\*.mst", "Staging\**\*.msi", "Staging\**\Installers\*.msi".
            Returns full paths, sorted. A path without wildcards returns itself when the file exists.
    #>
    [OutputType([System.String[]])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true, Position = 0)]
        [System.String] $Glob
    )

    # A single match unrolls to a string on the pipeline: callers wrap the call in @( ) to get an array in every case.
    $normalized = $Glob.Replace("/", "\")
    if ($normalized.IndexOfAny([char[]]@("*", "?")) -lt 0) {
        if (Test-Path -LiteralPath $normalized -PathType "Leaf") { return [System.String[]]@([System.IO.Path]::GetFullPath($normalized)) }
        return [System.String[]]@()
    }

    $segments = $normalized.Split("\")
    $fixedCount = 0
    while ($fixedCount -lt $segments.Length -and $segments[$fixedCount].IndexOfAny([char[]]@("*", "?")) -lt 0) { $fixedCount++ }
    $baseDir = if ($fixedCount -eq 0) { (Get-Location).Path } else { ($segments[0..($fixedCount - 1)] -join "\") }
    if ($baseDir.EndsWith(":")) { $baseDir += "\" }
    if (-not (Test-Path -LiteralPath $baseDir -PathType "Container")) { return [System.String[]]@() }
    $rest = @($segments[$fixedCount..($segments.Length - 1)])

    $recursive = ($rest -contains "**")
    $pattern = if ($rest[-1] -eq "**") { "*" } else { $rest[-1] }
    $middle = @($rest[0..([System.Math]::Max(0, $rest.Length - 2))] | Where-Object { $_ -ne "**" -and $_ -ne $rest[-1] })
    if ($rest.Length -le 1) { $middle = @() }

    $files = @()
    if ($recursive) {
        $files = @([System.IO.Directory]::EnumerateFiles($baseDir, $pattern, [System.IO.SearchOption]::AllDirectories))
        if ($middle.Count -gt 0) {
            $files = @($files | Where-Object {
                    $relDirs = (Get-AlwaysBlueRelativePath -Root $baseDir -Path ([System.IO.Path]::GetDirectoryName($_))).Split("\")
                    $ok = $true
                    foreach ($m in $middle) { if ($relDirs -notcontains $m) { $ok = $false } }
                    $ok
                })
        }
    }
    elseif ($middle.Count -gt 0) {
        $dirs = @($baseDir)
        foreach ($m in $middle) {
            $dirs = @($dirs | ForEach-Object { if (Test-Path -LiteralPath $_ -PathType "Container") { [System.IO.Directory]::EnumerateDirectories($_, $m) } })
        }
        $files = @($dirs | ForEach-Object { [System.IO.Directory]::EnumerateFiles($_, $pattern) })
    }
    else {
        $files = @([System.IO.Directory]::EnumerateFiles($baseDir, $pattern))
    }
    return [System.String[]]@($files | ForEach-Object { [System.IO.Path]::GetFullPath($_) } | Sort-Object)
}
