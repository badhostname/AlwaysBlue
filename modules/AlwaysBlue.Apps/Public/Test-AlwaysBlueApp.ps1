function Test-AlwaysBlueApp {
    <#
        .SYNOPSIS
            Tests that the URI property of an application object is reachable with a HEAD request.
            Based on Test-EvergreenApp from the Evergreen module (MIT, Aaron Parker).
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $true)]
    [Alias("taba")]
    param (
        [Parameter(
            Mandatory = $true,
            Position = 0,
            ValueFromPipeline,
            HelpMessage = "Pass an application object from Get-AlwaysBlueApp.")]
        [ValidateNotNull()]
        [System.Management.Automation.PSObject] $InputObject,

        [Parameter(Mandatory = $false, Position = 1)]
        [System.String] $Proxy,

        [Parameter(Mandatory = $false, Position = 2)]
        [System.Management.Automation.PSCredential]
        $ProxyCredential = [System.Management.Automation.PSCredential]::Empty,

        [Parameter()]
        [ValidateNotNullOrEmpty()]
        [System.String] $UserAgent = (Get-AlwaysBlueUserAgent),

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter] $NoProgress
    )

    begin {
        if ($PSBoundParameters.ContainsKey("ProxyCredential") -and -not($PSBoundParameters.ContainsKey("Proxy"))) {
            throw [System.ArgumentException]::New("ProxyCredential requires Proxy.")
        }

        # Disable the Invoke-WebRequest progress bar
        if ($PSBoundParameters.ContainsKey("Verbose") -and !($PSBoundParameters.ContainsKey("NoProgress"))) {
            $ProgressPreference = "Continue"
        }
        else {
            $ProgressPreference = "SilentlyContinue"
        }

        # Enable TLS 1.2
        [System.Net.ServicePointManager]::SecurityProtocol = [System.Net.ServicePointManager]::SecurityProtocol -bor 3072
    }

    process {
        # Loop through each object and test the URI
        foreach ($Object in $InputObject) {

            #region Validate the URI property
            if (-not [System.Boolean]($Object.URI)) {
                throw "Object does not have valid URI property."
            }
            #endregion

            $StatusCode = $null
            try {
                $params = @{
                    Uri             = $Object.URI
                    Method          = "HEAD"
                    UseBasicParsing = $true
                    UserAgent       = $UserAgent
                    ErrorAction     = "Stop"
                }
                if ($PSBoundParameters.ContainsKey("Proxy")) {
                    $params.Proxy = $Proxy
                }
                if ($PSBoundParameters.ContainsKey("ProxyCredential")) {
                    $params.ProxyCredential = $ProxyCredential
                }
                if ($PSCmdlet.ShouldProcess($Object.URI, "HEAD request")) {
                    $Response = Invoke-WebRequest @params
                    $StatusCode = [System.Int32]$Response.StatusCode
                }
                $Result = $true
            }
            catch [System.Exception] {
                $Result = $false
                try {
                    if ($null -ne $_.Exception.Response) {
                        $StatusCode = [System.Int32]$_.Exception.Response.StatusCode
                    }
                }
                catch {
                    $StatusCode = $null
                }
                Write-Verbose -Message "HEAD request failed for $($Object.URI): $($_.Exception.Message)"
            }
            $PSObject = [PSCustomObject] @{
                Result     = $Result
                URI        = $Object.URI
                StatusCode = $StatusCode
            }
            Write-Output -InputObject $PSObject
        }
    }

    end {
        if ($PSCmdlet.ShouldProcess("Remove variables")) {
            if (Test-Path -Path Variable:params) { Remove-Variable -Name "params" -ErrorAction "SilentlyContinue" }
            Remove-Variable -Name "Response", "StatusCode" -ErrorAction "SilentlyContinue"
        }
    }
}
