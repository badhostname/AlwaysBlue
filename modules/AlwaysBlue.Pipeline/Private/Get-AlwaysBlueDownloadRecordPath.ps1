function Get-AlwaysBlueDownloadRecordPath {
    # The record beside a download: <installer>.alwaysblue.json, in the installer's folder.
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param ([Parameter(Mandatory = $true)] [System.String] $Path)
    return "$Path.alwaysblue.json"
}
