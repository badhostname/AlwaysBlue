<#
    .SYNOPSIS
        Pester tests for the AWSWickr app function: the shape of what it returns, offline (the link resolver is
        mocked), and one live read of Wickr's "latest" links when the vendor answers.
#>
[OutputType()]
[Diagnostics.CodeAnalysis.SuppressMessageAttribute("PSUseDeclaredVarsMoreThanAssignments", "", Justification = "This is OK for the test files.")]
param ()

BeforeAll {
    $ModulePath = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($PSScriptRoot, "..", "..", "modules", "AlwaysBlue.Apps"))
    Import-Module -Name ([System.IO.Path]::Combine($ModulePath, "AlwaysBlue.Apps.psd1")) -Force -ErrorAction "Stop"
}

Describe "Get-AlwaysBlueApp -Name AWSWickr (offline)" {
    It "Is listed with its manifest" {
        $App = Find-AlwaysBlueApp -Name "AWSWickr"
        $App.Name | Should -Be "AWSWickr"
        $App.Fragile | Should -BeFalse
    }

    It "Returns one object per channel with the version from the resolved file name" {
        $Result = InModuleScope AlwaysBlue.Apps {
            Mock Resolve-AlwaysBlueDownloadUri {
                $Edition = "WickrEnterprise-6.74.13 001.msi"
                if ($Uri -match "/pro/") { $Edition = "WickrPro-6.78.8 001.msi" }
                [PSCustomObject] @{
                    Uri           = $Uri
                    ResponseUri   = [System.Uri] "https://s3.amazonaws.com/wickr-desktop-clients/Windows/$($Edition.Split('-')[0])/$([System.Uri]::EscapeDataString($Edition))"
                    Filename      = $Edition
                    ContentLength = [System.Int64] 336281600
                    ContentType   = "binary/octet-stream"
                    LastModified  = [System.DateTime] "2026-11-12"
                    StatusCode    = 200
                    UserAgent     = "test"
                }
            }
            # App functions are dot-sourced by Get-AlwaysBlueApp, inside the module, so the mock is what they call
            Get-AlwaysBlueApp -Name "AWSWickr"
        }
        @($Result).Count | Should -Be 2
        @($Result).Channel | Should -Be @("Enterprise", "Pro")
        $Pro = @($Result | Where-Object { $_.Channel -eq "Pro" })[0]
        $Pro.Version | Should -Be "6.78.8"
        $Pro.Architecture | Should -Be "x64"
        $Pro.Type | Should -Be "msi"
        $Pro.Filename | Should -Be "WickrPro-6.78.8 001.msi"
        $Pro.URI | Should -Be "https://s3.amazonaws.com/wickr-desktop-clients/Windows/WickrPro/WickrPro-6.78.8%20001.msi"
        $Pro.Size | Should -Be 336281600
        $Pro.Date | Should -Be ([System.DateTime] "2026-11-12")
        @($Result | Where-Object { $_.Channel -eq "Enterprise" })[0].Version | Should -Be "6.74.13"
    }

    It "Throws a provider error when the file name carries no version" {
        {
            InModuleScope AlwaysBlue.Apps {
                Mock Resolve-AlwaysBlueDownloadUri {
                    [PSCustomObject] @{ Uri = $Uri; ResponseUri = [System.Uri] "https://s3.amazonaws.com/x/WickrPro.msi"; Filename = "WickrPro.msi"; ContentLength = 1; ContentType = $null; LastModified = $null; StatusCode = 200; UserAgent = "test" }
                }
                Get-AlwaysBlueApp -Name "AWSWickr" -WarningAction "SilentlyContinue"
            }
        } | Should -Throw "*AB2003*"
    }
}

Describe "Get-AlwaysBlueApp -Name AWSWickr (live)" {
    BeforeAll {
        $Result = $null
        $Failure = $null
        try {
            $Result = Get-AlwaysBlueApp -Name "AWSWickr" -WarningAction "SilentlyContinue"
        }
        catch {
            $Failure = $_
        }
        # The vendor's link is slow at times; an unreachable vendor is not a defect in the function
        $Unreachable = ($null -ne $Failure) -and ($Failure.Exception.Message -match "timed out|timeout|could not be resolved|504|503|Unable to connect|name resolution")
    }

    It "Returns the Pro and Enterprise MSIs from S3 with a version" {
        if ($Unreachable) {
            Set-ItResult -Inconclusive -Because "pro-download.wickr.com did not answer: $($Failure.Exception.Message)"
        }
        if ($null -ne $Failure) {
            throw $Failure
        }
        @($Result).Count | Should -Be 2
        foreach ($Item in $Result) {
            $Item.Version | Should -Match "^\d+(\.\d+)+$"
            $Item.Channel | Should -BeIn @("Pro", "Enterprise")
            $Item.URI | Should -Match "^https://s3\.amazonaws\.com/wickr-desktop-clients/Windows/.*\.msi$"
            $Item.Type | Should -Be "msi"
            $Item.Size | Should -BeGreaterThan 1MB
        }
    }

    It "Test-AlwaysBlueApp reports the Pro URI as reachable" {
        if ($Unreachable) {
            Set-ItResult -Inconclusive -Because "pro-download.wickr.com did not answer"
        }
        if ($null -ne $Failure) {
            throw $Failure
        }
        $Test = @($Result | Where-Object { $_.Channel -eq "Pro" })[0] | Test-AlwaysBlueApp
        $Test.Result | Should -BeTrue
        $Test.StatusCode | Should -Be 200
    }
}
