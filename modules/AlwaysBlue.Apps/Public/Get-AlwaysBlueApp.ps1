function Get-AlwaysBlueApp {
    <#
        .SYNOPSIS
            Returns the latest version and download URL for an application in the AlwaysBlue catalog.
            Based on Get-EvergreenApp from the Evergreen module (MIT, Aaron Parker).
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $true)]
    [Alias("gaba")]
    param (
        [Parameter(
            Mandatory = $true,
            Position = 0,
            ValueFromPipeline,
            ValueFromPipelineByPropertyName,
            HelpMessage = "Specify an application name. Use Find-AlwaysBlueApp to list supported applications.")]
        [ValidateNotNull()]
        [Alias("ApplicationName")]
        [System.String] $Name,

        [Parameter(
            Mandatory = $false,
            Position = 1,
            HelpMessage = "Specify a hashtable of parameters to pass to the internal application function.")]
        [System.Collections.Hashtable] $AppParams,

        [Parameter(Mandatory = $false, Position = 2)]
        [System.String] $Proxy,

        [Parameter(Mandatory = $false, Position = 3)]
        [System.Management.Automation.PSCredential]
        $ProxyCredential = [System.Management.Automation.PSCredential]::Empty,

        [Parameter()]
        [System.Management.Automation.SwitchParameter] $SkipCertificateCheck
    )

    begin {
        if ($PSBoundParameters.ContainsKey("ProxyCredential") -and -not($PSBoundParameters.ContainsKey("Proxy"))) {
            throw [System.ArgumentException]::New("ProxyCredential requires Proxy.")
        }

        # Force Invoke-AlwaysBlueRestMethod and Invoke-AlwaysBlueWebRequest to ignore certificate errors
        if ($PSBoundParameters.ContainsKey("SkipCertificateCheck")) {
            $script:SkipCertificateCheck = $true
        }
    }

    process {
        if ($PSBoundParameters.ContainsKey("Proxy")) {
            Set-ProxyEnv -Proxy $Proxy
            if ($PSBoundParameters.ContainsKey("ProxyCredential")) {
                Set-ProxyEnv -ProxyCredential $ProxyCredential
            }
        }

        # Build a path to the application function
        # This will build a path like: <AppsPath>\Apps\Get-FileDrop.ps1
        $AppsPath = Get-AlwaysBlueAppsPath
        $FunctionPath = [System.IO.Path]::Combine($AppsPath, "Apps", "Get-$Name.ps1")
        Write-Verbose -Message "Function path: $FunctionPath"

        try {
            #region Test that the function exists and run it to return output
            if (Test-Path -Path $FunctionPath -PathType "Leaf" -ErrorAction "SilentlyContinue") {
                Write-Verbose -Message "Function exists: $FunctionPath."

                # Dot source the function so that we can use it
                # Import function here rather than at module import to reduce IO and memory footprint as the catalog grows
                # This also allows us to add an application manifest and function without having to re-load the module
                Write-Verbose -Message "Dot sourcing: $FunctionPath."
                try {
                    . $FunctionPath
                }
                catch {
                    throw $_
                }

                try {
                    # Run the function to grab the application details; pass the per-app manifest to the app function
                    # Application manifests are located under <AppsPath>/Manifests
                    $params = @{
                        res = (Get-FunctionResource -AppName $Name)
                    }
                    if ($PSBoundParameters.ContainsKey("AppParams")) {
                        Write-Verbose -Message "Adding AppParams."
                        $params += $AppParams
                    }
                    # Run the application function and collect the output
                    Write-Verbose -Message "Calling: Get-$Name."

                    # Sort the output
                    $FilterPath = [System.IO.Path]::Combine($AppsPath, "Filters", "$Name.json")
                    if (Test-Path -Path $FilterPath -PathType "Leaf") {
                        Write-Verbose -Message "Applying output filter from path: $FilterPath"
                        & Get-$Name @params | ForEach-Object {
                            Get-FilteredData -InputObject $_ -FilterPath $FilterPath
                        }
                    }
                    else {
                        & Get-$Name @params
                    }
                }
                catch {
                    $Msg = "Run 'Get-AlwaysBlueApp -Name `"$Name`" -Verbose' to review additional details for troubleshooting."
                    Write-Warning -Message $Msg
                    throw $_
                }
            }
            else {
                Write-Information -MessageData "`nPlease list supported application names with Find-AlwaysBlueApp." -InformationAction "Continue"
                Write-Information -MessageData "Application functions and manifests are read from: $AppsPath." -InformationAction "Continue"
                try {
                    $List = Find-AlwaysBlueApp -Name $Name -ErrorAction "SilentlyContinue" -WarningAction "SilentlyContinue"
                    $AppList = ($List | Select-Object -ExpandProperty "Name") -join "`n"
                }
                catch {
                    $AppList = "No applications match '$Name'"
                }
                Write-Information -MessageData "`n'$Name' not found. AlwaysBlue.Apps supports these similar applications:" -InformationAction "Continue"
                Write-Information -MessageData $AppList -InformationAction "Continue"
                Write-Information -MessageData "" -InformationAction "Continue"
                $Msg = "Failed to retrieve manifest for application: $Name at '$FunctionPath'."
                throw [System.IO.FileNotFoundException]::New($Msg)
            }
            #endregion
        }
        finally {
            if ($PSBoundParameters.ContainsKey("Proxy")) {
                Remove-ProxyEnv
            }
        }
    }

    end {
        # Remove these variables for next run
        Remove-Variable -Name "Output", "function" -ErrorAction "SilentlyContinue"
        if ($PSBoundParameters.ContainsKey("SkipCertificateCheck")) {
            $script:SkipCertificateCheck = $false
        }
    }
}
