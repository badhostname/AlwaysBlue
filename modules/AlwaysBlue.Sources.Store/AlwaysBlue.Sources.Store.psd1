@{
    RootModule           = 'AlwaysBlue.Sources.Store.psm1'
    ModuleVersion        = '0.1.0'
    GUID                 = 'ad464b31-edce-41dd-a8aa-31b8db59bf86'
    Author               = 'AlwaysBlue'
    CompanyName          = 'AlwaysBlue'
    Copyright            = '(c) 2026 AlwaysBlue. All rights reserved.'
    Description          = 'AlwaysBlue source for Microsoft Store apps: name, publisher, description, icon, install scope and version from the Store catalog (StoreEdge), in the same shape as Evergreen output. Nothing is downloaded: Intune installs Store apps itself.'
    PowerShellVersion    = '5.1'
    CompatiblePSEditions = @('Desktop', 'Core')
    FunctionsToExport    = @(
        'Get-AlwaysBlueStoreApp'
    )
    CmdletsToExport      = @()
    VariablesToExport    = @()
    AliasesToExport      = @()
    PrivateData          = @{
        PSData = @{
            Tags         = @('AlwaysBlue', 'MicrosoftStore', 'Intune')
            ProjectUri   = ''
            ReleaseNotes = 'Get-AlwaysBlueStoreApp over StoreEdge (packageManifests and products).'
        }
    }
}
