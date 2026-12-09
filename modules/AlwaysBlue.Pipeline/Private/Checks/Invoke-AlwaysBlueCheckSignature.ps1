function Invoke-AlwaysBlueCheckSignature {
    <#
        .SYNOPSIS
            Check verb Signature: the file (In, inside Archive when given) must carry a valid Authenticode signature, from one
            of SignerSubjects (exact, or a substring after ~) or SignerThumbprints when the check lists any. An archive
            cannot be signed; the installer inside it can. Returns nothing.
    #>
    [CmdletBinding(SupportsShouldProcess = $false)]
    param ($Check, $Context)

    $subjects = @(Get-AlwaysBlueConditionField -Condition $Check -Name "SignerSubjects" | Where-Object { $_ })
    $thumbprints = @(Get-AlwaysBlueConditionField -Condition $Check -Name "SignerThumbprints" | Where-Object { $_ })
    foreach ($file in @(Resolve-AlwaysBlueCheckFile -Check $Check -Context $Context)) {
        $sig = Get-AuthenticodeSignature -LiteralPath $file
        $name = [System.IO.Path]::GetFileName($file)
        if ([System.String]$sig.Status -ne "Valid") { throw "$name is not validly signed: $($sig.Status) ($($sig.StatusMessage))" }
        if ($subjects.Count -eq 0 -and $thumbprints.Count -eq 0) { continue }
        $signer = [System.String]$sig.SignerCertificate.Subject
        $thumb = [System.String]$sig.SignerCertificate.Thumbprint
        $ok = $false
        foreach ($s in $subjects) {
            $s = [System.String]$s
            if ($s.StartsWith("~")) { if ($signer.IndexOf($s.Substring(1), [System.StringComparison]::OrdinalIgnoreCase) -ge 0) { $ok = $true } }
            elseif ([System.String]::Equals($signer, $s, [System.StringComparison]::OrdinalIgnoreCase)) { $ok = $true }
        }
        foreach ($t in $thumbprints) { if ([System.String]::Equals($thumb, [System.String]$t, [System.StringComparison]::OrdinalIgnoreCase)) { $ok = $true } }
        if (-not $ok) { throw "$name is signed by '$signer' ($thumb), not an accepted signer" }
    }
    return $null
}
