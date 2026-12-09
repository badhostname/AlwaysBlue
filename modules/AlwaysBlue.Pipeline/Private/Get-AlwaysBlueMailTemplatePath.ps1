function Get-AlwaysBlueMailTemplatePath {
    <#
        .SYNOPSIS
            Finds one mail template file (<Event>.subject.txt, <Event>.html or <Event>.txt): the override folder first, then the module's Templates\Mail. $null when neither has it.
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Event,

        [Parameter(Mandatory = $true)]
        [ValidateSet("subject.txt", "html", "txt")]
        [System.String] $Kind,

        [Parameter(Mandatory = $false)]
        [System.String] $TemplatesPath
    )

    $fileName = "$Event.$Kind"
    $folders = @()
    if (-not [System.String]::IsNullOrWhiteSpace($TemplatesPath)) { $folders += $TemplatesPath }
    $folders += (Join-Path -Path (Join-Path -Path $script:ModuleRoot -ChildPath "Templates") -ChildPath "Mail")
    foreach ($folder in $folders) {
        $candidate = Join-Path -Path $folder -ChildPath $fileName
        if (Test-Path -LiteralPath $candidate -PathType "Leaf") { return $candidate }
    }
    return $null
}
