function Set-AlwaysBlueScriptSignature {
    <#
        .SYNOPSIS
            Signs a bundle's scripts (Script\*.ps1 and a PSADT bundle's Invoke-AppDeployToolkit.ps1) with a code-signing certificate.

        .DESCRIPTION
            The certificate is looked up by thumbprint in CurrentUser\My, then LocalMachine\My; it must carry a private key and be
            usable for code signing (the Code Signing EKU, or no EKU restriction at all). Missing, or unusable, is AB9005. Each script
            gets an Authenticode signature (SHA256) through Set-AuthenticodeSignature, timestamped when -TimestampServer is given, so
            the signature outlives the certificate. The status of a self-signed or in-house certificate is not "Valid" on a machine
            that does not trust it; a file counts as signed when it carries a signature by this certificate.
            Returns one AlwaysBlue.Result: Signed (relative paths), Failed (Path and Error), Files (Path, Status), Certificate (subject),
            Thumbprint, Store, TimestampServer. Status is Failed (ErrorCode AB9005) when any file could not be signed.

        .EXAMPLE
            Set-AlwaysBlueScriptSignature -Bundle D:\Bundles\7-Zip\25_01 -Thumbprint 0123456789ABCDEF0123456789ABCDEF01234567 -TimestampServer http://timestamp.digicert.com
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Bundle,

        [Parameter(Mandatory = $true)]
        [ValidatePattern("^[0-9A-Fa-f]{40}$")]
        [System.String] $Thumbprint,

        [Parameter(Mandatory = $false)]
        [System.String] $TimestampServer
    )

    function Stop-Signing ([System.String] $Message) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9005" -Message $Message -Category "SecurityError" -TargetObject $Thumbprint))
    }

    $found = Get-AlwaysBlueCodeSigningCertificate -Thumbprint $Thumbprint
    if ($null -eq $found) { Stop-Signing "Code-signing certificate $Thumbprint not found in CurrentUser\My or LocalMachine\My (Signing.CertThumbprint)" }
    $cert = $found.Certificate
    if (-not $cert.HasPrivateKey) { Stop-Signing "Certificate $Thumbprint ($($cert.Subject)) in $($found.Store) has no private key; scripts cannot be signed with it" }
    $eku = $cert.Extensions | Where-Object { $_ -is [System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension] } | Select-Object -First 1
    if ($null -ne $eku -and -not (@($eku.EnhancedKeyUsages | ForEach-Object { $_.Value }) -contains "1.3.6.1.5.5.7.3.3")) {
        Stop-Signing "Certificate $Thumbprint ($($cert.Subject)) is not a code-signing certificate (no Code Signing enhanced key usage)"
    }
    if ($cert.NotAfter -lt [System.DateTime]::Now) { Write-AlwaysBlueLog -Message "Signing: certificate $Thumbprint expired $($cert.NotAfter.ToString('yyyy-MM-dd')); signatures without a timestamp will not verify" -Level "Warn" }

    $scriptDir = Join-Path -Path $Bundle -ChildPath "Script"
    $targets = @()
    if (Test-Path -LiteralPath $scriptDir -PathType "Container") {
        $targets += @(Get-ChildItem -LiteralPath $scriptDir -Filter "*.ps1" -File | Sort-Object -Property "Name" | Select-Object -ExpandProperty "FullName")
    }
    $psadt = Join-Path -Path $Bundle -ChildPath "Invoke-AppDeployToolkit.ps1"
    if (Test-Path -LiteralPath $psadt -PathType "Leaf") { $targets += $psadt }
    if ($targets.Count -eq 0) { Stop-Signing "No script to sign in $Bundle (Script\*.ps1 or Invoke-AppDeployToolkit.ps1)" }

    $signed = [System.Collections.Generic.List[System.String]]::new()
    $failed = [System.Collections.Generic.List[System.Object]]::new()
    $files = [System.Collections.Generic.List[System.Object]]::new()
    foreach ($file in $targets) {
        $relative = Get-AlwaysBlueRelativePath -Root $Bundle -Path $file
        $params = @{ FilePath = $file; Certificate = $cert; HashAlgorithm = "SHA256"; ErrorAction = "Stop" }
        if (-not [System.String]::IsNullOrWhiteSpace($TimestampServer)) { $params["TimestampServer"] = $TimestampServer }
        try {
            $signature = Set-AuthenticodeSignature @params
            $status = [System.String]$signature.Status
            $hasBlock = (Get-Content -LiteralPath $file -Raw) -match "# SIG # Begin signature block"
            $bySigner = $null -ne $signature.SignerCertificate -and [System.String]::Equals($signature.SignerCertificate.Thumbprint, $cert.Thumbprint, [System.StringComparison]::OrdinalIgnoreCase)
            if ($bySigner -and $hasBlock -and @("NotSigned", "HashMismatch", "Incompatible") -notcontains $status) {
                $signed.Add($relative)
                $files.Add([PSCustomObject]@{ Path = $relative; Status = $status })
            }
            else {
                $why = if ($signature.StatusMessage) { [System.String]$signature.StatusMessage } else { $status }
                $failed.Add([PSCustomObject]@{ Path = $relative; Error = $why })
                $files.Add([PSCustomObject]@{ Path = $relative; Status = $status })
            }
        }
        catch {
            $failed.Add([PSCustomObject]@{ Path = $relative; Error = $_.Exception.Message })
            $files.Add([PSCustomObject]@{ Path = $relative; Status = "Error" })
        }
    }

    $detail = "signed $($signed.Count) of $($targets.Count) script(s) with $($cert.Subject) ($($found.Store))$(if ($TimestampServer) { ", timestamped by $TimestampServer" })"
    if ($failed.Count -gt 0) {
        $detail += "; failed: " + (($failed | ForEach-Object { "$($_.Path) ($($_.Error))" }) -join ", ")
        Write-AlwaysBlueLog -Message "Signing: $detail" -Level "Warn"
    }
    else { Write-AlwaysBlueLog -Message "Signing: $detail" }

    New-AlwaysBlueResult -Status $(if ($failed.Count -gt 0) { "Failed" } else { "Succeeded" }) -Detail $detail -ErrorCode $(if ($failed.Count -gt 0) { "AB9005" } else { $null }) -Properties @{
        Signed          = [System.String[]]$signed.ToArray()
        Failed          = [System.Object[]]$failed.ToArray()
        Files           = [System.Object[]]$files.ToArray()
        Certificate     = [System.String]$cert.Subject
        Thumbprint      = [System.String]$cert.Thumbprint
        Store           = [System.String]$found.Store
        TimestampServer = $(if ([System.String]::IsNullOrWhiteSpace($TimestampServer)) { $null } else { $TimestampServer })
    }
}
