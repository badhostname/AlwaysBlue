function Invoke-AlwaysBlueTokenRequest {
    <#
        .SYNOPSIS
            One token request (form POST to the Entra token endpoint, or GET to a managed identity endpoint) that turns any
            failure into AB9006 with the endpoint host and Entra's error / error_description. The body (which may hold the client
            secret) is never part of the message.
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Uri,

        [Parameter(Mandatory = $false)]
        [ValidateSet("Get", "Post")]
        [System.String] $Method = "Post",

        [Parameter(Mandatory = $false)]
        [System.Collections.IDictionary] $Body,

        [Parameter(Mandatory = $false)]
        [System.Collections.IDictionary] $Headers,

        [Parameter(Mandatory = $true)]
        [System.String] $TenantId,

        [Parameter(Mandatory = $true)]
        [System.String] $AuthFlow
    )

    $params = @{ Uri = $Uri; Method = $Method; ErrorAction = "Stop"; UseBasicParsing = $true; Verbose = $false }
    if ($null -ne $Body) { $params["Body"] = $Body; $params["ContentType"] = "application/x-www-form-urlencoded" }
    if ($null -ne $Headers) { $params["Headers"] = $Headers }
    try {
        Invoke-RestMethod @params
    }
    catch {
        $detail = $_.Exception.Message
        $bodyText = if ($null -ne $_.ErrorDetails -and $_.ErrorDetails.Message) { [System.String]$_.ErrorDetails.Message } else { "" }
        if (-not [System.String]::IsNullOrWhiteSpace($bodyText)) {
            try {
                $j = $bodyText | ConvertFrom-Json -ErrorAction "Stop"
                if ($null -ne $j.PSObject.Properties["error_description"] -and $j.error_description) { $detail = "$($j.error): $($j.error_description)" }
                elseif ($null -ne $j.PSObject.Properties["error"] -and $j.error) { $detail = [System.String]$j.error }
            }
            catch { $detail = $bodyText }
        }
        $endpointHost = try { ([System.Uri]$Uri).Host } catch { $Uri }
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9006" -Message "token request for tenant $TenantId ($AuthFlow) to $endpointHost failed: $detail" -Category "AuthenticationError" -TargetObject $TenantId))
    }
}
