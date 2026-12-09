function Get-AlwaysBlueTemplateDefaultDetection {
    <#
        .SYNOPSIS
            A built-in template's default detection mode (template.json DefaultDetection: Msi for appease-msi and psadt-v4), or
            $null when the template names none or cannot be read.
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Template,

        [Parameter(Mandatory = $true)]
        [System.String] $TemplatesPath
    )

    $manifest = Join-Path -Path (Join-Path -Path $TemplatesPath -ChildPath $Template.Trim()) -ChildPath "template.json"
    if (-not (Test-Path -LiteralPath $manifest -PathType Leaf)) { return $null }
    try {
        $m = [System.IO.File]::ReadAllText($manifest, [System.Text.UTF8Encoding]::new($false)) | ConvertFrom-Json -ErrorAction "Stop"
        if ($null -ne $m.PSObject.Properties["DefaultDetection"] -and $m.DefaultDetection) { return [System.String]$m.DefaultDetection }
    }
    catch { Write-AlwaysBlueLog -Message "Prepare: $manifest could not be read ($($_.Exception.Message))" -Level "Warn" }
    return $null
}
