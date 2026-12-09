BeforeDiscovery {
    $tablePath = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($PSScriptRoot, "..", "Shared", "select-conditions.json"))
    $script:Table = Get-Content -LiteralPath $tablePath -Raw -Encoding "UTF8" | ConvertFrom-Json
    $script:Cases = @($script:Table.Cases | ForEach-Object { @{ Name = $_.Name; Case = $_ } })
}

Describe "Select-AlwaysBlueCandidate -Where (the table the C# preview is tested with)" {
    BeforeAll {
        $tablePath = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($PSScriptRoot, "..", "Shared", "select-conditions.json"))
        $script:Candidates = @((Get-Content -LiteralPath $tablePath -Raw -Encoding "UTF8" | ConvertFrom-Json).Candidates)
    }

    It "<Name>" -ForEach $script:Cases {
        $select = @{}
        if ($null -ne $Case.Select) { foreach ($p in $Case.Select.PSObject.Properties) { $select[$p.Name] = $p.Value } }
        $where = @($Case.Where | Where-Object { $null -ne $_ })
        $s = $script:Candidates | Select-AlwaysBlueCandidate -Select $select -Where $where
        @($s.Matches | ForEach-Object { $_.Version }) | Should -Be @($Case.Expect)
    }
}

Describe "Select-AlwaysBlueCandidate -Where reading" {
    BeforeAll {
        $script:Objs = @(
            [PSCustomObject]@{ Version = "2.0.1"; Architecture = "x64"; Type = "msi" }
            [PSCustomObject]@{ Version = "1.9.3"; Architecture = "x64"; Type = "exe" }
        )
    }

    It "reads hashtable conditions without mistaking a hashtable's own Values for the list" {
        # $h.Values on a hashtable with no Values key is every value of the hashtable: the reader must not use it.
        $s = $script:Objs | Select-AlwaysBlueCandidate -Where @(@{ Property = "Type"; Op = "in"; Value = "exe" })
        $s.Candidate.Version | Should -Be "1.9.3"
    }

    It "takes the newest version among those the conditions keep" {
        $s = $script:Objs | Select-AlwaysBlueCandidate -Where @(@{ Property = "Version"; Op = "lt"; Value = "2.0" })
        $s.Candidate.Version | Should -Be "1.9.3"
        $s.Reason | Should -Be "Single match"
    }

    It "says which condition matched nothing and what is on offer" {
        $s = $script:Objs | Select-AlwaysBlueCandidate -Select @{ Architecture = "x64" } -Where @(@{ Property = "Type"; Op = "in"; Values = @("msix", "appx") })
        $s.Candidate | Should -BeNullOrEmpty
        $s.Reason | Should -BeLike '*Architecture=x64, Type is one of ("msix", "appx")*'
        $s.Reason | Should -BeLike "*Type offered: exe, msi*"
    }

    It "refuses an unknown operator with a validation code" {
        { $script:Objs | Select-AlwaysBlueCandidate -Where @(@{ Property = "Version"; Op = "below"; Value = "2" }) } | Should -Throw "*AB4001*below*"
    }

    It "New-AlwaysBlueCatalogEntry writes the conditions under Source.Where" {
        $dir = Join-Path -Path ([System.IO.Path]::GetTempPath()) -ChildPath ("ab-where-" + [System.Guid]::NewGuid().ToString("N"))
        try {
            $path = New-AlwaysBlueCatalogEntry -Name "WhereApp" -Provider "WinGet" -App "X.Y" -CatalogPath $dir -Select @{ Architecture = "x64" } -Where @(
                @{ Property = "Version"; Op = "lt"; Value = "2.0" }
                @{ Property = "Type"; Op = "in"; Values = @("msi", "exe") }
            )
            $entry = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
            $entry.Source.Select.Architecture | Should -Be "x64"
            @($entry.Source.Where).Count | Should -Be 2
            $entry.Source.Where[0].Op | Should -Be "lt"
            @($entry.Source.Where[1].Values) | Should -Be @("msi", "exe")
            $entry.Source.Where[1].PSObject.Properties["Value"] | Should -BeNullOrEmpty
        }
        finally { Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue }
    }
}
