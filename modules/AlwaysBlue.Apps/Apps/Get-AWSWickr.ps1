function Get-AWSWickr {
    <#
        .SYNOPSIS
            Returns the current AWS Wickr desktop client for Windows, one object per channel (Pro, Enterprise). Wickr
            publishes a "latest" link per channel that redirects to the versioned MSI on S3, and the version is read
            from that file name (WickrPro-6.78.8 001.msi). The link answers GET only (a HEAD request hangs), so it is
            resolved with Resolve-AlwaysBlueDownloadUri, which reads the headers and never the body.
            The client installs per user (MSIINSTALLPERUSER=1) under %LOCALAPPDATA%\Programs\Amazon Web Services, Wickr.

        .NOTES
            Manifest: Manifests\AWSWickr.json
            - Get.Download.Uri: the "latest" link of each channel, keyed by channel name.
            - Get.Download.Architecture: the client's architecture (the link does not say).
            - Get.MatchVersion: regex with one capture group that reads the version from the resolved file name.
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $false, Position = 0)]
        [ValidateNotNull()]
        [System.Management.Automation.PSObject]
        $res = (Get-FunctionResource -AppName ("$($MyInvocation.MyCommand)".Split("-"))[1])
    )

    foreach ($Channel in ($res.Get.Download.Uri.Keys | Sort-Object)) {
        $Resolved = Resolve-AlwaysBlueDownloadUri -Uri $res.Get.Download.Uri[$Channel]
        if ($null -eq $Resolved) { continue }
        Write-Verbose -Message "$($MyInvocation.MyCommand): $Channel resolved to $($Resolved.ResponseUri.AbsoluteUri)."

        # The version is in the file name; a name without one means Wickr changed its naming, so say so rather than guess
        $Version = [RegEx]::Match($Resolved.Filename, $res.Get.MatchVersion).Groups[1].Value
        if ([System.String]::IsNullOrWhiteSpace($Version)) {
            throw "[AB2003] AWS Wickr $Channel resolved to '$($Resolved.Filename)', which carries no version matching '$($res.Get.MatchVersion)'. Adjust Get.MatchVersion in the manifest."
        }

        $PSObject = [PSCustomObject] @{
            Version      = $Version
            Channel      = $Channel
            Architecture = $res.Get.Download.Architecture
            Type         = Get-FileType -File $Resolved.Filename
            Date         = $Resolved.LastModified
            Size         = $Resolved.ContentLength
            Filename     = $Resolved.Filename
            URI          = $Resolved.ResponseUri.AbsoluteUri
        }
        Write-Output -InputObject $PSObject
    }
}
