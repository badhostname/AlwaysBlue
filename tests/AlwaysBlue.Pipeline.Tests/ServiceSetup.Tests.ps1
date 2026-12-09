# The pure helpers behind scripts\Install-AlwaysBlueService.ps1. Nothing here creates a service, changes an access
# list or writes outside TestDrive.
BeforeAll {
    $script:repo = [System.IO.Path]::GetFullPath((Join-Path -Path $PSScriptRoot -ChildPath "..\.."))
    $script:scriptPath = Join-Path -Path $script:repo -ChildPath "scripts\Install-AlwaysBlueService.ps1"
    $script:modulePath = Join-Path -Path $script:repo -ChildPath "scripts\AlwaysBlueServiceSetup.psm1"
    Import-Module -Name $script:modulePath -Force

    function New-WrappTree ([System.String] $Root, [System.Management.Automation.SwitchParameter] $NoScaffolds) {
        $module = Join-Path -Path $Root -ChildPath "Modules\Wrapp.Packager"
        New-Item -ItemType "Directory" -Path $module -Force | Out-Null
        Set-Content -LiteralPath (Join-Path -Path $module -ChildPath "Wrapp.Packager.psd1") -Value "@{}"
        if (-not $NoScaffolds) {
            New-Item -ItemType "Directory" -Path (Join-Path -Path $Root -ChildPath "appease-template") -Force | Out-Null
            New-Item -ItemType "Directory" -Path (Join-Path -Path $Root -ChildPath "psadt-template") -Force | Out-Null
        }
        return $module
    }
}

AfterAll { Remove-Module -Name "AlwaysBlueServiceSetup" -Force -ErrorAction SilentlyContinue }

Describe "Find-AlwaysBlueWrapp" {
    It "takes the first candidate that holds Wrapp.Packager.psd1, with the scaffolds beside its Modules folder" {
        $first = Join-Path -Path $TestDrive -ChildPath "missing\Wrapp.Packager"
        $root = Join-Path -Path $TestDrive -ChildPath "WrappApp\current"
        $module = New-WrappTree -Root $root
        $second = New-WrappTree -Root (Join-Path -Path $TestDrive -ChildPath "ProgramFiles\WrappApp")
        $w = Find-AlwaysBlueWrapp -Candidate @("", $first, $module, $second)
        $w.ModulePath | Should -Be $module
        $w.FrameworkPath | Should -Be (Join-Path -Path $root -ChildPath "appease-template")
        $w.PsadtFrameworkPath | Should -Be (Join-Path -Path $root -ChildPath "psadt-template")
    }

    It "accepts the install folder, the Modules folder or the .psd1 for a candidate" {
        $root = Join-Path -Path $TestDrive -ChildPath "accept\current"
        $module = New-WrappTree -Root $root
        (Find-AlwaysBlueWrapp -Candidate @($root)).ModulePath | Should -Be $module
        (Find-AlwaysBlueWrapp -Candidate @((Join-Path -Path $root -ChildPath "Modules"))).ModulePath | Should -Be $module
        (Find-AlwaysBlueWrapp -Candidate @((Join-Path -Path $module -ChildPath "Wrapp.Packager.psd1"))).ModulePath | Should -Be $module
        (Find-AlwaysBlueWrapp -Candidate @("$module\")).ModulePath | Should -Be $module
    }

    It "finds appease-template inside the Modules folder, and leaves the scaffolds empty when there are none" {
        $root = Join-Path -Path $TestDrive -ChildPath "inside"
        $module = New-WrappTree -Root $root -NoScaffolds
        (Find-AlwaysBlueWrapp -Candidate @($module)).FrameworkPath | Should -BeNullOrEmpty
        (Find-AlwaysBlueWrapp -Candidate @($module)).PsadtFrameworkPath | Should -BeNullOrEmpty
        $framework = Join-Path -Path $root -ChildPath "Modules\appease-template"
        New-Item -ItemType "Directory" -Path $framework -Force | Out-Null
        (Find-AlwaysBlueWrapp -Candidate @($module)).FrameworkPath | Should -Be $framework
    }

    It "returns nothing when no candidate holds Wrapp" {
        Find-AlwaysBlueWrapp -Candidate @((Join-Path -Path $TestDrive -ChildPath "nowhere"), "") | Should -BeNullOrEmpty
        Find-AlwaysBlueWrapp -Candidate @() | Should -BeNullOrEmpty
    }
}

Describe "Merge-AlwaysBlueServiceConfig" {
    BeforeAll {
        $script:example = [System.IO.File]::ReadAllText((Join-Path -Path $script:repo -ChildPath "alwaysblue.example.json"))
    }

    It "points DataRoot, CatalogPath and EvergreenAppsPath at the machine folder and keeps everything else" {
        $c = Merge-AlwaysBlueServiceConfig -Config ($script:example | ConvertFrom-Json) -MachineFolder "C:\ProgramData\AlwaysBlue\"
        $c.Paths.DataRoot | Should -Be "C:\ProgramData\AlwaysBlue\data"
        $c.Paths.CatalogPath | Should -Be "C:\ProgramData\AlwaysBlue\catalog"
        $c.Paths.EvergreenAppsPath | Should -Be "C:\ProgramData\AlwaysBlue\data\Evergreen"
        $c.Paths.WrappPackagerModulePath | Should -BeNullOrEmpty
        $c.'$schema' | Should -Be "./schemas/alwaysblue.schema.json"
        $c._comment | Should -Not -BeNullOrEmpty
        $c.Features.Publish | Should -BeFalse
        $c.Scheduling.TickEvery | Should -Be "PT1M"
        @($c.Tenants).Count | Should -Be 1
        # Paths keep their order: DataRoot first, as the file has it.
        @($c.Paths.PSObject.Properties)[0].Name | Should -Be "DataRoot"
    }

    It "sets the Wrapp paths found, and keeps the file's own scaffold paths when Wrapp has none" {
        $config = '{ "Paths": { "DataRoot": "x", "WrappFrameworkPath": "D:\\Own\\appease-template" }, "Logging": { "EventLog": true } }' | ConvertFrom-Json
        $wrapp = [PSCustomObject]@{ ModulePath = "C:\Program Files\WrappApp\Modules\Wrapp.Packager"; FrameworkPath = $null; PsadtFrameworkPath = "C:\Program Files\WrappApp\psadt-template" }
        $c = Merge-AlwaysBlueServiceConfig -Config $config -MachineFolder "E:\AB" -Wrapp $wrapp
        $c.Paths.WrappPackagerModulePath | Should -Be "C:\Program Files\WrappApp\Modules\Wrapp.Packager"
        $c.Paths.WrappFrameworkPath | Should -Be "D:\Own\appease-template"
        $c.Paths.WrappPsadtFrameworkPath | Should -Be "C:\Program Files\WrappApp\psadt-template"
        $c.Paths.DataRoot | Should -Be "E:\AB\data"
        $c.Logging.EventLog | Should -BeTrue
    }

    It "adds a Paths section to a file that has none" {
        $c = Merge-AlwaysBlueServiceConfig -Config ('{ "Features": { "Publish": false } }' | ConvertFrom-Json) -MachineFolder "E:\AB"
        $c.Paths.CatalogPath | Should -Be "E:\AB\catalog"
        $c.Features.Publish | Should -BeFalse
    }
}

Describe "Get-AlwaysBlueServicePathIssue" {
    It "names the paths that use a per-user variable, which the service expands to its own profile" {
        $paths = [PSCustomObject]@{ DataRoot = "C:\ProgramData\AlwaysBlue\data"; TemplatesPath = "%LOCALAPPDATA%\AB\templates"; MailTemplatesPath = "~\mail"; CatalogPath = $null }
        $issues = @(Get-AlwaysBlueServicePathIssue -Paths $paths)
        $issues.Count | Should -Be 2
        $issues[0] | Should -Match "Paths\.TemplatesPath"
        $issues[1] | Should -Match "Paths\.MailTemplatesPath"
        @(Get-AlwaysBlueServicePathIssue -Paths $null).Count | Should -Be 0
    }
}

Describe "Test-AlwaysBlueProfilePath" {
    It "is true under the profiles folder only" {
        Test-AlwaysBlueProfilePath -Path "C:\Users\tech\AppData\Local\WrappApp\current\Modules\Wrapp.Packager" -ProfilesRoot "C:\Users" | Should -BeTrue
        Test-AlwaysBlueProfilePath -Path "C:\UsersShared\Wrapp" -ProfilesRoot "C:\Users\" | Should -BeFalse
        Test-AlwaysBlueProfilePath -Path "C:\Program Files\WrappApp\Modules\Wrapp.Packager" -ProfilesRoot "C:\Users" | Should -BeFalse
        Test-AlwaysBlueProfilePath -Path "" -ProfilesRoot "C:\Users" | Should -BeFalse
    }
}

Describe "Get-AlwaysBlueCatalogCopyPlan" {
    It "copies every .json, policies and underscore files, into a catalog with no policy, never over a file there" {
        $plan = @(Get-AlwaysBlueCatalogCopyPlan -SourceFile @("7zip.json", "_template.json", "_icons.json", "_crosswalk.json", "readme.txt", "Chrome.local.json") -TargetFile @("_icons.json"))
        $plan | Should -Be @("7zip.json", "Chrome.local.json", "_crosswalk.json", "_template.json")
    }

    It "copies nothing into a catalog that already has a policy" {
        @(Get-AlwaysBlueCatalogCopyPlan -SourceFile @("7zip.json", "_template.json") -TargetFile @("Firefox.json")).Count | Should -Be 0
    }

    It "seeds an empty catalog with the shipped _template.json and _icons.json" {
        $plan = @(Get-AlwaysBlueCatalogCopyPlan -SourceFile @("_template.json", "_icons.json") -TargetFile @())
        $plan | Should -Be @("_icons.json", "_template.json")
        @(Get-AlwaysBlueCatalogCopyPlan -SourceFile @("_icons.json", "_ICONS.json") -TargetFile @()).Count | Should -Be 1
    }

    It "matches names already there without regard to case" {
        @(Get-AlwaysBlueCatalogCopyPlan -SourceFile @("_Template.json") -TargetFile @("_template.json")).Count | Should -Be 0
    }
}

Describe "Get-AlwaysBlueServiceCommandLine" {
    It "quotes the binary and the config" {
        Get-AlwaysBlueServiceCommandLine -BinaryPath "C:\Users\tech\AppData\Local\AlwaysBlueApp\current\AlwaysBlueService.exe" -ConfigPath "C:\ProgramData\AlwaysBlue\alwaysblue.json" |
            Should -Be '"C:\Users\tech\AppData\Local\AlwaysBlueApp\current\AlwaysBlueService.exe" serve --config "C:\ProgramData\AlwaysBlue\alwaysblue.json"'
    }
}

Describe "Get-AlwaysBlueFolderAclArgument" {
    It "drops inheritance, gives SYSTEM and Administrators Full control and each trustee Modify, inherited by everything below" {
        $a = @(Get-AlwaysBlueFolderAclArgument -Path "C:\ProgramData\AlwaysBlue" -Modify @("S-1-5-21-1-2-3-1001", "CORP\svc-ab$", "S-1-5-18", "S-1-5-21-1-2-3-1001"))
        $a | Should -Be @("C:\ProgramData\AlwaysBlue", "/inheritance:r", "/grant:r", "*S-1-5-18:(OI)(CI)F", "*S-1-5-32-544:(OI)(CI)F",
            "*S-1-5-21-1-2-3-1001:(OI)(CI)M", 'CORP\svc-ab$:(OI)(CI)M', "/C", "/Q")
    }
}

Describe "Add-AlwaysBlueServiceAce" {
    It "adds start, stop and query for the user to a service's DACL" {
        $old = "D:(A;;CCLCSWLOCRRC;;;AU)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWRPWPDTLOCRRC;;;SY)"
        Add-AlwaysBlueServiceAce -Sddl $old -Sid "S-1-5-21-1-2-3-1001" |
            Should -Be ($old + "(A;;CCLCSWRPWPLORC;;;S-1-5-21-1-2-3-1001)")
    }

    It "keeps the SACL, the owner and the DACL flags, and adds the ACE inside the DACL" {
        $old = "O:SYG:SYD:P(A;;CCLCSWRPWPDTLOCRRC;;;SY)(D;;WP;;;WD)S:(AU;FA;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;WD)"
        Add-AlwaysBlueServiceAce -Sddl "`r`n$old`r`n" -Sid "S-1-5-21-9-9-9-500" |
            Should -Be "O:SYG:SYD:P(A;;CCLCSWRPWPDTLOCRRC;;;SY)(D;;WP;;;WD)(A;;CCLCSWRPWPLORC;;;S-1-5-21-9-9-9-500)S:(AU;FA;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;WD)"
    }

    It "gives the same result when run again, and replaces an older allow ACE of the same user" {
        $sid = "S-1-5-21-1-2-3-1001"
        $once = Add-AlwaysBlueServiceAce -Sddl "D:(A;;CCLCSWLOCRRC;;;AU)(A;;LC;;;$sid)S:(AU;FA;CC;;;WD)" -Sid $sid
        $once | Should -Be "D:(A;;CCLCSWLOCRRC;;;AU)(A;;CCLCSWRPWPLORC;;;$sid)S:(AU;FA;CC;;;WD)"
        Add-AlwaysBlueServiceAce -Sddl $once -Sid $sid | Should -Be $once
    }

    It "leaves another user's ACE and a deny ACE for the user alone" {
        $sid = "S-1-5-21-1-2-3-1001"
        $r = Add-AlwaysBlueServiceAce -Sddl "D:(D;;WP;;;$sid)(A;;RP;;;S-1-5-21-1-2-3-1002)" -Sid $sid
        $r | Should -Be "D:(D;;WP;;;$sid)(A;;RP;;;S-1-5-21-1-2-3-1002)(A;;CCLCSWRPWPLORC;;;$sid)"
    }

    It "refuses a descriptor with no DACL and a SID that is not one" {
        { Add-AlwaysBlueServiceAce -Sddl "O:SYG:SY" -Sid "S-1-5-21-1-2-3-1001" } | Should -Throw "*no DACL*"
        { Add-AlwaysBlueServiceAce -Sddl "D:(A;;LC;;;AU)" -Sid "CORP\tech" } | Should -Throw
    }
}

Describe "Test-AlwaysBlueMachineFolder" {
    It "refuses a drive root, a share root and a system folder itself, and accepts a folder of its own" {
        $protected = @("C:\ProgramData", "C:\Program Files", "C:\Windows", "C:\Users")
        @(Test-AlwaysBlueMachineFolder -Path "C:\" -Protected $protected).Count | Should -Be 1
        # "D:" and "C:AlwaysBlue" name the current folder on that drive (wherever the shell stands): refused as not full.
        @(Test-AlwaysBlueMachineFolder -Path "D:" -Protected $protected).Count | Should -Be 1
        @(Test-AlwaysBlueMachineFolder -Path "C:AlwaysBlue" -Protected $protected).Count | Should -Be 1
        @(Test-AlwaysBlueMachineFolder -Path "\\server" -Protected $protected).Count | Should -Be 1
        @(Test-AlwaysBlueMachineFolder -Path "\\server\share" -Protected $protected).Count | Should -Be 1
        @(Test-AlwaysBlueMachineFolder -Path "C:\ProgramData\" -Protected $protected).Count | Should -Be 1
        @(Test-AlwaysBlueMachineFolder -Path "relative\folder" -Protected $protected).Count | Should -Be 1
        @(Test-AlwaysBlueMachineFolder -Path "C:\ProgramData\AlwaysBlue" -Protected $protected).Count | Should -Be 0
        @(Test-AlwaysBlueMachineFolder -Path "D:\AlwaysBlue" -Protected $protected).Count | Should -Be 0
    }
}

Describe "Format-AlwaysBlueJson" {
    It "indents with two spaces and LF, collapses empty containers, and round-trips the example" {
        $c = [System.IO.File]::ReadAllText((Join-Path -Path $script:repo -ChildPath "alwaysblue.example.json")) | ConvertFrom-Json
        $text = Format-AlwaysBlueJson -Json ($c | ConvertTo-Json -Depth 32)
        $text | Should -Not -Match "`r"
        $text | Should -Match "`n  `"Paths`": \{`n    `"DataRoot`": "
        $text | Should -Match '"Sites": \[\]'
        $text | Should -Match '"Bypass": \[\]|"SensitivePatterns": \[\]'
        $text.EndsWith("}`n") | Should -BeTrue
        ($text | ConvertFrom-Json | ConvertTo-Json -Depth 32 -Compress) | Should -Be ($c | ConvertTo-Json -Depth 32 -Compress)
    }

    It "leaves strings alone (brackets, commas, colons and escapes inside them) and writes quote, less-than, greater-than and ampersand plainly" {
        $text = Format-AlwaysBlueJson -Json '{"a":"x, {y}: [z]","b":"C:\\Tools\\u0027s","c":"it\u0027s \u003cok\u003e \u0026 done","d":[1,2]}'
        $text | Should -Be ("{`n  `"a`": `"x, {y}: [z]`",`n  `"b`": `"C:\\Tools\\u0027s`",`n  `"c`": `"it's <ok> & done`",`n  `"d`": [`n    1,`n    2`n  ]`n}`n")
        ($text | ConvertFrom-Json).b | Should -Be "C:\Tools\u0027s"
    }
}

Describe "Install-AlwaysBlueService.ps1" {
    It "parses, supports -WhatIf, and keeps every .ps1 and .psm1 of it ASCII" {
        $tokens = $null; $errors = $null
        $ast = [System.Management.Automation.Language.Parser]::ParseFile($script:scriptPath, [ref]$tokens, [ref]$errors)
        @($errors).Count | Should -Be 0
        $ast.ParamBlock.Parameters.Name.VariablePath.UserPath | Should -Contain "MachineFolder"
        (Get-Command -Name $script:scriptPath).Parameters.Keys | Should -Contain "WhatIf"
        foreach ($file in @($script:scriptPath, $script:modulePath)) {
            $bytes = [System.IO.File]::ReadAllBytes($file)
            @($bytes | Where-Object { $_ -gt 127 }).Count | Should -Be 0 -Because "$file is read as ANSI by Windows PowerShell"
            @($bytes | Where-Object { $_ -eq 13 }).Count | Should -Be 0 -Because "$file uses LF line endings"
        }
    }

    It "passes PSScriptAnalyzer with the Pipeline module's rules" -Skip:($null -eq (Get-Module -ListAvailable -Name "PSScriptAnalyzer")) {
        Import-Module -Name "PSScriptAnalyzer" -ErrorAction Stop
        $rules = Join-Path -Path $script:repo -ChildPath "modules\AlwaysBlue.Pipeline"
        Push-Location -Path $rules
        try {
            $settings = Join-Path -Path $rules -ChildPath ".rules\PSScriptAnalyzerSettings.psd1"
            $findings = @(foreach ($file in @($script:scriptPath, $script:modulePath)) { Invoke-ScriptAnalyzer -Path $file -Settings $settings -Severity "Error", "Warning" })
        }
        finally { Pop-Location }
        ($findings | ForEach-Object { "$($_.ScriptName):$($_.Line) $($_.RuleName) $($_.Message)" }) -join "`n" | Should -BeNullOrEmpty
    }
}
