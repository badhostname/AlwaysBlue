<#
    .SYNOPSIS
        Main Pester tests for the AlwaysBlue.Apps module: structure, manifest and exports.
#>
[OutputType()]
[Diagnostics.CodeAnalysis.SuppressMessageAttribute("PSUseDeclaredVarsMoreThanAssignments", "", Justification = "This is OK for the test files.")]
param ()

BeforeDiscovery {
    $ModulePath = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($PSScriptRoot, "..", "..", "modules", "AlwaysBlue.Apps"))
    $ManifestPath = [System.IO.Path]::Combine($ModulePath, "AlwaysBlue.Apps.psd1")

    # Function files: Public, Private, Shared and Apps. TestCases are splatted to the script so we need hashtables
    $FunctionFolders = @("Public", "Private", "Shared", "Apps") | ForEach-Object { [System.IO.Path]::Combine($ModulePath, $_) }
    $Scripts = Get-ChildItem -Path $FunctionFolders -Filter "*.ps1" -File
    $TestCase = $Scripts | ForEach-Object { @{ file = $_ } }

    # All PowerShell files in the module excluding the analyzer rules folder
    $AllScripts = Get-ChildItem -Path $ModulePath -Recurse -Include "*.ps1", "*.psm1", "*.psd1" -File | Where-Object { $_.FullName -notlike "*\.rules\*" }
    $AllTestCase = $AllScripts | ForEach-Object { @{ file = $_ } }

    # Exported functions from the manifest
    $ManifestData = Import-PowerShellDataFile -Path $ManifestPath
    $ExportCase = $ManifestData.FunctionsToExport | ForEach-Object { @{ function = $_ } }
}

BeforeAll {
    $ModulePath = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($PSScriptRoot, "..", "..", "modules", "AlwaysBlue.Apps"))
    $ManifestPath = [System.IO.Path]::Combine($ModulePath, "AlwaysBlue.Apps.psd1")
}

Describe "General project validation" {
    It "Script <file.Name> should exist" -TestCases $AllTestCase {
        param ($file)
        $file.FullName | Should -Exist
    }

    It "Script <file.Name> should be valid PowerShell" -TestCases $AllTestCase {
        param ($file)
        $contents = Get-Content -Path $file.FullName -Raw -ErrorAction "Stop"
        $errors = $null
        $null = [System.Management.Automation.PSParser]::Tokenize($contents, [ref]$errors)
        $errors.Count | Should -Be 0
    }

    It "Script <file.Name> should use LF line endings and no BOM" -TestCases $AllTestCase {
        param ($file)
        $bytes = [System.IO.File]::ReadAllBytes($file.FullName)
        $text = [System.Text.Encoding]::UTF8.GetString($bytes)
        $text | Should -Not -Match "`r`n"
        if ($bytes.Length -ge 3) {
            ($bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) | Should -BeFalse
        }
    }
}

Describe "Module function validation" {
    It "Script <file.Name> should only contain one function" -TestCases $TestCase {
        param ($file)
        $contents = Get-Content -Path $file.FullName -Raw -ErrorAction "Stop"
        $describes = [System.Management.Automation.Language.Parser]::ParseInput($contents, [ref]$null, [ref]$null)
        $test = $describes.FindAll( { $args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true)
        $test.Count | Should -Be 1
    }

    It "Script <file.Name> should match function name" -TestCases $TestCase {
        param ($file)
        $contents = Get-Content -Path $file.FullName -Raw -ErrorAction "Stop"
        $describes = [System.Management.Automation.Language.Parser]::ParseInput($contents, [ref]$null, [ref]$null)
        $test = $describes.FindAll( { $args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true)
        $test[0].Name | Should -Be $file.BaseName
    }

    It "Script <file.Name> should not call Evergreen-named helpers" -TestCases $TestCase {
        param ($file)
        $contents = Get-Content -Path $file.FullName -Raw -ErrorAction "Stop"
        $errors = $null
        # Ignore comments (the vendored header names the original Evergreen file); check code tokens only
        $Tokens = [System.Management.Automation.PSParser]::Tokenize($contents, [ref]$errors) | Where-Object { $_.Type -ne "Comment" }
        $Code = ($Tokens | ForEach-Object { $_.Content }) -join " "
        $Code | Should -Not -Match "(Invoke|Get|New)-Evergreen"
    }
}

Describe "Module metadata validation" {
    It "Module manifest should be valid" {
        { Test-ModuleManifest -Path $ManifestPath -ErrorAction "Stop" } | Should -Not -Throw
    }

    It "Import module should be OK" {
        { Import-Module -Name $ManifestPath -Force -ErrorAction "Stop" } | Should -Not -Throw
    }

    It "Module version should be 0.1.0" {
        (Test-ModuleManifest -Path $ManifestPath).Version | Should -Be ([System.Version]"0.1.0")
    }

    Context "Exported functions" {
        BeforeAll {
            Import-Module -Name $ManifestPath -Force -ErrorAction "Stop"
        }

        It "Exported function <function> should exist" -TestCases $ExportCase {
            param ($function)
            Get-Command -Name $function -Module "AlwaysBlue.Apps" -ErrorAction "SilentlyContinue" | Should -Not -BeNullOrEmpty
        }

        It "Alias gaba should resolve to Get-AlwaysBlueApp" {
            (Get-Alias -Name "gaba" -ErrorAction "Stop").Definition | Should -Be "Get-AlwaysBlueApp"
        }

        It "Every manifest should have a matching app function" {
            $AppsPath = Get-AlwaysBlueAppsPath
            foreach ($Manifest in (Get-ChildItem -Path (Join-Path -Path $AppsPath -ChildPath "Manifests") -Filter "*.json")) {
                Join-Path -Path $AppsPath -ChildPath "Apps\Get-$($Manifest.BaseName).ps1" | Should -Exist
            }
        }
    }
}
