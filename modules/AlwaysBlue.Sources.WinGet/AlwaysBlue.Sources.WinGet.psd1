@{
    RootModule           = 'AlwaysBlue.Sources.WinGet.psm1'
    ModuleVersion        = '0.1.0'
    GUID                 = '4b8e2d6a-91c3-4f57-8e0a-6d2c7b1f3a94'
    Author               = 'AlwaysBlue'
    CompanyName          = 'AlwaysBlue'
    Copyright            = '(c) 2026 AlwaysBlue. All rights reserved.'
    Description          = 'AlwaysBlue source for winget packages: versions and installers read from the winget-pkgs manifests on GitHub, in the same shape as Evergreen output. Needs no winget on the machine.'
    PowerShellVersion    = '5.1'
    CompatiblePSEditions = @('Desktop', 'Core')
    FunctionsToExport    = @(
        'ConvertFrom-AlwaysBlueWinGetYaml',
        'Get-AlwaysBlueWinGetManifestPath',
        'Get-AlwaysBlueWinGetPackageInfo',
        'Get-AlwaysBlueWinGetVersion'
    )
    CmdletsToExport      = @()
    VariablesToExport    = @()
    AliasesToExport      = @()
    PrivateData          = @{
        PSData = @{
            Tags         = @('AlwaysBlue', 'WinGet', 'Intune', 'Packaging')
            ProjectUri   = ''
            ReleaseNotes = 'Get-AlwaysBlueWinGetVersion over the winget-pkgs manifests; Get-AlwaysBlueWinGetPackageInfo for description, homepage, licence and icon.'
        }
    }
}
