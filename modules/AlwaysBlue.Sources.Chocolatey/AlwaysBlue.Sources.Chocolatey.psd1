@{
    RootModule           = 'AlwaysBlue.Sources.Chocolatey.psm1'
    ModuleVersion        = '0.1.0'
    GUID                 = 'f9a2d3b8-41fa-4a54-9942-e416824acc11'
    Author               = 'AlwaysBlue'
    CompanyName          = 'AlwaysBlue'
    Copyright            = '(c) 2026 AlwaysBlue. All rights reserved.'
    Description          = 'AlwaysBlue source for Chocolatey packages: versions from the community feed, and the vendor download each package installs, read from its install script or verification notes, in the same shape as Evergreen output. Needs no Chocolatey on the machine.'
    PowerShellVersion    = '5.1'
    CompatiblePSEditions = @('Desktop', 'Core')
    FunctionsToExport    = @(
        'ConvertFrom-AlwaysBlueChocolateyScript',
        'ConvertFrom-AlwaysBlueChocolateyVerification',
        'Get-AlwaysBlueChocolateyVersion'
    )
    CmdletsToExport      = @()
    VariablesToExport    = @()
    AliasesToExport      = @()
    PrivateData          = @{
        PSData = @{
            Tags         = @('AlwaysBlue', 'Chocolatey', 'Intune', 'Packaging')
            ProjectUri   = ''
            ReleaseNotes = 'Get-AlwaysBlueChocolateyVersion over the community feed; install scripts and VERIFICATION.txt read without running them.'
        }
    }
}
