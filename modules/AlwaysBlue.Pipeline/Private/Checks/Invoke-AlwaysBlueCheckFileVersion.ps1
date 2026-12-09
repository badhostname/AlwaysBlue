function Invoke-AlwaysBlueCheckFileVersion {
    <#
        .SYNOPSIS
            Check verb FileVersion: a file's version (In, inside Archive when given): Property FileVersion (default) or
            ProductVersion from the version resource, or any MSI Property table value (ProductVersion, ProductCode...)
            for an .msi. Returns the value.
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param ($Check, $Context)

    $file = @(Resolve-AlwaysBlueCheckFile -Check $Check -Context $Context)[0]
    $property = Get-AlwaysBlueStepValue -Step $Check -Name "Property"
    if ([System.String]::IsNullOrWhiteSpace($property)) { $property = "FileVersion" }
    $name = [System.IO.Path]::GetFileName($file)
    if ([System.IO.Path]::GetExtension($file).ToLowerInvariant() -eq ".msi") {
        $values = Get-AlwaysBlueMsiProperty -Path $file -Name $property
        $value = [System.String]$values[$property]
        if ([System.String]::IsNullOrWhiteSpace($value)) { throw "$name has no MSI property $property" }
        return $value.Trim()
    }
    $info = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($file)
    switch ($property) {
        "ProductVersion" { $value = $info.ProductVersion }
        "FileVersion" { $value = $info.FileVersion }
        default { throw "Property '$property' is FileVersion or ProductVersion for a file with a version resource, or an MSI property name for an .msi" }
    }
    if ([System.String]::IsNullOrWhiteSpace($value)) { throw "$name carries no $property" }
    return ([System.String]$value).Trim()
}
