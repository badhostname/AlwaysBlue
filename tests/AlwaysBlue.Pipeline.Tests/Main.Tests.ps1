BeforeDiscovery {
    $script:ModuleRoot = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($PSScriptRoot, "..", "..", "modules", "AlwaysBlue.Pipeline"))
    $script:Files = @(Get-ChildItem -Path $script:ModuleRoot -Recurse -Include "*.ps1" -File | Where-Object { $_.FullName -notlike "*\.rules\*" })
}

Describe "AlwaysBlue.Pipeline module layout" {
    BeforeAll { $script:ModuleRoot = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($PSScriptRoot, "..", "..", "modules", "AlwaysBlue.Pipeline")) }

    It "<_.Name> defines exactly one function named like the file" -ForEach $script:Files {
        $tokens = $null; $errors = $null
        $ast = [System.Management.Automation.Language.Parser]::ParseFile($_.FullName, [ref]$tokens, [ref]$errors)
        $errors.Count | Should -Be 0
        $functions = @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Parent -is [System.Management.Automation.Language.NamedBlockAst] }, $false))
        $functions.Count | Should -Be 1
        $functions[0].Name | Should -Be $_.BaseName
    }

    It "has a valid manifest whose exports all exist" {
        $manifest = Test-ModuleManifest -Path (Join-Path $script:ModuleRoot "AlwaysBlue.Pipeline.psd1")
        $manifest | Should -Not -BeNullOrEmpty
        foreach ($f in $manifest.ExportedFunctions.Keys) { Get-Command -Name $f -Module AlwaysBlue.Pipeline | Should -Not -BeNullOrEmpty }
    }

    It "has one step file per verb" {
        foreach ($verb in @("Expand", "Copy", "Move", "Delete", "Rename", "SetJson", "ReplaceText", "SetIcon", "Script")) {
            Test-Path (Join-Path $script:ModuleRoot "Private\Steps\Invoke-AlwaysBluePrepareStep$verb.ps1") | Should -BeTrue
        }
    }

    It "has one check file per Integrity.Checks verb" {
        foreach ($verb in @("TextVersion", "FileVersion", "Hash", "Signature", "Script")) {
            Test-Path (Join-Path $script:ModuleRoot "Private\Checks\Invoke-AlwaysBlueCheck$verb.ps1") | Should -BeTrue
        }
    }

    It "uses LF line endings and no BOM" -ForEach $script:Files {
        $bytes = [System.IO.File]::ReadAllBytes($_.FullName)
        if ($bytes.Length -ge 3) { ($bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) | Should -BeFalse }
        ([System.Text.Encoding]::UTF8.GetString($bytes) -match "`r`n") | Should -BeFalse
    }
}
