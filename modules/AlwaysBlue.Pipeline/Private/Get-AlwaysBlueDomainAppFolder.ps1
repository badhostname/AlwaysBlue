function Get-AlwaysBlueDomainAppFolder {
    <#
        .SYNOPSIS
            The Domain.<fqdn>.AppFolder a bundle's real folder implies, as Wrapp 1.0.15 computes it.

        .DESCRIPTION
            Mirrors Wrapp's BundleService.AppFolderFromBundleDirectory and its fallback in CreateBundleAsync:

            1. When the bundle sits under the domain's distribution root (-DistributionRoot, the domain's isDistPath): the
               bundle's parent folder relative to that root (Template\Ricoh\Universal_Print_Driver_PCL6 for a bundle at
               \\dist\packages$\Template\Ricoh\Universal_Print_Driver_PCL6\4_45_0_0), so isDistPath\AppFolder\<version folder>
               is exactly the bundle whatever the depth.
            2. Otherwise the two folder names above the bundle (Vendor\App for Vendor\App\Version); not when the folder above
               them is a drive or share root, or a share ending in $.
            3. Failing both: FolderName(Company)\FolderName(Name), where FolderName drops what a file name cannot hold, turns
               ".." into "_" and trims; -FolderNameSpaces Underscores (Wrapp's FolderNameSpaces setting) also writes spaces as "_".

            Returns "" when even the fallback is empty (Wrapp then leaves AppFolder as it was).
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Bundle,

        [Parameter(Mandatory = $false)]
        [System.String] $DistributionRoot,

        [Parameter(Mandatory = $false)]
        [System.String] $Company,

        [Parameter(Mandatory = $false)]
        [System.String] $Name,

        [Parameter(Mandatory = $false)]
        [ValidateSet("Spaces", "Underscores")]
        [System.String] $FolderNameSpaces = "Spaces"
    )

    # Path.TrimEndingDirectorySeparator: one trailing separator goes, unless the path is a root (C:\, \\server\share\).
    function Get-TrimmedPath ([System.String] $Value) {
        $root = [System.IO.Path]::GetPathRoot($Value)
        if ($Value.Length -gt $root.Length -and ($Value.EndsWith("\") -or $Value.EndsWith("/"))) { return $Value.Substring(0, $Value.Length - 1) }
        return $Value
    }
    function Test-RootPath ([System.String] $Value) {
        $root = [System.IO.Path]::GetPathRoot($Value)
        return -not [System.String]::IsNullOrEmpty($root) -and [System.String]::Equals($root.TrimEnd("\", "/"), $Value.TrimEnd("\", "/"), [System.StringComparison]::OrdinalIgnoreCase)
    }
    function ConvertTo-FolderName ([System.String] $Value) {
        if ([System.String]::IsNullOrEmpty($Value)) { return "" }
        $clean = $Value.Replace("..", "_")
        foreach ($c in [System.IO.Path]::GetInvalidFileNameChars()) { $clean = $clean.Replace([System.String]$c, "") }
        $clean = $clean.Trim()
        if ($FolderNameSpaces -eq "Underscores") { $clean = $clean.Replace(" ", "_") }
        return $clean
    }

    if (-not [System.String]::IsNullOrWhiteSpace($Bundle)) {
        # 1. Under the domain's distribution root.
        if (-not [System.String]::IsNullOrWhiteSpace($DistributionRoot)) {
            try {
                $rootPath = Get-TrimmedPath ([System.IO.Path]::GetFullPath($DistributionRoot.Trim()))
                $bundlePath = Get-TrimmedPath ([System.IO.Path]::GetFullPath($Bundle.Trim()))
                $parent = [System.IO.Path]::GetDirectoryName($bundlePath)
                if (-not [System.String]::IsNullOrEmpty($parent) -and $parent.Length -gt $rootPath.Length -and
                    $parent.StartsWith($rootPath + [System.IO.Path]::DirectorySeparatorChar, [System.StringComparison]::OrdinalIgnoreCase)) {
                    return $parent.Substring($rootPath.Length + 1)
                }
            }
            catch [System.ArgumentException], [System.NotSupportedException], [System.IO.PathTooLongException] {
                Write-Verbose -Message "isDistPath '$DistributionRoot' is not a usable path: $($_.Exception.Message)"
            }
        }

        # 2. The two folder names above the bundle.
        $trimmed = $Bundle.TrimEnd("/", "\")
        $appDir = [System.IO.Path]::GetDirectoryName($trimmed)
        if (-not [System.String]::IsNullOrEmpty($appDir) -and -not (Test-RootPath $appDir)) {
            $app = [System.IO.Path]::GetFileName($appDir)
            $vendorDir = [System.IO.Path]::GetDirectoryName($appDir)
            if (-not [System.String]::IsNullOrEmpty($vendorDir) -and -not (Test-RootPath $vendorDir)) {
                $vendor = [System.IO.Path]::GetFileName($vendorDir)
                $shareRoot = $vendorDir.EndsWith(":") -or $vendorDir.TrimEnd("\").EndsWith("$")
                if (-not [System.String]::IsNullOrEmpty($app) -and -not [System.String]::IsNullOrEmpty($vendor) -and -not $shareRoot) {
                    return "$vendor\$app"
                }
            }
        }
    }

    # 3. Company\Name as folder names.
    return (@((ConvertTo-FolderName $Company), (ConvertTo-FolderName $Name)) | Where-Object { $_ }) -join "\"
}
