<#
    .SYNOPSIS
        Pester tests for Find-AlwaysBlueApp and Export-AlwaysBlueManifest.
#>
[OutputType()]
[Diagnostics.CodeAnalysis.SuppressMessageAttribute("PSUseDeclaredVarsMoreThanAssignments", "", Justification = "This is OK for the test files.")]
param ()

BeforeAll {
    $ModulePath = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($PSScriptRoot, "..", "..", "modules", "AlwaysBlue.Apps"))
    Import-Module -Name ([System.IO.Path]::Combine($ModulePath, "AlwaysBlue.Apps.psd1")) -Force -ErrorAction "Stop"
}

Describe "Find-AlwaysBlueApp" {
    Context "List all applications" {
        BeforeAll {
            $Apps = Find-AlwaysBlueApp
        }

        It "Returns at least the two shipped applications" {
            @($Apps).Count | Should -BeGreaterOrEqual 2
        }

        It "Returns objects with Name, Application, Link and Fragile properties" {
            foreach ($App in $Apps) {
                $App.PSObject.Properties.Name | Should -Contain "Name"
                $App.PSObject.Properties.Name | Should -Contain "Application"
                $App.PSObject.Properties.Name | Should -Contain "Link"
                $App.PSObject.Properties.Name | Should -Contain "Fragile"
                $App.Fragile | Should -BeOfType [System.Boolean]
            }
        }

        It "Includes FileDrop and AlwaysBlueSample" {
            $Apps.Name | Should -Contain "FileDrop"
            $Apps.Name | Should -Contain "AlwaysBlueSample"
        }

        It "Shipped applications are not fragile" {
            ($Apps | Where-Object { $_.Name -eq "FileDrop" }).Fragile | Should -BeFalse
            ($Apps | Where-Object { $_.Name -eq "AlwaysBlueSample" }).Fragile | Should -BeFalse
        }
    }

    Context "Filter with -Name" {
        It "Filters by regular expression" {
            $Result = Find-AlwaysBlueApp -Name "^File"
            @($Result).Count | Should -Be 1
            $Result.Name | Should -Be "FileDrop"
        }

        It "Throws for an application that does not exist" {
            { Find-AlwaysBlueApp -Name "DoesNotExist123" -WarningAction "SilentlyContinue" } | Should -Throw
        }
    }
}

Describe "Export-AlwaysBlueManifest" {
    It "Returns the manifest for FileDrop" {
        $Manifest = Export-AlwaysBlueManifest -Name "FileDrop"
        $Manifest.Name | Should -Be "File drop (local or UNC folder)"
        $Manifest.Get.Filter | Should -Be "*.msi"
        $Manifest.Fragile | Should -BeFalse
    }

    It "Throws for an application that does not exist" {
        { Export-AlwaysBlueManifest -Name "DoesNotExist123" -InformationAction "SilentlyContinue" } | Should -Throw
    }
}

Describe "Get-AlwaysBlueAppsPath" {
    It "Defaults to the module folder" {
        $Previous = $env:ALWAYSBLUE_APPS_PATH
        try {
            Remove-Item -Path "Env:ALWAYSBLUE_APPS_PATH" -ErrorAction "SilentlyContinue"
            Get-AlwaysBlueAppsPath | Should -Be $ModulePath
        }
        finally {
            if ($null -ne $Previous) { $env:ALWAYSBLUE_APPS_PATH = $Previous }
        }
    }

    It "Uses ALWAYSBLUE_APPS_PATH when it points to a valid folder" {
        $Previous = $env:ALWAYSBLUE_APPS_PATH
        try {
            $env:ALWAYSBLUE_APPS_PATH = $env:TEMP
            Get-AlwaysBlueAppsPath | Should -Be (Resolve-Path -Path $env:TEMP).Path
        }
        finally {
            if ($null -ne $Previous) { $env:ALWAYSBLUE_APPS_PATH = $Previous } else { Remove-Item -Path "Env:ALWAYSBLUE_APPS_PATH" -ErrorAction "SilentlyContinue" }
        }
    }
}

Describe "Get-AlwaysBlueAppsVersion" {
    It "Returns the module version and manifest count" {
        $Result = Get-AlwaysBlueAppsVersion
        $Result.ModuleVersion | Should -Be ([System.Version]"0.1.0")
        $Result.Manifests | Should -BeGreaterOrEqual 2
    }
}
