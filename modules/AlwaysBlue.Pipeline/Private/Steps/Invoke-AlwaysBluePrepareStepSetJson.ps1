function Invoke-AlwaysBluePrepareStepSetJson {
    <#
        .SYNOPSIS
            Prepare verb SetJson: sets JsonPath in File (default Script\Config.json) to Value; a string Value has its placeholders expanded.
    #>
    [CmdletBinding(SupportsShouldProcess = $false)]
    param ($Step, $Context, $Values, $Label)

    $fileText = Get-AlwaysBlueStepValue -Step $Step -Name "File"
    if ([System.String]::IsNullOrWhiteSpace($fileText)) { $fileText = "Script\Config.json" }
    $file = Resolve-AlwaysBluePreparePath -Path $fileText -Root $Context["Bundle"] -Values $Values
    $jsonPath = Get-AlwaysBlueStepValue -Step $Step -Name "JsonPath"
    $valueProp = $Step.PSObject.Properties["Value"]
    $value = if ($null -ne $valueProp) { $valueProp.Value } else { $null }
    if ($value -is [System.String]) { $value = Expand-AlwaysBluePlaceholder -InputObject $value -Values $Values }
    Set-AlwaysBlueJsonValue -Path $file -JsonPath $jsonPath -Value $value
    Write-AlwaysBlueLog -Message "Prepare ${Label}: $([System.IO.Path]::GetFileName($file)) $jsonPath = $value"
}
