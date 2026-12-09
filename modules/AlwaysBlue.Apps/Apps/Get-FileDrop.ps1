function Get-FileDrop {
    <#
        .SYNOPSIS
            Returns version and download details for installer files dropped into a local or UNC folder.
            Version is read from the file's ProductVersion, then FileVersion, then a 'version.json' beside the file.

        .EXAMPLE
            Get-AlwaysBlueApp -Name "FileDrop" -AppParams @{ Path = "D:\Installers\MyApp"; Filter = "*.msi" }
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $false, Position = 0)]
        [ValidateNotNull()]
        [System.Management.Automation.PSObject]
        $res = (Get-FunctionResource -AppName ("$($MyInvocation.MyCommand)".Split("-"))[1]),

        [Parameter(Mandatory = $false, Position = 1)]
        [System.String] $Path,

        [Parameter(Mandatory = $false, Position = 2)]
        [System.String] $Filter
    )

    # Resolve parameters from the manifest when not passed explicitly
    if (-not $PSBoundParameters.ContainsKey("Path")) {
        $Path = $res.Get.Path
    }
    if (-not $PSBoundParameters.ContainsKey("Filter") -or [System.String]::IsNullOrWhiteSpace($Filter)) {
        $Filter = $res.Get.Filter
    }
    if ([System.String]::IsNullOrWhiteSpace($Filter)) {
        $Filter = "*.msi"
    }
    if ([System.String]::IsNullOrWhiteSpace($Path)) {
        throw "$($MyInvocation.MyCommand): no folder specified. Pass -AppParams @{ Path = '<folder>'; Filter = '*.msi' } or set 'Get.Path' in the manifest."
    }
    $Path = [System.Environment]::ExpandEnvironmentVariables($Path)
    if (-not (Test-Path -Path $Path -PathType "Container")) {
        throw [System.IO.DirectoryNotFoundException]::New("$($MyInvocation.MyCommand): folder not found: $Path.")
    }
    Write-Verbose -Message "$($MyInvocation.MyCommand): search '$Path' for '$Filter'."

    # Read the optional version.json beside the files once
    $VersionJson = $null
    $VersionFile = Join-Path -Path $Path -ChildPath "version.json"
    if (Test-Path -Path $VersionFile -PathType "Leaf") {
        try {
            $VersionJson = Get-Content -Path $VersionFile -Raw -ErrorAction "Stop" | ConvertFrom-Json -ErrorAction "Stop"
            Write-Verbose -Message "$($MyInvocation.MyCommand): read version from: $VersionFile."
        }
        catch {
            Write-Warning -Message "$($MyInvocation.MyCommand): failed to read '$VersionFile': $($_.Exception.Message)."
        }
    }

    $Files = Get-ChildItem -Path $Path -Filter $Filter -File -ErrorAction "Stop" | Sort-Object -Property "Name"
    if ($null -eq $Files -or @($Files).Count -eq 0) {
        Write-Warning -Message "$($MyInvocation.MyCommand): no files matching '$Filter' found in: $Path."
    }

    foreach ($File in $Files) {
        # Determine the version: ProductVersion, then FileVersion, then version.json
        $Version = $null
        foreach ($Candidate in @($File.VersionInfo.ProductVersion, $File.VersionInfo.FileVersion)) {
            if (-not [System.String]::IsNullOrWhiteSpace($Candidate)) {
                $Match = [RegEx]::Match($Candidate, "\d+(\.\d+){1,3}")
                if ($Match.Success) {
                    $Version = $Match.Value
                }
                else {
                    $Version = "$Candidate".Trim()
                }
                break
            }
        }
        if ([System.String]::IsNullOrWhiteSpace($Version) -and $null -ne $VersionJson -and -not [System.String]::IsNullOrWhiteSpace($VersionJson.Version)) {
            $Version = "$($VersionJson.Version)".Trim()
        }
        if ([System.String]::IsNullOrWhiteSpace($Version)) {
            Write-Warning -Message "$($MyInvocation.MyCommand): unable to determine a version for '$($File.Name)'. Add a 'version.json' with { `"Version`": `"x.y.z`" } beside the file."
            $Version = "Unknown"
        }

        $PSObject = [PSCustomObject] @{
            Version  = $Version
            Date     = $File.LastWriteTime
            Size     = $File.Length
            Sha256   = (Get-FileHash -Path $File.FullName -Algorithm "SHA256" -ErrorAction "Stop").Hash
            Type     = Get-FileType -File $File.Name
            Filename = $File.Name
            URI      = ([System.Uri]$File.FullName).AbsoluteUri
        }
        Write-Output -InputObject $PSObject
    }
}
