<#
    .SYNOPSIS
        Pester tests for the page-reading helpers (Get-AlwaysBlueWebVersion, Get-AlwaysBlueWebLink) and the
        Content-Disposition file name parser behind Resolve-AlwaysBlueDownloadUri. Offline: the web request is mocked.
#>
[OutputType()]
[Diagnostics.CodeAnalysis.SuppressMessageAttribute("PSUseDeclaredVarsMoreThanAssignments", "", Justification = "This is OK for the test files.")]
param ()

BeforeAll {
    $ModulePath = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($PSScriptRoot, "..", "..", "modules", "AlwaysBlue.Apps"))
    Import-Module -Name ([System.IO.Path]::Combine($ModulePath, "AlwaysBlue.Apps.psd1")) -Force -ErrorAction "Stop"
}

Describe "Get-AlwaysBlueWebVersion" {
    It "Reads the first version from a string" {
        InModuleScope AlwaysBlue.Apps {
            Get-AlwaysBlueWebVersion -String "tool_1.2.3_setup.exe" | Should -Be "1.2.3"
        }
    }

    It "Reads versions from the pipeline" {
        InModuleScope AlwaysBlue.Apps {
            @("a-1.0", "b-2.5.1") | Get-AlwaysBlueWebVersion | Should -Be @("1.0", "2.5.1")
        }
    }

    It "Returns the pattern's first capture group" {
        InModuleScope AlwaysBlue.Apps {
            Get-AlwaysBlueWebVersion -String "Build 42, Version 7.1 (stable)" -Pattern "Version (\d+\.\d+)" | Should -Be "7.1"
        }
    }

    It "Uses the whole match when the pattern has no group" {
        InModuleScope AlwaysBlue.Apps {
            Get-AlwaysBlueWebVersion -String "v3.4.5" -Pattern "\d+\.\d+\.\d+" | Should -Be "3.4.5"
        }
    }

    It "Replaces separators with dots when asked" {
        InModuleScope AlwaysBlue.Apps {
            Get-AlwaysBlueWebVersion -String "tool-1_2_3.exe" -ReplaceWithDot -Pattern "tool\.((?:\d+\.)+\d+)\.exe" | Should -Be "1.2.3"
        }
    }

    It "Returns every distinct version in order with -All" {
        InModuleScope AlwaysBlue.Apps {
            $Text = "<li>1.0.0</li><li>2.1.0</li><li>1.0.0 (again)</li><li>2.2.0</li>"
            @(Get-AlwaysBlueWebVersion -String $Text -All) | Should -Be @("1.0.0", "2.1.0", "2.2.0")
        }
    }

    It "Returns nothing when no version matches" {
        InModuleScope AlwaysBlue.Apps {
            @(Get-AlwaysBlueWebVersion -String "no digits here") | Should -HaveCount 0
            @(Get-AlwaysBlueWebVersion -String "") | Should -HaveCount 0
        }
    }

    It "Reads a page through Invoke-AlwaysBlueWebRequest" {
        InModuleScope AlwaysBlue.Apps {
            Mock Invoke-AlwaysBlueWebRequest { "<html><p>Current release: 6.78.8 (November 2026)</p></html>" }
            Get-AlwaysBlueWebVersion -Uri "https://vendor.example.com/download" -Pattern "Current release: (\d+(?:\.\d+)+)" | Should -Be "6.78.8"
            Should -Invoke Invoke-AlwaysBlueWebRequest -Times 1 -Exactly -ParameterFilter { $Uri -eq "https://vendor.example.com/download" -and $ReturnObject -eq "Content" }
        }
    }

    It "Refuses an address that is not http(s)" {
        InModuleScope AlwaysBlue.Apps {
            { Get-AlwaysBlueWebVersion -Uri "ftp://vendor.example.com/" } | Should -Throw
        }
    }
}

Describe "Get-AlwaysBlueWebLink" {
    BeforeAll {
        $Page = [PSCustomObject] @{
            Links = @(
                [PSCustomObject] @{ href = "/downloads/tool-1.2.3.msi"; innerText = "Download MSI" },
                [PSCustomObject] @{ href = "tool-1.2.3.exe"; innerText = "Download EXE" },
                [PSCustomObject] @{ href = "https://cdn.example.com/tool-1.2.4.msi?x=1&amp;y=2"; innerText = "Mirror" },
                [PSCustomObject] @{ href = "/downloads/tool-1.2.2.msi"; innerText = "Previous MSI" }
            )
        }
    }

    It "Resolves a root-relative link against the page's host" {
        InModuleScope AlwaysBlue.Apps -Parameters @{ Page = $Page } {
            Mock Invoke-AlwaysBlueWebRequest { $Page }
            Get-AlwaysBlueWebLink -Uri "https://vendor.example.com/products/tool/index.html" -Pattern "\.msi$" | Should -Be "https://vendor.example.com/downloads/tool-1.2.3.msi"
            Should -Invoke Invoke-AlwaysBlueWebRequest -Times 1 -Exactly -ParameterFilter { $ReturnObject -eq "All" }
        }
    }

    It "Resolves a relative link against the page's folder" {
        InModuleScope AlwaysBlue.Apps -Parameters @{ Page = $Page } {
            Mock Invoke-AlwaysBlueWebRequest { $Page }
            Get-AlwaysBlueWebLink -Uri "https://vendor.example.com/products/tool/index.html" -Pattern "\.exe$" | Should -Be "https://vendor.example.com/products/tool/tool-1.2.3.exe"
        }
    }

    It "Decodes HTML entities in an absolute link" {
        InModuleScope AlwaysBlue.Apps -Parameters @{ Page = $Page } {
            Mock Invoke-AlwaysBlueWebRequest { $Page }
            Get-AlwaysBlueWebLink -Uri "https://vendor.example.com/" -Pattern "cdn\.example\.com" | Should -Be "https://cdn.example.com/tool-1.2.4.msi?x=1&y=2"
        }
    }

    It "Returns the first match per pattern, and every match with -All" {
        InModuleScope AlwaysBlue.Apps -Parameters @{ Page = $Page } {
            Mock Invoke-AlwaysBlueWebRequest { $Page }
            @(Get-AlwaysBlueWebLink -Uri "https://vendor.example.com/" -Pattern "\.msi") | Should -HaveCount 1
            @(Get-AlwaysBlueWebLink -Uri "https://vendor.example.com/" -Pattern "\.msi" -All) | Should -HaveCount 3
            @(Get-AlwaysBlueWebLink -Uri "https://vendor.example.com/" -Pattern @("\.exe$", "\.msi$")) | Should -Be @("https://vendor.example.com/tool-1.2.3.exe", "https://vendor.example.com/downloads/tool-1.2.3.msi")
        }
    }

    It "Matches and returns other properties of the link" {
        InModuleScope AlwaysBlue.Apps -Parameters @{ Page = $Page } {
            Mock Invoke-AlwaysBlueWebRequest { $Page }
            Get-AlwaysBlueWebLink -Uri "https://vendor.example.com/" -MatchProperty "innerText" -Pattern "^Mirror$" | Should -Be "https://cdn.example.com/tool-1.2.4.msi?x=1&y=2"
            Get-AlwaysBlueWebLink -Uri "https://vendor.example.com/" -Pattern "1\.2\.2" -ReturnProperty "innerText" | Should -Be "Previous MSI"
        }
    }

    It "Resolves against the page's final address after a redirect" {
        InModuleScope AlwaysBlue.Apps {
            Mock Invoke-AlwaysBlueWebRequest {
                [PSCustomObject] @{
                    Links        = @([PSCustomObject] @{ href = "setup.msi" })
                    BaseResponse = [PSCustomObject] @{ ResponseUri = [System.Uri] "https://files.example.com/v2/" }
                }
            }
            Get-AlwaysBlueWebLink -Uri "https://vendor.example.com/latest" -Pattern "\.msi$" | Should -Be "https://files.example.com/v2/setup.msi"
        }
    }

    It "Warns and returns nothing when no link matches" {
        InModuleScope AlwaysBlue.Apps -Parameters @{ Page = $Page } {
            Mock Invoke-AlwaysBlueWebRequest { $Page }
            $Warnings = @()
            @(Get-AlwaysBlueWebLink -Uri "https://vendor.example.com/" -Pattern "\.zip$" -WarningVariable "Warnings" -WarningAction "SilentlyContinue") | Should -HaveCount 0
            @($Warnings) | Should -HaveCount 1
        }
    }
}

Describe "Get-AlwaysBlueContentDispositionFileName" {
    It "Reads a quoted filename" {
        InModuleScope AlwaysBlue.Apps {
            Get-AlwaysBlueContentDispositionFileName -Header 'attachment; filename="Tool Setup.msi"' | Should -Be "Tool Setup.msi"
        }
    }

    It "Reads a bare filename" {
        InModuleScope AlwaysBlue.Apps {
            Get-AlwaysBlueContentDispositionFileName -Header "attachment; filename=tool.msi; size=12" | Should -Be "tool.msi"
        }
    }

    It "Prefers the percent-encoded filename* form" {
        InModuleScope AlwaysBlue.Apps {
            # The expected name is built from the code point: Windows PowerShell reads a BOM-less file as ANSI, so a literal non-ASCII character here would not survive
            Get-AlwaysBlueContentDispositionFileName -Header "attachment; filename=`"fallback.msi`"; filename*=UTF-8''Tool%20Setup%20%C3%A9.msi" | Should -Be "Tool Setup $([System.Char] 0xE9).msi"
        }
    }

    It "Drops any folder part and characters Windows forbids" {
        InModuleScope AlwaysBlue.Apps {
            Get-AlwaysBlueContentDispositionFileName -Header 'attachment; filename="C:\drop\a:b*c.msi"' | Should -Be "a b c.msi"
        }
    }

    It "Returns nothing for an empty header or one without a file name" {
        InModuleScope AlwaysBlue.Apps {
            @(Get-AlwaysBlueContentDispositionFileName -Header $null) | Should -HaveCount 0
            @(Get-AlwaysBlueContentDispositionFileName -Header "inline") | Should -HaveCount 0
        }
    }
}
