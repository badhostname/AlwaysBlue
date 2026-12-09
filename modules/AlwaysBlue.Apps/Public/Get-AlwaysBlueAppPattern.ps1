function Get-AlwaysBlueAppPattern {
    <#
        .SYNOPSIS
            Lists the app function patterns that New-AlwaysBlueApp can generate: a one-line description, the vendored helper
            each one uses, the parameters it requires and the defaults it applies. Use it to build a picker in a GUI.

        .EXAMPLE
            Get-AlwaysBlueAppPattern | Format-Table -Property Pattern, Description, Required

        .EXAMPLE
            (Get-AlwaysBlueAppPattern -Pattern "GitHubRelease").Example
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $false, Position = 0, ValueFromPipeline)]
        [ValidateSet("GitHubRelease", "GitLabRelease", "SourceForge", "StaticUrl", "StaticUrlStamped", "UpdateApi", "FileDrop")]
        [System.String[]] $Pattern
    )

    begin {
        # Every pattern accepts -Name, -Application, -Path and -Force; Required and Optional list the pattern-specific parameters
        $Patterns = @(
            [PSCustomObject] @{
                Pattern               = "GitHubRelease"
                Description           = "Latest release assets from a GitHub repository, read from the GitHub releases API."
                Helper                = "Get-GitHubRepoRelease"
                Required              = @("Name", "Application", "Repository")
                Optional              = @("Source", "MatchFileTypes", "MatchVersion", "Fragile")
                RepositoryHelp        = "GitHub repository as 'owner/name', e.g. 'PowerShell/PowerShell'."
                UriHelp               = ""
                DefaultMatchFileTypes = "\.exe$|\.msi$|\.msp$|\.zip$"
                DefaultMatchVersion   = "(\d+(\.\d+){1,4}).*"
                Example               = 'New-AlwaysBlueApp -Name "PowerShellGitHub" -Pattern "GitHubRelease" -Application "PowerShell" -Repository "PowerShell/PowerShell" -MatchFileTypes "\.msi$"'
            },
            [PSCustomObject] @{
                Pattern               = "GitLabRelease"
                Description           = "Assets of the newest release of a GitLab project, read from the GitLab releases API."
                Helper                = "Get-GitLabRepoRelease"
                Required              = @("Name", "Application", "Repository")
                Optional              = @("Source", "MatchFileTypes", "MatchVersion", "Fragile")
                RepositoryHelp        = "GitLab project path as 'group/project' (sub-groups allowed) or the numeric project ID, e.g. 'gitlab-org/gitlab-runner'."
                UriHelp               = ""
                DefaultMatchFileTypes = "\.exe$|\.msi$|\.msp$|\.zip$"
                DefaultMatchVersion   = "(\d+(\.\d+){1,4}).*"
                Example               = 'New-AlwaysBlueApp -Name "GitLabRunner" -Pattern "GitLabRelease" -Application "GitLab Runner" -Repository "gitlab-org/gitlab-runner" -MatchFileTypes "windows-amd64\.zip$"'
            },
            [PSCustomObject] @{
                Pattern               = "SourceForge"
                Description           = "Files of the best Windows release of a SourceForge project, read from its best_release.json and RSS feed."
                Helper                = "Get-SourceForgeRepoRelease"
                Required              = @("Name", "Application", "Repository")
                Optional              = @("Source", "MatchFileTypes", "MatchVersion", "Fragile")
                RepositoryHelp        = "SourceForge project name as it appears in the URL, e.g. 'keepass' for https://sourceforge.net/projects/keepass/."
                UriHelp               = ""
                DefaultMatchFileTypes = "\.exe$|\.msi$"
                DefaultMatchVersion   = "(\d+(\.\d+){1,4}).*"
                Example               = 'New-AlwaysBlueApp -Name "KeePass" -Pattern "SourceForge" -Application "KeePass Password Safe" -Repository "keepass" -MatchFileTypes "\.msi$"'
            },
            [PSCustomObject] @{
                Pattern               = "StaticUrl"
                Description           = "A vendor's evergreen download link that redirects to the current installer; the version is read from the resolved file name."
                Helper                = "Resolve-SystemNetWebRequest"
                Required              = @("Name", "Application", "Uri")
                Optional              = @("Source", "MatchVersion", "Fragile")
                RepositoryHelp        = ""
                UriHelp               = "The stable download link, e.g. 'https://update.code.visualstudio.com/latest/win32-x64/stable'."
                DefaultMatchFileTypes = ""
                DefaultMatchVersion   = "(\d+(\.\d+){1,4}).*"
                Example               = 'New-AlwaysBlueApp -Name "VSCode" -Pattern "StaticUrl" -Application "Visual Studio Code" -Uri "https://update.code.visualstudio.com/latest/win32-x64/stable"'
            },
            [PSCustomObject] @{
                Pattern               = "StaticUrlStamped"
                Description           = "A fixed vendor download link that names no version: the server's Last-Modified date is the version stamp (policy scheme Date), and the real version is read from inside the download by the policy's own checks (OnMismatch Adopt)."
                Helper                = "Resolve-SystemNetWebRequest"
                Required              = @("Name", "Application", "Uri")
                Optional              = @("Source", "MatchVersion", "Fragile")
                RepositoryHelp        = ""
                UriHelp               = "The fixed download link, e.g. 'https://vendor.example.com/downloads/tool.zip'."
                DefaultMatchFileTypes = ""
                DefaultMatchVersion   = ""
                Example               = 'New-AlwaysBlueApp -Name "VendorTool" -Pattern "StaticUrlStamped" -Application "Vendor Tool" -Uri "https://vendor.example.com/downloads/tool.zip"'
            },
            [PSCustomObject] @{
                Pattern               = "UpdateApi"
                Description           = "A vendor update feed (JSON or XML) that reports the current version; the generated function has a TODO block to map the response."
                Helper                = "Invoke-AlwaysBlueRestMethod"
                Required              = @("Name", "Application", "Uri")
                Optional              = @("Source", "MatchVersion", "Fragile")
                RepositoryHelp        = ""
                UriHelp               = "The update feed URL, e.g. 'https://vendor.example.com/api/latest.json'. Set Get.Download.Uri in the manifest when the feed has no download link."
                DefaultMatchFileTypes = ""
                DefaultMatchVersion   = "(\d+(\.\d+){1,4}).*"
                Example               = 'New-AlwaysBlueApp -Name "VendorApp" -Pattern "UpdateApi" -Application "Vendor App" -Uri "https://vendor.example.com/api/latest.json" -Source "https://vendor.example.com/"'
            },
            [PSCustomObject] @{
                Pattern               = "FileDrop"
                Description           = "Installer files dropped into a local or UNC folder; the version is read from the file's version resource or a version.json beside it."
                Helper                = "Get-ChildItem"
                Required              = @("Name", "Application", "Uri")
                Optional              = @("Source", "MatchFileTypes", "Fragile")
                RepositoryHelp        = ""
                UriHelp               = "The folder to scan (local or UNC, environment variables allowed), e.g. '\\server\drop\MyApp'."
                DefaultMatchFileTypes = "\.msi$|\.exe$"
                DefaultMatchVersion   = ""
                Example               = 'New-AlwaysBlueApp -Name "HRApp" -Pattern "FileDrop" -Application "HR App" -Uri "\\server\drop\HRApp" -MatchFileTypes "\.msi$"'
            }
        )
    }

    process {
        if ($PSBoundParameters.ContainsKey("Pattern")) {
            foreach ($Item in $Pattern) {
                $Patterns | Where-Object { $_.Pattern -eq $Item } | Write-Output
            }
        }
        else {
            Write-Output -InputObject $Patterns
        }
    }
}
