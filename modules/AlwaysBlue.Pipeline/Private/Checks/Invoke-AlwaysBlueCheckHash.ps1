function Invoke-AlwaysBlueCheckHash {
    <#
        .SYNOPSIS
            Check verb Hash: the file (In, inside Archive when given) must have the SHA-256 in Value, a hash the policy
            keeps for an archive's inner installer. Passes silently or throws. Returns nothing.
    #>
    [CmdletBinding(SupportsShouldProcess = $false)]
    param ($Check, $Context)

    $file = @(Resolve-AlwaysBlueCheckFile -Check $Check -Context $Context)[0]
    $expected = Get-AlwaysBlueStepValue -Step $Check -Name "Value"
    if ([System.String]::IsNullOrWhiteSpace($expected)) { throw "a Hash check needs Value: the SHA-256 the file must have" }
    $sha = (Get-FileHash -LiteralPath $file -Algorithm "SHA256").Hash
    if (-not [System.String]::Equals($sha, $expected.Trim(), [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "SHA256 of $([System.IO.Path]::GetFileName($file)) is $($sha.ToLowerInvariant()), not the policy's $($expected.Trim().ToLowerInvariant())"
    }
    return $null
}
