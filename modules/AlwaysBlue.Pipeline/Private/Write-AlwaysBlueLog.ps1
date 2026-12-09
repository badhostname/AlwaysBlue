function Write-AlwaysBlueLog {
    <#
        .SYNOPSIS
            One line of what a cmdlet did. Info goes to the Information stream (the host shows it as status), Warn to the Warning stream.
    #>
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true, Position = 0)]
        [System.String] $Message,

        [Parameter(Mandatory = $false)]
        [ValidateSet("Info", "Warn")]
        [System.String] $Level = "Info"
    )

    if ($Level -eq "Warn") {
        Write-Warning -Message $Message
    }
    else {
        Write-Information -MessageData $Message -InformationAction "Continue" -Tags "AlwaysBlue"
    }
}
