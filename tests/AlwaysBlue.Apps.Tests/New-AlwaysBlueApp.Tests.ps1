<#
    .SYNOPSIS
        Pester tests for New-AlwaysBlueApp and Get-AlwaysBlueAppPattern: every pattern is generated into a temporary apps path.
#>
[OutputType()]
[Diagnostics.CodeAnalysis.SuppressMessageAttribute("PSUseDeclaredVarsMoreThanAssignments", "", Justification = "This is OK for the test files.")]
param ()

BeforeDiscovery {
    # The temporary apps path is derived from the process ID so that discovery and run agree on it
    $TestRoot = Join-Path -Path $env:TEMP -ChildPath "AlwaysBlueApps-New-$PID"
    $DropPath = Join-Path -Path $TestRoot -ChildPath "drop"
    $PatternCases = @(
        @{ Pattern = "GitHubRelease"; Name = "PowerShellGitHub"; Params = @{ Application = "PowerShell"; Repository = "PowerShell/PowerShell"; MatchFileTypes = "win-x64\.zip$" } }
        @{ Pattern = "GitLabRelease"; Name = "TestGitLabRunner"; Params = @{ Application = "GitLab Runner"; Repository = "gitlab-org/gitlab-runner"; MatchFileTypes = "windows-amd64\.zip$" } }
        @{ Pattern = "SourceForge"; Name = "TestKeePass"; Params = @{ Application = "KeePass Password Safe"; Repository = "keepass"; MatchFileTypes = "\.msi$" } }
        @{ Pattern = "StaticUrl"; Name = "TestVSCode"; Params = @{ Application = "Visual Studio Code"; Uri = "https://update.code.visualstudio.com/latest/win32-x64/stable" } }
        @{ Pattern = "StaticUrlStamped"; Name = "TestStamped"; Params = @{ Application = "Vendor Tool"; Uri = "https://vendor.example.com/downloads/tool.zip" } }
        @{ Pattern = "UpdateApi"; Name = "TestUpdateApi"; Params = @{ Application = "Vendor App"; Uri = "https://vendor.example.com/api/latest.json"; Source = "https://vendor.example.com/"; Fragile = $true } }
        @{ Pattern = "FileDrop"; Name = "TestFileDrop"; Params = @{ Application = "Notepad drop"; Uri = $DropPath; MatchFileTypes = "\.exe$" } }
    )
}

BeforeAll {
    $ModulePath = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($PSScriptRoot, "..", "..", "modules", "AlwaysBlue.Apps"))
    Import-Module -Name ([System.IO.Path]::Combine($ModulePath, "AlwaysBlue.Apps.psd1")) -Force -ErrorAction "Stop"

    # Temporary apps path with the module's Apps and Manifests structure, and a file drop folder with a copy of notepad.exe
    $TestRoot = Join-Path -Path $env:TEMP -ChildPath "AlwaysBlueApps-New-$PID"
    $DropPath = Join-Path -Path $TestRoot -ChildPath "drop"
    Remove-Item -Path $TestRoot -Recurse -Force -ErrorAction "SilentlyContinue"
    foreach ($Folder in @("Apps", "Manifests", "drop")) {
        New-Item -Path (Join-Path -Path $TestRoot -ChildPath $Folder) -ItemType "Directory" -Force | Out-Null
    }
    Copy-Item -Path (Join-Path -Path $env:SystemRoot -ChildPath "System32\notepad.exe") -Destination $DropPath -Force
    $PreviousAppsPath = $env:ALWAYSBLUE_APPS_PATH
    $env:ALWAYSBLUE_APPS_PATH = $TestRoot

    # PSScriptAnalyzer with the module's settings (relative CustomRulePath, so run from the module root)
    $AnalyzerSettings = [System.IO.Path]::Combine($ModulePath, ".rules", "PSScriptAnalyzerSettings.psd1")
    $AnalyzerAvailable = $null -ne (Get-Module -Name "PSScriptAnalyzer" -ListAvailable | Select-Object -First 1)
}

AfterAll {
    if ($null -ne $PreviousAppsPath) { $env:ALWAYSBLUE_APPS_PATH = $PreviousAppsPath } else { Remove-Item -Path "Env:ALWAYSBLUE_APPS_PATH" -ErrorAction "SilentlyContinue" }
    Remove-Item -Path $TestRoot -Recurse -Force -ErrorAction "SilentlyContinue"
}

Describe "Get-AlwaysBlueAppPattern" {
    BeforeAll {
        $Patterns = Get-AlwaysBlueAppPattern
    }

    It "Lists the seven patterns" {
        @($Patterns).Count | Should -Be 7
        $Patterns.Pattern | Should -Be @("GitHubRelease", "GitLabRelease", "SourceForge", "StaticUrl", "StaticUrlStamped", "UpdateApi", "FileDrop")
    }

    It "Describes every pattern and the parameters it needs" {
        foreach ($Item in $Patterns) {
            $Item.Description | Should -Not -BeNullOrEmpty
            $Item.Helper | Should -Not -BeNullOrEmpty
            $Item.Example | Should -Match "^New-AlwaysBlueApp "
            @($Item.Required) | Should -Contain "Name"
            @($Item.Required) | Should -Contain "Application"
            (@($Item.Required) -contains "Repository") -or (@($Item.Required) -contains "Uri") | Should -BeTrue
        }
    }

    It "Filters with -Pattern" {
        $Result = Get-AlwaysBlueAppPattern -Pattern "FileDrop"
        @($Result).Count | Should -Be 1
        $Result.Required | Should -Contain "Uri"
    }

    It "Ships both template files for every pattern (LF, no BOM)" {
        foreach ($Item in $Patterns) {
            foreach ($Extension in @("ps1", "json")) {
                $Template = [System.IO.Path]::Combine($ModulePath, "Templates", "$($Item.Pattern).$Extension.template")
                $Template | Should -Exist
                $Bytes = [System.IO.File]::ReadAllBytes($Template)
                [System.Text.Encoding]::UTF8.GetString($Bytes) | Should -Not -Match "`r`n"
                ($Bytes[0] -eq 0xEF -and $Bytes[1] -eq 0xBB -and $Bytes[2] -eq 0xBF) | Should -BeFalse
            }
        }
    }
}

Describe "New-AlwaysBlueApp generates the <Pattern> pattern" -ForEach $PatternCases {
    BeforeAll {
        $Result = New-AlwaysBlueApp -Name $Name -Pattern $Pattern @Params -WarningAction "SilentlyContinue"
        $FunctionPath = Join-Path -Path $TestRoot -ChildPath "Apps\Get-$Name.ps1"
        $ManifestPath = Join-Path -Path $TestRoot -ChildPath "Manifests\$Name.json"
    }

    It "Returns Name, FunctionPath, ManifestPath and Pattern" {
        $Result.Name | Should -Be $Name
        $Result.Pattern | Should -Be $Pattern
        $Result.FunctionPath | Should -Be $FunctionPath
        $Result.ManifestPath | Should -Be $ManifestPath
    }

    It "Writes both files with LF line endings and no BOM" {
        foreach ($File in @($FunctionPath, $ManifestPath)) {
            $File | Should -Exist
            $Bytes = [System.IO.File]::ReadAllBytes($File)
            $Text = [System.Text.Encoding]::UTF8.GetString($Bytes)
            $Text | Should -Not -Match "`r`n"
            $Text | Should -Not -Match "\{\{[A-Za-z]+\}\}"
            ($Bytes[0] -eq 0xEF -and $Bytes[1] -eq 0xBB -and $Bytes[2] -eq 0xBF) | Should -BeFalse
        }
    }

    It "Generates a function that parses and is named Get-$Name" {
        $Tokens = $null
        $Errors = $null
        $Ast = [System.Management.Automation.Language.Parser]::ParseFile($FunctionPath, [ref]$Tokens, [ref]$Errors)
        @($Errors).Count | Should -Be 0
        $Functions = @($Ast.FindAll({ $args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true))
        $Functions.Count | Should -Be 1
        $Functions[0].Name | Should -Be "Get-$Name"
        $Functions[0].Body.ParamBlock.Parameters[0].Name.VariablePath.UserPath | Should -Be "res"
    }

    It "Generates a manifest with Name, Source, Get, Install and Fragile" {
        $Manifest = Get-Content -Path $ManifestPath -Raw | ConvertFrom-Json
        $Manifest.Name | Should -Be $Params.Application
        $Manifest.Source | Should -Not -BeNullOrEmpty
        $Manifest.Get | Should -Not -BeNullOrEmpty
        $Manifest.Install.Setup | Should -Be ""
        $Manifest.Install.Physical.Arguments | Should -Be ""
        $Manifest.Install.Virtual.Arguments | Should -Be ""
        $Manifest.Fragile | Should -Be ([System.Boolean]($Params.ContainsKey("Fragile") -and $Params.Fragile))
        if ($Params.ContainsKey("Source")) { $Manifest.Source | Should -Be $Params.Source }
    }

    It "Is listed by Find-AlwaysBlueApp" {
        $Found = Find-AlwaysBlueApp -Name "^$Name\.json$"
        @($Found).Count | Should -Be 1
        $Found.Name | Should -Be $Name
        $Found.Application | Should -Be $Params.Application
    }

    It "Is exported by Export-AlwaysBlueManifest" {
        (Export-AlwaysBlueManifest -Name $Name).Name | Should -Be $Params.Application
    }

    It "Passes PSScriptAnalyzer with the module's rules" {
        if (-not $AnalyzerAvailable) {
            Set-ItResult -Skipped -Because "PSScriptAnalyzer is not installed"
        }
        Push-Location -Path $ModulePath
        try {
            $Findings = @(Invoke-ScriptAnalyzer -Path $FunctionPath -Settings $AnalyzerSettings -Severity "Error", "Warning" -ErrorAction "Stop")
        }
        finally {
            Pop-Location
        }
        ($Findings | ForEach-Object { "$($_.RuleName) line $($_.Line): $($_.Message)" }) -join "; " | Should -BeNullOrEmpty
    }
}

Describe "Generated GitHubRelease function (live GitHub)" {
    BeforeAll {
        $Result = $null
        $Failure = $null
        try {
            $Result = Get-AlwaysBlueApp -Name "PowerShellGitHub" -WarningAction "SilentlyContinue"
        }
        catch {
            $Failure = $_
        }
        $RateLimited = ($null -ne $Result) -and (@($Result | Where-Object { $_.Version -eq "RateLimited" }).Count -gt 0)
        $RateLimited = $RateLimited -or ($null -ne $Failure -and $Failure.Exception.Message -match "rate limit|403")
    }

    It "Get-AlwaysBlueApp -Name PowerShellGitHub returns the x64 zip with Version and URI" {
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
        }
    }

    It "Manifest points at the PowerShell/PowerShell releases API" {
        $Manifest = Export-AlwaysBlueManifest -Name "PowerShellGitHub"
        $Manifest.Get.Uri | Should -Be "https://api.github.com/repos/PowerShell/PowerShell/releases/latest"
        $Manifest.Get.MatchFileTypes | Should -Be "win-x64\.zip$"
        $Manifest.Get.MatchVersion | Should -Be "(\d+(\.\d+){1,4}).*"
        $Manifest.Source | Should -Be "https://github.com/PowerShell/PowerShell"
    }
}

Describe "Generated FileDrop function" {
    It "Get-AlwaysBlueApp -Name TestFileDrop returns the copied notepad.exe with a Version" {
        $Result = Get-AlwaysBlueApp -Name "TestFileDrop"
        @($Result).Count | Should -Be 1
        $Result.Version | Should -Match "^\d+(\.\d+)+$"
        $Result.Filename | Should -Be "notepad.exe"
        ([System.Uri]$Result.URI).LocalPath | Should -Be (Join-Path -Path $DropPath -ChildPath "notepad.exe")
        $Result.Sha256 | Should -Be (Get-FileHash -Path (Join-Path -Path $DropPath -ChildPath "notepad.exe") -Algorithm "SHA256").Hash
    }

    It "Reads the folder from the manifest's Get.Path and honours -AppParams Path" {
        (Export-AlwaysBlueManifest -Name "TestFileDrop").Get.Path | Should -Be $DropPath
        { Get-AlwaysBlueApp -Name "TestFileDrop" -AppParams @{ Path = (Join-Path -Path $TestRoot -ChildPath "missing") } -WarningAction "SilentlyContinue" } | Should -Throw
    }
}

Describe "Generated manifests carry the pattern-specific Get keys" {
    It "GitLabRelease URL-encodes the project path" {
        (Export-AlwaysBlueManifest -Name "TestGitLabRunner").Get.Uri | Should -Be "https://gitlab.com/api/v4/projects/gitlab-org%2Fgitlab-runner/releases"
    }

    It "SourceForge carries Update.Uri and Download.Feed" {
        $Manifest = Export-AlwaysBlueManifest -Name "TestKeePass"
        $Manifest.Get.Update.Uri | Should -Be "https://sourceforge.net/projects/keepass/best_release.json"
        $Manifest.Get.Download.Feed | Should -Be "https://sourceforge.net/projects/keepass/rss?path="
        $Manifest.Get.Download.MatchFileTypes | Should -Be "\.msi$"
    }

    It "StaticUrl carries Download.Uri and MatchVersion, Source derived from the URL" {
        $Manifest = Export-AlwaysBlueManifest -Name "TestVSCode"
        $Manifest.Get.Download.Uri | Should -Be "https://update.code.visualstudio.com/latest/win32-x64/stable"
        $Manifest.Get.MatchVersion | Should -Be "(\d+(\.\d+){1,4}).*"
        $Manifest.Source | Should -Be "https://update.code.visualstudio.com/"
    }

    It "UpdateApi carries Update.Uri and Download.Uri and the generated function has a TODO block" {
        $Manifest = Export-AlwaysBlueManifest -Name "TestUpdateApi"
        $Manifest.Get.Update.Uri | Should -Be "https://vendor.example.com/api/latest.json"
        $Manifest.Get.ContainsKey("Download") | Should -BeTrue
        $Manifest.Get.Download.Uri | Should -Be ""
        $Manifest.Fragile | Should -BeTrue
        Get-Content -Path (Join-Path -Path $TestRoot -ChildPath "Apps\Get-TestUpdateApi.ps1") -Raw | Should -Match "# TODO"
    }
}

Describe "New-AlwaysBlueApp validation" {
    It "Needs -Force to overwrite an existing app" {
        { New-AlwaysBlueApp -Name "TestFileDrop" -Pattern "FileDrop" -Application "Again" -Uri $DropPath } | Should -Throw -ExpectedMessage "*-Force*"
        (Export-AlwaysBlueManifest -Name "TestFileDrop").Name | Should -Be "Notepad drop"
        $Result = New-AlwaysBlueApp -Name "TestFileDrop" -Pattern "FileDrop" -Application "Again" -Uri $DropPath -Force
        $Result.Name | Should -Be "TestFileDrop"
        (Export-AlwaysBlueManifest -Name "TestFileDrop").Name | Should -Be "Again"
    }

    It "Rejects a bad Name" {
        foreach ($Bad in @("Bad Name", ".Leading", "-Leading", "Semi;colon", ("A" * 129))) {
            { New-AlwaysBlueApp -Name $Bad -Pattern "FileDrop" -Application "Bad" -Uri $DropPath } | Should -Throw
            Join-Path -Path $TestRoot -ChildPath "Manifests\$Bad.json" | Should -Not -Exist
        }
    }

    It "Refuses a name that is a function of the module even with -Force" {
        { New-AlwaysBlueApp -Name "AlwaysBlueApp" -Pattern "FileDrop" -Application "Clash" -Uri $DropPath -Force } | Should -Throw -ExpectedMessage "*AlwaysBlue.Apps module*"
        Join-Path -Path $TestRoot -ChildPath "Apps\Get-AlwaysBlueApp.ps1" | Should -Not -Exist
    }

    It "Requires the pattern-specific parameter" {
        { New-AlwaysBlueApp -Name "NoRepo" -Pattern "GitHubRelease" -Application "No repo" } | Should -Throw -ExpectedMessage "*-Repository*"
        { New-AlwaysBlueApp -Name "NoUri" -Pattern "StaticUrl" -Application "No URL" } | Should -Throw -ExpectedMessage "*-Uri*"
        { New-AlwaysBlueApp -Name "BadRepo" -Pattern "GitHubRelease" -Application "Bad repo" -Repository "not-a-repo" } | Should -Throw
        { New-AlwaysBlueApp -Name "BadUri" -Pattern "UpdateApi" -Application "Bad URL" -Uri "not a url" } | Should -Throw
        { New-AlwaysBlueApp -Name "BadRegex" -Pattern "GitHubRelease" -Application "Bad regex" -Repository "a/b" -MatchFileTypes "(" } | Should -Throw
    }

    It "Rejects an unknown pattern and a missing path" {
        { New-AlwaysBlueApp -Name "Nope" -Pattern "Nope" -Application "Nope" } | Should -Throw
        { New-AlwaysBlueApp -Name "NoPath" -Pattern "FileDrop" -Application "No path" -Uri $DropPath -Path (Join-Path -Path $TestRoot -ChildPath "missing") } | Should -Throw
    }

    It "Writes nothing with -WhatIf" {
        New-AlwaysBlueApp -Name "WhatIfApp" -Pattern "FileDrop" -Application "WhatIf" -Uri $DropPath -WhatIf | Should -BeNullOrEmpty
        Join-Path -Path $TestRoot -ChildPath "Apps\Get-WhatIfApp.ps1" | Should -Not -Exist
        Join-Path -Path $TestRoot -ChildPath "Manifests\WhatIfApp.json" | Should -Not -Exist
    }

    It "Generates into another -Path and creates its Apps and Manifests folders" {
        $OtherPath = Join-Path -Path $TestRoot -ChildPath "other"
        New-Item -Path $OtherPath -ItemType "Directory" -Force | Out-Null
        $Result = New-AlwaysBlueApp -Name "OtherApp" -Pattern "FileDrop" -Application "Other" -Uri $DropPath -Path $OtherPath -WarningAction "SilentlyContinue"
        $Result.FunctionPath | Should -Be (Join-Path -Path $OtherPath -ChildPath "Apps\Get-OtherApp.ps1")
        $Result.FunctionPath | Should -Exist
        $Result.ManifestPath | Should -Exist
        # The active apps path is untouched
        $env:ALWAYSBLUE_APPS_PATH | Should -Be $TestRoot
        Join-Path -Path $TestRoot -ChildPath "Manifests\OtherApp.json" | Should -Not -Exist
    }
}
