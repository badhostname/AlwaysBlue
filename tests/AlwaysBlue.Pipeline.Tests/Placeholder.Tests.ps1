BeforeAll { . (Join-Path $PSScriptRoot "Fixture.ps1") }

Describe "Expand-AlwaysBluePlaceholder" {
    It "always replaces built-ins, even when empty" {
        $r = Expand-AlwaysBluePlaceholder -InputObject "{{Name}} {{Version}}|" -Values @{ Name = "7-Zip"; Version = "" } -Report
        $r.Text | Should -Be "7-Zip |"
        $r.Replaced | Should -Be 2
        $r.LeftEmpty.Count | Should -Be 0
    }
    It "replaces valued customs, keeps empty and unknown ones literal" {
        $r = Expand-AlwaysBluePlaceholder -InputObject "msiexec /i {{SetupFile}} {{Transform}} {{Mystery}}" -Values @{ SetupFile = "7z.msi"; Transform = "" } -Report
        $r.Text | Should -Be "msiexec /i 7z.msi {{Transform}} {{Mystery}}"
        $r.LeftEmpty | Should -Be @("Transform")
        $r.LeftUnknown | Should -Be @("Mystery")
    }
    It "replaces AlwaysBlue's own names even when empty: an empty InstallArgs means no arguments" {
        $r = Expand-AlwaysBluePlaceholder -InputObject "msiexec /i {{SetupFile}} {{InstallArgs}}|{{EvalGroup}}" -Values @{ SetupFile = "7z.msi"; InstallArgs = ""; EvalGroup = "" } -Report
        $r.Text | Should -Be "msiexec /i 7z.msi |"
        $r.LeftEmpty.Count | Should -Be 0
    }
    It "is single pass and non-recursive" {
        Expand-AlwaysBluePlaceholder -InputObject "{{Name}}" -Values @{ Name = "{{Version}}"; Version = "1.0" } | Should -Be "{{Version}}"
    }
    It "defaults Date and Author" {
        $t = Expand-AlwaysBluePlaceholder -InputObject "{{Date}}|{{Author}}" -Values @{}
        $t | Should -Match "^\d{4}-\d{2}-\d{2}\|.+$"
    }
    It "lists the names" {
        $names = Get-AlwaysBluePlaceholderName
        ($names | Where-Object Kind -eq "BuiltIn").Count | Should -Be 12
        ($names | Where-Object Name -eq "EvalGroup").Kind | Should -Be "AlwaysBlue"
    }
}

Describe "Test-AlwaysBlueBundle" {
    It "finds literal placeholders in a bundle" {
        $root = New-TempRoot
        try {
            New-Item -ItemType Directory -Path (Join-Path $root "Script") -Force | Out-Null
            Set-Content -Path (Join-Path $root "Script\Config.json") -Value '{ "App": { "Version": "{{Version}}", "EXEFile": "{{EXEFile}}" } }'
            Set-Content -Path (Join-Path $root "Script\InstallScript.ps1") -Value "Start-Process '{{EXEFile}}' -ArgumentList '{{InstallArgs}}'"
            $r = Test-AlwaysBlueBundle -Path $root
            $r.IsFillable | Should -BeTrue
            $r.HasInstallerPlaceholder | Should -BeTrue
            $r.AllPlaceholders | Should -Be @("EXEFile", "InstallArgs", "Version")
            $r.Files.Count | Should -Be 2
            $r.BinaryFolder | Should -Be "B"
        }
        finally { Remove-Item $root -Recurse -Force }
    }
    It "rejects a bundle with no version placeholder and reads PSADT's folder" {
        $root = New-TempRoot
        try {
            New-Item -ItemType Directory -Path (Join-Path $root "Script") -Force | Out-Null
            Set-Content -Path (Join-Path $root "Script\Config.json") -Value '{ "App": { "ScriptFramework": "PSADT", "Version": "8.8.1" } }'
            $r = Test-AlwaysBlueBundle -Path $root
            $r.IsFillable | Should -BeFalse
            $r.BinaryFolder | Should -Be "Files"
        }
        finally { Remove-Item $root -Recurse -Force }
    }
}
