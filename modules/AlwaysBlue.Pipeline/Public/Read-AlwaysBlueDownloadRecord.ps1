function Read-AlwaysBlueDownloadRecord {
    <#
        .SYNOPSIS
            Reads the record beside a download (<installer>.alwaysblue.json), given the installer's path or the
            record's. Returns the record with a Matches property (the file is there and its SHA-256 is the record's),
            or $null when there is no record or it does not parse.

        .EXAMPLE
            $r = Read-AlwaysBlueDownloadRecord -Path C:\AlwaysBlue\Work\Downloads\7zip\25.01\7z2501-x64.msi
            if ($r -and $r.Matches) { "the file is $($r.App) $($r.Version), proven $($r.VerifiedUtc)" }
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true, Position = 0)] [System.String] $Path
    )

    if ($Path.EndsWith(".alwaysblue.json", [System.StringComparison]::OrdinalIgnoreCase)) {
        $recordPath = $Path
        $filePath = $Path.Substring(0, $Path.Length - ".alwaysblue.json".Length)
    }
    else {
        $recordPath = Get-AlwaysBlueDownloadRecordPath -Path $Path
        $filePath = $Path
    }
    if (-not (Test-Path -LiteralPath $recordPath -PathType "Leaf")) { return $null }
    try { $record = Get-Content -LiteralPath $recordPath -Raw -Encoding "UTF8" | ConvertFrom-Json }
    catch {
        Write-AlwaysBlueLog -Message "Download record $recordPath does not parse: $($_.Exception.Message)" -Level "Warn"
        return $null
    }
    if ($null -eq $record -or [System.String]::IsNullOrWhiteSpace([System.String]$record.Sha256)) { return $null }

    $same = $false
    if (Test-Path -LiteralPath $filePath -PathType "Leaf") {
        $sha = (Get-FileHash -LiteralPath $filePath -Algorithm "SHA256").Hash
        $same = [System.String]::Equals($sha, ([System.String]$record.Sha256).Trim(), [System.StringComparison]::OrdinalIgnoreCase)
    }
    $record | Add-Member -MemberType "NoteProperty" -Name "RecordPath" -Value $recordPath -Force
    $record | Add-Member -MemberType "NoteProperty" -Name "FilePath" -Value $filePath -Force
    $record | Add-Member -MemberType "NoteProperty" -Name "Matches" -Value $same -Force
    return $record
}
