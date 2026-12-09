# AlwaysBlue: adapted from the HoC UpdaterCore.ps1 Get-Link function (Nik Brideau, Gordon Martin).
function Get-AlwaysBlueWebLink {
    <#
        .SYNOPSIS
            Reads the links on a web page and returns those whose property (href by default) matches a pattern, as
            absolute addresses: a relative href is resolved against the page's address and HTML entities (&amp;) are
            decoded. One link per pattern, the first on the page, or every matching link with -All. -ReturnProperty
            returns another property of the link element (innerText, outerHTML) instead of the href. For a vendor
            download page with no feed or API; an app function that reads a page is marked Fragile in its manifest.

        .EXAMPLE
            Get-AlwaysBlueWebLink -Uri "https://vendor.example.com/download" -Pattern "\.msi$"
            https://vendor.example.com/files/tool-1.2.3.msi
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true, Position = 0, ValueFromPipeline = $true)]
        [ValidatePattern("^https?://")]
        [System.String] $Uri,

        [Parameter(Mandatory = $true, Position = 1)]
        [ValidateNotNullOrEmpty()]
        [System.String[]] $Pattern,

        [Parameter(Mandatory = $false)]
        [ValidateNotNullOrEmpty()]
        [System.String] $MatchProperty = "href",

        [Parameter(Mandatory = $false)]
        [ValidateNotNullOrEmpty()]
        [System.String] $ReturnProperty = "href",

        [Parameter(Mandatory = $false)]
        [System.Collections.Hashtable] $Headers,

        [Parameter(Mandatory = $false)]
        [System.String] $UserAgent,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter] $All
    )

    process {
        $params = @{
            Uri          = $Uri
            ReturnObject = "All"
        }
        if ($PSBoundParameters.ContainsKey("Headers")) { $params.Headers = $Headers }
        if ($PSBoundParameters.ContainsKey("UserAgent")) { $params.UserAgent = $UserAgent }
        Write-Verbose -Message "$($MyInvocation.MyCommand): reading the links on $Uri."
        $Response = Invoke-AlwaysBlueWebRequest @params
        if ($null -eq $Response) { return }

        # Relative links resolve against the page's final address (after any redirect), as a browser would.
        $Base = [System.Uri] $Uri
        $Final = $null
        if ($null -ne $Response.BaseResponse) {
            if ($null -ne $Response.BaseResponse.PSObject.Properties["ResponseUri"]) { $Final = $Response.BaseResponse.ResponseUri }
            elseif ($null -ne $Response.BaseResponse.PSObject.Properties["RequestMessage"]) { $Final = $Response.BaseResponse.RequestMessage.RequestUri }
        }
        if ($Final -is [System.Uri]) { $Base = $Final }

        $Links = @($Response.Links)
        foreach ($Expression in $Pattern) {
            $Count = 0
            foreach ($Link in $Links) {
                $Subject = [System.String] $Link.$MatchProperty
                if (-not [System.Text.RegularExpressions.Regex]::IsMatch($Subject, $Expression)) { continue }
                $Count++
                $Value = [System.Net.WebUtility]::HtmlDecode([System.String] $Link.$ReturnProperty)
                if ($ReturnProperty -eq "href") {
                    $Absolute = $null
                    if ([System.Uri]::TryCreate($Base, $Value, [ref] $Absolute)) { $Value = $Absolute.AbsoluteUri }
                }
                Write-Output -InputObject $Value
                if (-not $All) { break }
            }
            if ($Count -eq 0) {
                Write-Warning -Message "$($MyInvocation.MyCommand): no link on $Uri matches '$Expression' in $MatchProperty."
            }
        }
    }
}
