function Get-AlwaysBlueTenantToken {
    <#
        .SYNOPSIS
            A Graph token for one configured tenant whose flow AlwaysBlue runs itself (ClientSecret: the secret reference is
            resolved through the Secrets settings; ManagedIdentity; ClientCert when asked explicitly). Returns what
            Get-AlwaysBlueGraphToken returns; the resolved secret never leaves this call.
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.Object] $Tenant,

        [Parameter(Mandatory = $false)]
        [System.Collections.IDictionary] $Secrets,

        [Parameter(Mandatory = $false)]
        [System.String] $DpapiPath
    )

    $key = [System.String]$Tenant.Key
    $flow = [System.String]$Tenant.AuthFlow
    $params = @{ TenantId = $key; AuthFlow = $flow }
    $clientId = [System.String]$Tenant.ClientId
    if (-not [System.String]::IsNullOrWhiteSpace($clientId)) { $params["ClientId"] = $clientId }

    switch ($flow) {
        "ClientSecret" {
            $reference = [System.String]$Tenant.ClientSecret
            if ([System.String]::IsNullOrWhiteSpace($reference)) {
                $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9001" -Message "tenant $key uses AuthFlow ClientSecret but has no ClientSecret reference: set it to 'secret:<name>' in alwaysblue.json" -Category "InvalidData" -TargetObject $key))
            }
            $resolve = @{ Reference = $reference }
            if ($null -ne $Secrets) {
                if ($Secrets["Provider"]) { $resolve["Provider"] = [System.String]$Secrets["Provider"] }
                if ($Secrets["Vault"]) { $resolve["Vault"] = [System.String]$Secrets["Vault"] }
                if ($Secrets["Path"]) { $resolve["Path"] = [System.String]$Secrets["Path"] }
            }
            if (-not $resolve.ContainsKey("Path") -and -not [System.String]::IsNullOrWhiteSpace($DpapiPath)) { $resolve["Path"] = $DpapiPath }
            $params["ClientSecret"] = Resolve-AlwaysBlueSecret @resolve
        }
        "ClientCert" {
            $thumbprint = [System.String]$Tenant.CertThumbprint
            if (-not [System.String]::IsNullOrWhiteSpace($thumbprint)) { $params["CertThumbprint"] = $thumbprint }
        }
    }
    Get-AlwaysBlueGraphToken @params
}
