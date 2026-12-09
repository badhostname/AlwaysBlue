#
# Module manifest for module 'AlwaysBlue.Apps'
#

@{

# Script module or binary module file associated with this manifest.
RootModule = 'AlwaysBlue.Apps.psm1'

# Version number of this module.
ModuleVersion = '0.1.0'

# Supported PSEditions
CompatiblePSEditions = @('Desktop', 'Core')

# ID used to uniquely identify this module
GUID = '6268f8fd-c0d1-4d81-b22e-b85b37ecfdf0'

# Author of this module
Author = 'AlwaysBlue'

# Company or vendor of this module
CompanyName = 'AlwaysBlue'

# Copyright statement for this module
Copyright = '(c) AlwaysBlue. Portions derived from Evergreen (c) 2018 Aaron Parker, MIT License. See THIRD-PARTY-NOTICES.txt.'

# Description of the functionality provided by this module
Description = "AlwaysBlue application functions: latest version and download URL for applications outside the Evergreen catalog, in Evergreen's pattern."

# Minimum version of the PowerShell engine required by this module
PowerShellVersion = '5.1'

# Functions to export from this module, for best performance, do not use wildcards and do not delete the entry, use an empty array if there are no functions to export.
FunctionsToExport = @(
    'Export-AlwaysBlueManifest',
    'Find-AlwaysBlueApp',
    'Get-AlwaysBlueApp',
    'Get-AlwaysBlueAppPattern',
    'Get-AlwaysBlueAppsPath',
    'Get-AlwaysBlueAppsVersion',
    'New-AlwaysBlueApp',
    'Save-AlwaysBlueApp',
    'Test-AlwaysBlueApp'
)

# Cmdlets to export from this module, for best performance, do not use wildcards and do not delete the entry, use an empty array if there are no cmdlets to export.
CmdletsToExport = @()

# Variables to export from this module
VariablesToExport = @()

# Aliases to export from this module, for best performance, do not use wildcards and do not delete the entry, use an empty array if there are no aliases to export.
AliasesToExport = @('gaba')

# Private data to pass to the module specified in RootModule/ModuleToProcess. This may also contain a PSData hashtable with additional module metadata used by PowerShell.
PrivateData = @{

    PSData = @{

        # Tags applied to this module. These help with module discovery in online galleries.
        Tags = @('AlwaysBlue', 'Evergreen', 'Automation', 'Windows')

        # ReleaseNotes of this module
        ReleaseNotes = 'Initial release.'

    } # End of PSData hashtable

} # End of PrivateData hashtable

}
