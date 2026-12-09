function Resolve-AlwaysBlueCheckFile {
    <#
        .SYNOPSIS
            The file(s) a check looks at: In (a glob) relative to the download's folder, or, when Archive names an archive
            (a glob relative to the download's folder, or the download itself), relative to that archive's contents,
            extracted once per archive into the staging folder. An empty In is the download itself.
            Throws when nothing matches: a check that cannot see its file has failed.
    #>
    [OutputType([System.String[]])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)] [System.Object] $Check,
        [Parameter(Mandatory = $true)] [System.Collections.IDictionary] $Context
    )

    $in = Get-AlwaysBlueStepValue -Step $Check -Name "In"
    $archive = Get-AlwaysBlueStepValue -Step $Check -Name "Archive"
    $root = [System.String]$Context["Folder"]

    if (-not [System.String]::IsNullOrWhiteSpace($archive)) {
        $archiveFile = $null
        if ([System.IO.Path]::GetFileName([System.String]$Context["Path"]) -like $archive) { $archiveFile = [System.String]$Context["Path"] }
        else {
            $hits = @(Resolve-AlwaysBlueGlob -Glob (Join-Path -Path $root -ChildPath $archive))
            if ($hits.Count -gt 0) { $archiveFile = $hits[0] }
        }
        if ($null -eq $archiveFile) { throw "no archive matches '$archive' beside $([System.IO.Path]::GetFileName([System.String]$Context['Path']))" }
        $extracted = $Context["Extracted"]
        if (-not $extracted.ContainsKey($archiveFile)) {
            $stamp = (Get-FileHash -LiteralPath $archiveFile -Algorithm "SHA256").Hash.Substring(0, 8).ToLowerInvariant()
            $dest = Join-Path -Path ([System.String]$Context["Staging"]) -ChildPath ("check-" + [System.IO.Path]::GetFileNameWithoutExtension($archiveFile) + "-" + $stamp)
            if (Test-Path -LiteralPath $dest) { Remove-Item -LiteralPath $dest -Recurse -Force }
            Expand-AlwaysBlueArchive -Path $archiveFile -Destination $dest
            $extracted[$archiveFile] = $dest
        }
        $root = [System.String]$extracted[$archiveFile]
        if ([System.String]::IsNullOrWhiteSpace($in)) { throw "a check with Archive needs In: the file inside the archive to look at" }
    }
    elseif ([System.String]::IsNullOrWhiteSpace($in)) {
        return [System.String[]]@([System.String]$Context["Path"])
    }

    $files = @(Resolve-AlwaysBlueGlob -Glob (Join-Path -Path $root -ChildPath $in))
    if ($files.Count -eq 0) { throw "nothing matches '$in' in $root" }
    return [System.String[]]$files
}
