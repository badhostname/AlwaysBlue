function Save-AlwaysBlueApp {
    <#
        .SYNOPSIS
            Downloads the installer referenced by an application object and verifies its SHA256 hash when known.
            Based on Save-EvergreenApp from the Evergreen module (MIT, Aaron Parker).

        .DESCRIPTION
            A file already in the folder whose SHA-256 is the object's Sha256 (or -SkipIfSha256) is reused, even with
            -Force: nothing is downloaded again. Otherwise the file is downloaded to <name>.part and moved into place
            once complete, so a broken download never leaves a half file under the real name. Progress goes to the
            information stream (tag AlwaysBlue.Progress): "Downloading <name>: 4.2 of 12.0 MB (35%)". Every AlwaysBlue
            source downloads through it, Evergreen's too.
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $true, DefaultParameterSetName = "Path")]
    [Alias("saba")]
    param (
        [Parameter(
            Mandatory = $true,
            Position = 0,
            ValueFromPipeline,
            HelpMessage = "Pass an application object from Get-AlwaysBlueApp.")]
        [ValidateNotNull()]
        [System.Management.Automation.PSObject] $InputObject,

        [Parameter(
            Mandatory = $false,
            Position = 1,
            ValueFromPipelineByPropertyName,
            HelpMessage = "Specify a top-level directory path where the application installers will be saved into.",
            ParameterSetName = "Path")]
        [System.IO.FileInfo] $Path,

        [Parameter(
            Mandatory = $false,
            Position = 1,
            ValueFromPipelineByPropertyName,
            HelpMessage = "Specify a single directory path where all application installers will be saved into.",
            ParameterSetName = "CustomPath")]
        [Alias("LiteralPath")]
        [System.IO.FileInfo] $CustomPath,

        [Parameter(Mandatory = $false, Position = 2)]
        [System.String] $Proxy,

        [Parameter(Mandatory = $false, Position = 3)]
        [System.Management.Automation.PSCredential]
        $ProxyCredential = [System.Management.Automation.PSCredential]::Empty,

        [Parameter()]
        [ValidateNotNullOrEmpty()]
        [System.String] $UserAgent = (Get-AlwaysBlueUserAgent),

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter] $Force,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter] $NoProgress,

        [Parameter(Mandatory = $false, HelpMessage = "Reuse a file already in the folder when its SHA-256 is this, even with -Force (the source's published hash).")]
        [System.String] $SkipIfSha256
    )

    begin {
        if ($PSBoundParameters.ContainsKey("ProxyCredential") -and -not($PSBoundParameters.ContainsKey("Proxy"))) {
            throw [System.ArgumentException]::New("ProxyCredential requires Proxy.")
        }

        # Disable the Invoke-WebRequest progress bar for faster downloads
        if ($PSBoundParameters.ContainsKey("Verbose") -and !($PSBoundParameters.ContainsKey("NoProgress"))) {
            $ProgressPreference = "Continue"
        }
        else {
            $ProgressPreference = "SilentlyContinue"
        }

        # Path variable from parameters set via -Path or -CustomPath
        switch ($PSCmdlet.ParameterSetName) {
            "Path" {
                if ([System.String]::IsNullOrEmpty($Path)) { throw "Cannot bind argument to parameter 'Path' because it is null." }
                $NewPath = $Path
            }
            "CustomPath" {
                if ([System.String]::IsNullOrEmpty($CustomPath)) { throw "Cannot bind argument to parameter 'CustomPath' because it is null." }
                $NewPath = $CustomPath
            }
        }

        #region Test $Path and attempt to create it if it doesn't exist
        if (Test-Path -Path $NewPath -PathType "Container") {
            Write-Verbose -Message "Path exists: $NewPath."
        }
        else {
            Write-Verbose -Message "Path does not exist: $NewPath."
            Write-Verbose -Message "Create: $NewPath."
            $params = @{
                Path        = $NewPath
                ItemType    = "Container"
                ErrorAction = "Stop"
            }
            New-Item @params | Out-Null
        }
        #endregion

        # Enable TLS 1.2
        [System.Net.ServicePointManager]::SecurityProtocol = [System.Net.ServicePointManager]::SecurityProtocol -bor 3072
    }

    process {
        # Loop through each object and download to the target path
        foreach ($Object in $InputObject) {

            #region Validate the URI property and find the output filename
            if ([System.Boolean]($Object.URI)) {
                Write-Verbose -Message "URL: $($Object.URI)."
                if ([System.Boolean]($Object.FileName)) {
                    $OutFile = $Object.FileName
                }
                elseif ([System.Boolean]($Object.URI)) {
                    # The path's last segment, never the query or fragment: winget names Zoom's download
                    # ZoomInstallerFull.msi?archType=x64, and '?' cannot be in a Windows file name. The same
                    # rule as VersionCandidate.EffectiveFilename (C#), so the two sides agree on the path.
                    $OutFile = Get-AlwaysBlueUriFileName -Uri $Object.URI
                }
            }
            else {
                throw [System.Management.Automation.PropertyNotFoundException] "InputObject does not have valid URI property."
            }
            #endregion

            # Expected SHA256 from the input object, if present
            $ExpectedSha256 = $null
            if ($null -ne $Object.PSObject.Properties["Sha256"] -and -not [System.String]::IsNullOrWhiteSpace($Object.Sha256)) {
                $ExpectedSha256 = "$($Object.Sha256)".Trim()
                Write-Verbose -Message "Expected SHA256: $ExpectedSha256."
            }

            # Handle the output path depending on whether -Path or -CustomPath are used
            switch ($PSCmdlet.ParameterSetName) {
                "Path" {
                    # Resolve $Path to build the initial value of $OutPath
                    $OutPath = Resolve-Path -Path $Path -ErrorAction "SilentlyContinue"
                    if ($null -ne $OutPath) {

                        #region Validate the Version property
                        if ([System.Boolean]($Object.Version)) {

                            # Build $OutPath with the "Channel", "Release", "Language", "Architecture" properties
                            $OutPath = New-AlwaysBluePath -InputObject $Object -Path $OutPath
                        }
                        else {
                            throw [System.Management.Automation.PropertyNotFoundException] "InputObject does not have valid Version property."
                        }
                        #endregion
                    }
                    else {
                        throw [System.IO.DirectoryNotFoundException] "Failed validating $OutPath."
                    }
                }
                "CustomPath" {
                    $OutPath = Resolve-Path -Path $CustomPath -ErrorAction "Stop"
                }
            }

            $DownloadFile = $(Join-Path -Path $OutPath -ChildPath $OutFile)
            $Downloaded = $false
            # A file already there whose hash is the published one is the download: nothing is fetched again.
            $Known = if (-not [System.String]::IsNullOrWhiteSpace($SkipIfSha256)) { $SkipIfSha256.Trim() } else { $ExpectedSha256 }
            $Reuse = $false
            if ($null -ne $Known -and (Test-Path -Path $DownloadFile -PathType "Leaf")) {
                $Existing = (Get-FileHash -Path $DownloadFile -Algorithm "SHA256" -ErrorAction "Stop").Hash
                if ($Existing -eq $Known) {
                    $Reuse = $true
                    Write-Information -MessageData "Reusing $($OutFile): its SHA-256 matches, nothing to download" -Tags "AlwaysBlue.Progress"
                }
            }
            if (-not $Reuse -and ($PSBoundParameters.ContainsKey("Force") -or !(Test-Path -Path $DownloadFile -PathType "Leaf"))) {
                #region Download the file: to <name>.part, moved into place once complete
                $PartFile = "$DownloadFile.part"
                $params = @{
                    Uri         = "$($Object.URI)"
                    OutFile     = $PartFile
                    UserAgent   = $UserAgent
                    DisplayName = $OutFile
                }
                if ($PSBoundParameters.ContainsKey("Proxy")) { $params.Proxy = $Proxy }
                if ($PSBoundParameters.ContainsKey("ProxyCredential")) { $params.ProxyCredential = $ProxyCredential }
                foreach ($item in $params.GetEnumerator()) {
                    Write-Verbose -Message "Download parameter: $($item.name): $($item.value)."
                }
                if ($PSCmdlet.ShouldProcess($Object.URI, "Download")) {
                    try {
                        [void](Invoke-AlwaysBlueDownload @params)
                        Move-Item -LiteralPath $PartFile -Destination $DownloadFile -Force -ErrorAction "Stop"
                        $Downloaded = $true
                    }
                    finally {
                        if (Test-Path -LiteralPath $PartFile) { Remove-Item -LiteralPath $PartFile -Force -ErrorAction "SilentlyContinue" }
                    }
                }
                #endregion
            }
            elseif (-not $Reuse) {
                Write-Verbose -Message "File exists: $DownloadFile."
            }
            #region Verify the hash and write the downloaded file path to the pipeline
            if (Test-Path -Path $DownloadFile -PathType "Leaf") {
                if ($Downloaded) {
                    Write-Verbose -Message "Successfully downloaded: $DownloadFile."
                }

                $ActualSha256 = (Get-FileHash -Path $DownloadFile -Algorithm "SHA256" -ErrorAction "Stop").Hash
                Write-Verbose -Message "Computed SHA256: $ActualSha256."

                if ($null -ne $ExpectedSha256 -and ($ActualSha256 -ne $ExpectedSha256)) {
                    if ($Downloaded) {
                        Write-Verbose -Message "Hash mismatch; removing: $DownloadFile."
                        Remove-Item -Path $DownloadFile -Force -ErrorAction "SilentlyContinue"
                        $Msg = "SHA256 mismatch for '$DownloadFile'. Expected: $ExpectedSha256. Actual: $ActualSha256. The file has been deleted."
                    }
                    else {
                        $Msg = "SHA256 mismatch for existing file '$DownloadFile'. Expected: $ExpectedSha256. Actual: $ActualSha256. Use -Force to download again."
                    }
                    throw [System.Security.Cryptography.CryptographicException]::New($Msg)
                }

                $FileInfo = Get-ChildItem -Path $DownloadFile
                $FileInfo | Add-Member -MemberType "NoteProperty" -Name "Sha256" -Value $ActualSha256 -Force
                Write-Output -InputObject $FileInfo
            }
            #endregion
        }
    }

    end {
        Write-Verbose -Message "Complete."
        if ($PSCmdlet.ShouldProcess("Remove variables")) {
            if (Test-Path -Path Variable:params) { Remove-Variable -Name "params" -ErrorAction "SilentlyContinue" }
            Remove-Variable -Name "OutPath", "OutFile", "ExpectedSha256", "ActualSha256" -ErrorAction "SilentlyContinue"
        }
    }
}
