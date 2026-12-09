@{
    RootModule           = 'AlwaysBlue.Pipeline.psm1'
    ModuleVersion        = '0.1.0'
    GUID                 = '0f3c2a71-6b1e-4d7f-9a2c-3e5d8b1f4c60'
    Author               = 'AlwaysBlue'
    CompanyName          = 'AlwaysBlue'
    Copyright            = '(c) 2026 AlwaysBlue. All rights reserved.'
    Description          = 'AlwaysBlue pipeline stages as cmdlets: version policy, candidate selection, download verification, Wrapp bundle upgrade, Prepare steps, and the .intunewin wrap. Everything the orchestrator runs, a technician can run by hand.'
    PowerShellVersion    = '5.1'
    CompatiblePSEditions = @('Desktop', 'Core')

    FunctionsToExport    = @(
        'Compare-AlwaysBlueVersion',
        'ConvertTo-AlwaysBlueVersion',
        'Expand-AlwaysBluePlaceholder',
        'Get-AlwaysBlueGraphToken',
        'Get-AlwaysBluePlaceholderName',
        'Get-AlwaysBluePublishedApp',
        'Invoke-AlwaysBlueDiscoverScript',
        'Invoke-AlwaysBluePrepare',
        'Invoke-AlwaysBluePrepareStep',
        'New-AlwaysBlueBundle',
        'New-AlwaysBlueCatalogEntry',
        'New-AlwaysBluePackage',
        'New-AlwaysBlueTemplateBundle',
        'Publish-AlwaysBluePackage',
        'Publish-AlwaysBlueStoreApp',
        'Read-AlwaysBlueDownloadRecord',
        'Resolve-AlwaysBlueSecret',
        'Set-AlwaysBluePublishMode',
        'Set-AlwaysBlueSecret',
        'Select-AlwaysBlueCandidate',
        'Send-AlwaysBlueNotification',
        'Set-AlwaysBlueBundleEnvironment',
        'Set-AlwaysBlueDetection',
        'Set-AlwaysBlueJsonValue',
        'Set-AlwaysBlueScriptSignature',
        'Test-AlwaysBlueBundle',
        'Test-AlwaysBlueDownload',
        'Test-AlwaysBlueDownloadCheck',
        'Test-AlwaysBlueVersionPolicy',
        'Undo-AlwaysBluePublish',
        'Update-AlwaysBlueBundleVersion',
        'Write-AlwaysBlueDownloadRecord'
    )
    CmdletsToExport      = @()
    VariablesToExport    = @()
    AliasesToExport      = @()

    PrivateData          = @{
        PSData = @{
            Tags         = @('AlwaysBlue', 'Intune', 'ConfigMgr', 'Wrapp', 'Evergreen', 'Packaging')
            ProjectUri   = ''
            ReleaseNotes = 'Initial: the six-stage pipeline as cmdlets.'
        }
    }
}
