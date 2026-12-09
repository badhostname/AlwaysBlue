<#
    .SYNOPSIS
        Pester tests for Get-AlwaysBlueApp using the shipped FileDrop and AlwaysBlueSample app functions.
#>
[OutputType()]
[Diagnostics.CodeAnalysis.SuppressMessageAttribute("PSUseDeclaredVarsMoreThanAssignments", "", Justification = "This is OK for the test files.")]
param ()

BeforeAll {
    $ModulePath = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($PSScriptRoot, "..", "..", "modules", "AlwaysBlue.Apps"))
    Import-Module -Name ([System.IO.Path]::Combine($ModulePath, "AlwaysBlue.Apps.psd1")) -Force -ErrorAction "Stop"
}

Describe "Get-AlwaysBlueApp -Name FileDrop" {
    BeforeAll {
        $DropPath = Join-Path -Path $env:TEMP -ChildPath ("AlwaysBlueApps-FileDrop-" + [System.Guid]::NewGuid().ToString())
        New-Item -Path $DropPath -ItemType "Directory" -Force | Out-Null
        $SourceFile = Join-Path -Path $env:SystemRoot -ChildPath "System32\notepad.exe"
        Copy-Item -Path $SourceFile -Destination $DropPath -Force
        $Expected = Get-Item -Path (Join-Path -Path $DropPath -ChildPath "notepad.exe")
    }

    AfterAll {
        Remove-Item -Path $DropPath -Recurse -Force -ErrorAction "SilentlyContinue"
    }

    Context "With a copied executable" {
        BeforeAll {
            $Result = Get-AlwaysBlueApp -Name "FileDrop" -AppParams @{ Path = $DropPath; Filter = "*.exe" }
        }

        It "Returns exactly one object" {
            @($Result).Count | Should -Be 1
        }

        It "Returns a Version that matches the file's product version" {
            $Result.Version | Should -Not -BeNullOrEmpty
            $Result.Version | Should -Match "^\d+(\.\d+)+$"
            $Expected.VersionInfo.ProductVersion | Should -Match ([RegEx]::Escape($Result.Version))
        }

        It "Returns a file URI pointing at the file" {
            $Result.URI | Should -Match "^file:///"
            ([System.Uri]$Result.URI).LocalPath | Should -Be $Expected.FullName
        }

        It "Returns Sha256, Size, Type, Filename and Date" {
            $Result.Sha256 | Should -Be (Get-FileHash -Path $Expected.FullName -Algorithm "SHA256").Hash
            $Result.Size | Should -Be $Expected.Length
            $Result.Type | Should -Be "exe"
            $Result.Filename | Should -Be "notepad.exe"
            $Result.Date | Should -Not -BeNullOrEmpty
        }

        It "Works through the gaba alias" {
            $Alias = gaba -Name "FileDrop" -AppParams @{ Path = $DropPath; Filter = "*.exe" }
            $Alias.URI | Should -Be $Result.URI
        }
    }

    Context "With a version.json fallback" {
        BeforeAll {
            $JsonPath = Join-Path -Path $env:TEMP -ChildPath ("AlwaysBlueApps-FileDrop-Json-" + [System.Guid]::NewGuid().ToString())
            New-Item -Path $JsonPath -ItemType "Directory" -Force | Out-Null
            # A file with no version resource
            [System.IO.File]::WriteAllBytes((Join-Path -Path $JsonPath -ChildPath "Setup.msi"), [System.Byte[]](1..64))
            Set-Content -Path (Join-Path -Path $JsonPath -ChildPath "version.json") -Value '{ "Version": "1.2.3" }' -Encoding "Ascii"
        }

        AfterAll {
            Remove-Item -Path $JsonPath -Recurse -Force -ErrorAction "SilentlyContinue"
        }

        It "Reads the version from version.json when the file has no version resource" {
            $Result = Get-AlwaysBlueApp -Name "FileDrop" -AppParams @{ Path = $JsonPath }
            $Result.Version | Should -Be "1.2.3"
            $Result.Type | Should -Be "msi"
        }
    }

    Context "Error handling" {
        It "Throws when the folder does not exist" {
            { Get-AlwaysBlueApp -Name "FileDrop" -AppParams @{ Path = (Join-Path -Path $env:TEMP -ChildPath "DoesNotExist-$([System.Guid]::NewGuid())") } -WarningAction "SilentlyContinue" } | Should -Throw
        }

        It "Throws when no path is provided" {
            { Get-AlwaysBlueApp -Name "FileDrop" -WarningAction "SilentlyContinue" } | Should -Throw
        }

        It "Throws for an application that does not exist" {
            { Get-AlwaysBlueApp -Name "DoesNotExist123" -InformationAction "SilentlyContinue" -WarningAction "SilentlyContinue" } | Should -Throw
        }
    }
}

Describe "Get-AlwaysBlueApp -Name AlwaysBlueSample (live GitHub)" {
    BeforeAll {
        $Result = $null
        $Failure = $null
        try {
            $Result = Get-AlwaysBlueApp -Name "AlwaysBlueSample" -WarningAction "SilentlyContinue"
        }
        catch {
            $Failure = $_
        }
        $RateLimited = ($null -ne $Result) -and (@($Result | Where-Object { $_.Version -eq "RateLimited" }).Count -gt 0)
        $RateLimited = $RateLimited -or ($null -ne $Failure -and $Failure.Exception.Message -match "rate limit|403")
    }

    It "Returns Version and URI for the latest PowerShell x64 zip" {
        if ($RateLimited) {
            Set-ItResult -Inconclusive -Because "the GitHub API is rate limited"
        }
        if ($null -ne $Failure) {
            throw $Failure
        }
        @($Result).Count | Should -BeGreaterOrEqual 1
        foreach ($Item in $Result) {
            $Item.Version | Should -Match "^\d+(\.\d+)+$"
            $Item.URI | Should -Match "^https://github\.com/PowerShell/PowerShell/releases/download/.*win-x64\.zip$"
            $Item.Type | Should -Be "zip"
        }
    }

    It "Only returns the x64 zip" {
        if ($RateLimited) {
            Set-ItResult -Inconclusive -Because "the GitHub API is rate limited"
        }
        if ($null -ne $Failure) {
            throw $Failure
        }
        @($Result | Where-Object { $_.URI -notmatch "win-x64\.zip$" }).Count | Should -Be 0
    }

    It "Test-AlwaysBlueApp reports the first URI as reachable" {
        if ($RateLimited) {
            Set-ItResult -Inconclusive -Because "the GitHub API is rate limited"
        }
        if ($null -ne $Failure) {
            throw $Failure
        }
        $Test = @($Result)[0] | Test-AlwaysBlueApp
        $Test.Result | Should -BeTrue
        $Test.URI | Should -Be @($Result)[0].URI
        $Test.StatusCode | Should -Be 200
    }
}
