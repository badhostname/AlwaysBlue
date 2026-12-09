function Write-AlwaysBlueDownloadRecord {
    <#
        .SYNOPSIS
            Writes the record that sits beside a verified download: <installer>.alwaysblue.json, saying which app and
            version the file is, where it came from, its SHA-256, size and signer, and when it was proven.

        .DESCRIPTION
            The record makes the download folder describe itself, so the file is a source of truth beside the state
            store: a lost state is rebuilt from it (Read-AlwaysBlueDownloadRecord), and a file whose hash no longer
            matches it is caught. It holds no secret. Returns the record's path.

        .EXAMPLE
            Write-AlwaysBlueDownloadRecord -Path C:\AlwaysBlue\Work\Downloads\7zip\25.01\7z2501-x64.msi -App 7zip -Version 25.01 -Sha256 $r.Sha256 -Size $r.Size
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true, Position = 0)] [System.String] $Path,
        [Parameter(Mandatory = $true)] [System.String] $App,
        [Parameter(Mandatory = $true)] [System.String] $Version,
        [Parameter(Mandatory = $true)] [System.String] $Sha256,
        [Parameter(Mandatory = $true)] [System.Int64] $Size,
        [Parameter(Mandatory = $false)] [System.String] $AlwaysBlueId,
        [Parameter(Mandatory = $false)] [System.String] $DotVersion,
        # What the source called the version when the real one was read from inside the download.
        [Parameter(Mandatory = $false)] [System.String] $SourceVersion,
        [Parameter(Mandatory = $false)] [System.String] $Source,
        [Parameter(Mandatory = $false)] [System.String] $SourceApp,
        [Parameter(Mandatory = $false)] [System.String] $Uri,
        [Parameter(Mandatory = $false)] [System.String] $Signer,
        [Parameter(Mandatory = $false)] [System.String] $SignerThumbprint,
        [Parameter(Mandatory = $false)] [System.String] $ProductCode,
        [Parameter(Mandatory = $false)] [System.String] $RunId,
        [Parameter(Mandatory = $false)] [System.DateTime] $VerifiedUtc = [System.DateTime]::UtcNow
    )

    $culture = [System.Globalization.CultureInfo]::InvariantCulture
    $blank = { param($v) if ([System.String]::IsNullOrWhiteSpace($v)) { $null } else { ([System.String]$v).Trim() } }
    $record = [ordered]@{
        App              = $App
        AlwaysBlueId     = & $blank $AlwaysBlueId
        Version          = $Version
        DotVersion       = & $blank $DotVersion
        SourceVersion    = & $blank $SourceVersion
        Source           = & $blank $Source
        SourceApp        = & $blank $SourceApp
        Uri              = & $blank $Uri
        Filename         = [System.IO.Path]::GetFileName($Path)
        Sha256           = $Sha256.Trim().ToLowerInvariant()
        Size             = $Size
        Signer           = & $blank $Signer
        SignerThumbprint = & $blank $SignerThumbprint
        ProductCode      = & $blank $ProductCode
        VerifiedUtc      = $VerifiedUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", $culture)
        RunId            = & $blank $RunId
        Host             = [System.Environment]::MachineName
    }
    $recordPath = Get-AlwaysBlueDownloadRecordPath -Path $Path
    Write-AlwaysBlueJsonFile -Path $recordPath -InputObject ([PSCustomObject]$record)
    return $recordPath
}
