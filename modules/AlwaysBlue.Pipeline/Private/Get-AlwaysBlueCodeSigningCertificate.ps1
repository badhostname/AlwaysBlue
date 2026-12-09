function Get-AlwaysBlueCodeSigningCertificate {
    <#
        .SYNOPSIS
            Finds a certificate by thumbprint in CurrentUser\My, then LocalMachine\My. Returns Certificate and Store, or $null when
            no store has it. Works the same in Windows PowerShell and PowerShell 7 (X509Store, not the Cert: drive).
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Thumbprint
    )

    $wanted = ($Thumbprint -replace '[^0-9A-Fa-f]', '').ToUpperInvariant()
    foreach ($location in @("CurrentUser", "LocalMachine")) {
        $store = $null
        try {
            $store = [System.Security.Cryptography.X509Certificates.X509Store]::new("My", [System.Security.Cryptography.X509Certificates.StoreLocation]$location)
            $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadOnly)
            $found = $store.Certificates.Find([System.Security.Cryptography.X509Certificates.X509FindType]::FindByThumbprint, $wanted, $false)
            if ($found.Count -gt 0) {
                return [PSCustomObject]@{ Certificate = $found[0]; Store = "$location\My" }
            }
        }
        catch { Write-Verbose -Message "certificate store ${location}\My: $($_.Exception.Message)" }
        finally { if ($null -ne $store) { $store.Close() } }
    }
    return $null
}
