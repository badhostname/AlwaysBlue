BeforeAll { . (Join-Path $PSScriptRoot "Fixture.ps1") }

Describe "Invoke-AlwaysBlueDiscoverScript (a policy's script between discovery and the filter)" {
    BeforeAll {
        $script:all = @(
            [PSCustomObject]@{ Version = "2.0"; Architecture = "x64"; Type = "msi"; URI = "https://x/a.msi" }
            [PSCustomObject]@{ Version = "2.0-beta"; Architecture = "x64"; Type = "msi"; URI = "https://x/b.msi" }
        )
    }

    It "returns the candidates untouched without a script, or when the script returns nothing" {
        @(Invoke-AlwaysBlueDiscoverScript -Candidates $script:all).Count | Should -Be 2
        @(Invoke-AlwaysBlueDiscoverScript -Candidates $script:all -Inline '$null').Count | Should -Be 2
    }
    It "returns what the script returns, and the script sees the context" {
        $out = @(Invoke-AlwaysBlueDiscoverScript -Candidates $script:all -Name "App" -Source "Evergreen" -SourceApp "VendorApp" -Inline @'
if ($AlwaysBlue.SourceApp -ne "VendorApp") { throw "no context" }
$Candidates | Where-Object { $_.Version -notlike "*beta*" } | ForEach-Object { $_ | Add-Member -MemberType NoteProperty -Name Channel -Value "Stable" -PassThru }
'@ 6>$null)
        $out.Count | Should -Be 1
        $out[0].Version | Should -Be "2.0"
        $out[0].Channel | Should -Be "Stable"
    }
    It "reads the script from a file beside the catalog" {
        $dir = New-TempRoot
        try {
            [System.IO.File]::WriteAllText((Join-Path $dir "fix.ps1"), '$Candidates | Select-Object -First 1', [System.Text.UTF8Encoding]::new($false))
            @(Invoke-AlwaysBlueDiscoverScript -Candidates $script:all -File "fix.ps1" -CatalogDir $dir 6>$null).Count | Should -Be 1
            { Invoke-AlwaysBlueDiscoverScript -Candidates $script:all -File "missing.ps1" -CatalogDir $dir } | Should -Throw -ErrorId "AB4001*"
        }
        finally { Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue }
    }
    It "fails discovery as a provider error when the script throws or returns the wrong shape" {
        { Invoke-AlwaysBlueDiscoverScript -Candidates $script:all -Inline 'throw "vendor page changed"' } | Should -Throw -ErrorId "AB2003*"
        { Invoke-AlwaysBlueDiscoverScript -Candidates $script:all -Inline '[PSCustomObject]@{ Nope = 1 }' } | Should -Throw -ErrorId "AB2003*"
    }
}
