Describe "ConvertTo-AlwaysBlueVersion DotVersion" {
    It "keeps the vendor's own digits for display, while the parts compare: <v> -> <dot>" -ForEach @(
        @{ v = "26.05"; dot = "26.05"; parts = @(26, 5) }
        @{ v = "26.001.21662"; dot = "26.001.21662"; parts = @(26, 1, 21662) }
        @{ v = "v8.8.1"; dot = "8.8.1"; parts = @(8, 8, 1) }
    ) {
        $r = ConvertTo-AlwaysBlueVersion -Version $v -Scheme SystemVersion
        $r.DotVersion | Should -Be $dot
        $r.Parts | Should -Be $parts
    }
}

Describe "Compare-AlwaysBlueVersion" {
    It "orders SystemVersion numerically: <a> vs <b> = <expected>" -ForEach @(
        @{ a = "8.8.1"; b = "8.8"; expected = 1 }
        @{ a = "26.001.21662"; b = "26.1.21662"; expected = 0 }
        @{ a = "1.2.3.4"; b = "1.2.3"; expected = 1 }
        @{ a = "v2.0"; b = "1.9.9"; expected = 1 }
        @{ a = "10.0"; b = "9.99.99"; expected = 1 }
    ) {
        Compare-AlwaysBlueVersion -ReferenceVersion $a -DifferenceVersion $b -Scheme SystemVersion | Should -Be $expected
    }

    It "orders SemVer prerelease below release: <a> vs <b> = <expected>" -ForEach @(
        @{ a = "1.4.0-beta.2"; b = "1.4.0"; expected = -1 }
        @{ a = "1.4.0-beta.2"; b = "1.4.0-beta.10"; expected = -1 }
        @{ a = "1.4.0-alpha"; b = "1.4.0-beta"; expected = -1 }
        @{ a = "1.4.0+build.7"; b = "1.4.0"; expected = 0 }
        @{ a = "2.0.0"; b = "1.99.99"; expected = 1 }
    ) {
        Compare-AlwaysBlueVersion -ReferenceVersion $a -DifferenceVersion $b -Scheme SemVer | Should -Be $expected
    }

    It "uses named groups for the Pattern scheme and drops trailing missing groups" {
        $p = '^(?<major>\d{4})\.(?<minor>\d+)(?<prerelease>[a-z])?$'
        Compare-AlwaysBlueVersion -ReferenceVersion "2026.10" -DifferenceVersion "2026.10b" -Scheme Pattern -Pattern $p | Should -Be 1
        Compare-AlwaysBlueVersion -ReferenceVersion "2026.10b" -DifferenceVersion "2026.9" -Scheme Pattern -Pattern $p | Should -Be 1
        (ConvertTo-AlwaysBlueVersion -Version "2026.10" -Scheme Pattern -Pattern $p).DotVersion | Should -Be "2026.10"
    }

    It "orders dates by day" {
        Compare-AlwaysBlueVersion -ReferenceVersion "2026-10-15" -DifferenceVersion "2026-09-30" -Scheme Date | Should -Be 1
    }

    It "fails unparsable input with AB2004" {
        { ConvertTo-AlwaysBlueVersion -Version "latest" -Scheme SystemVersion } | Should -Throw -ErrorId "AB2004*"
    }
}

Describe "Test-AlwaysBlueVersionPolicy" {
    It "never downgrades" {
        $d = Test-AlwaysBlueVersionPolicy -Candidate "8.7.9" -Current "8.8.1"
        $d.Verdict | Should -Be "Downgrade"; $d.Take | Should -BeFalse
    }
    It "blocks a major jump under MinorAndPatch" {
        (Test-AlwaysBlueVersionPolicy -Candidate "9.0.0" -Current "8.8.1" -Policy MinorAndPatch).Verdict | Should -Be "MajorBlocked"
        (Test-AlwaysBlueVersionPolicy -Candidate "8.9.0" -Current "8.8.1" -Policy MinorAndPatch).Verdict | Should -Be "Take"
    }
    It "blocks a minor change under PatchOnly" {
        (Test-AlwaysBlueVersionPolicy -Candidate "8.9.0" -Current "8.8.1" -Policy PatchOnly).Verdict | Should -Be "MinorBlocked"
        (Test-AlwaysBlueVersionPolicy -Candidate "8.8.2" -Current "8.8.1" -Policy PatchOnly).Verdict | Should -Be "Take"
    }
    It "respects Pinned Max and the Ignore list" {
        (Test-AlwaysBlueVersionPolicy -Candidate "9.0" -Current "8.8.1" -Policy Pinned -Max "8.9").Verdict | Should -Be "AboveMax"
        (Test-AlwaysBlueVersionPolicy -Candidate "8.8.5" -Current "8.8.1" -Policy Pinned -Max "8.9" -Ignore "8.8.5").Verdict | Should -Be "Ignored"
        (Test-AlwaysBlueVersionPolicy -Candidate "8.8.6" -Current "8.8.1" -Policy Pinned -Max "8.9").Verdict | Should -Be "Take"
        (Test-AlwaysBlueVersionPolicy -Candidate "8.8.1" -Current "8.8.1").Verdict | Should -Be "Same"
        (Test-AlwaysBlueVersionPolicy -Candidate "8.8.1").Verdict | Should -Be "Take"
        (Test-AlwaysBlueVersionPolicy -Candidate "8.8.1").CandidateDotVersion | Should -Be "8.8.1"
    }
    It "reports Unparsable instead of throwing" {
        (Test-AlwaysBlueVersionPolicy -Candidate "latest").Verdict | Should -Be "Unparsable"
    }
}

Describe "Select-AlwaysBlueCandidate" {
    BeforeAll {
        $script:objs = @(
            [PSCustomObject]@{ Version = "26.05"; Architecture = "x64"; Type = "msi"; URI = "https://x/a.msi"; Date = "10/20/2026 00:00:00" }
            [PSCustomObject]@{ Version = "26.05"; Architecture = "x86"; Type = "msi"; URI = "https://x/b.msi"; Date = "10/20/2026 00:00:00" }
            [PSCustomObject]@{ Version = "26.04"; Architecture = "x64"; Type = "msi"; URI = "https://x/c.msi"; Date = "09/01/2026 00:00:00" }
            [PSCustomObject]@{ Version = "26.05"; Architecture = "x64"; Type = "exe"; URI = "https://x/d.exe" }
        )
    }
    It "filters on Select and takes the highest version" {
        $s = $script:objs | Select-AlwaysBlueCandidate -Select @{ Architecture = "x64"; Type = "msi" }
        $s.Candidate.URI | Should -Be "https://x/a.msi"
        $s.Matches.Count | Should -Be 2
        $s.Reason | Should -Be "Highest of 2 matching versions"
    }
    It "an empty Select value means any" {
        ($script:objs | Select-AlwaysBlueCandidate -Select @{ Architecture = "x64"; Channel = "" }).Matches.Count | Should -Be 3
    }
    It "reports no match" {
        $s = $script:objs | Select-AlwaysBlueCandidate -Select @{ Architecture = "arm64" }
        $s.Candidate | Should -BeNullOrEmpty
        $s.Reason | Should -Match "No candidate matched"
    }
    It "says what the candidates offer when nothing matches" {
        # iZArc: one x86 installer, a filter asking for x64.
        $izarc = @([PSCustomObject]@{ Version = "4.6"; Architecture = "x86"; Type = "exe"; URI = "https://x/IZArc_4.6.exe" })
        $s = $izarc | Select-AlwaysBlueCandidate -Select @{ Architecture = "x64"; Language = "" }
        $s.Candidate | Should -BeNullOrEmpty
        $s.Reason | Should -Be "No candidate matched the filter { Architecture=x64 } among 1 (Architecture offered: x86)"
    }
    It "waits when every match is too young" {
        $s = $script:objs | Select-AlwaysBlueCandidate -Select @{ Architecture = "x86" } -MinReleaseAgeDays 2 -Now ([datetime]"2026-10-21")
        $s.Waiting | Should -BeTrue
        $s.Candidate | Should -BeNullOrEmpty
        $s.Reason | Should -Match "waiting for 2"
    }
    It "takes the older release when the newest is too young" {
        $s = $script:objs | Select-AlwaysBlueCandidate -Select @{ Architecture = "x64"; Type = "msi" } -MinReleaseAgeDays 2 -Now ([datetime]"2026-10-21")
        $s.Candidate.Version | Should -Be "26.04"
    }
    It "fails on Evergreen's RateLimited marker with AB2002" {
        { [PSCustomObject]@{ Version = "RateLimited"; URI = "x" } | Select-AlwaysBlueCandidate } | Should -Throw -ErrorId "AB2002*"
    }
    It "falls back to the next-newest version when the newest is ignored (exact, case-insensitive)" {
        $s = $script:objs | Select-AlwaysBlueCandidate -Select @{ Architecture = "x64"; Type = "msi" } -Ignore "26.05" 6>$null
        $s.Candidate.Version | Should -Be "26.04"
        $s.Ignored | Should -Be @("26.05")
        $s.Reason | Should -Match "ignored"
        ($script:objs | Select-AlwaysBlueCandidate -Select @{ Architecture = "x64"; Type = "msi" } -Ignore "v26.05" 6>$null).Candidate.Version | Should -Be "26.05"
    }
    It "ignores a whole series with a trailing * and reports when nothing is left" {
        ($script:objs | Select-AlwaysBlueCandidate -Select @{ Architecture = "x64"; Type = "msi" } -Ignore "26.05*" 6>$null).Candidate.Version | Should -Be "26.04"
        $s = $script:objs | Select-AlwaysBlueCandidate -Select @{ Architecture = "x64"; Type = "msi" } -Ignore "26.*" 6>$null
        $s.Candidate | Should -BeNullOrEmpty
        $s.Waiting | Should -BeFalse
        $s.Reason | Should -Match "Ignore list"
        $s.Ignored.Count | Should -Be 2
    }
    It "takes an empty or null Ignore list as nothing to ignore (the way the host passes it)" {
        ($script:objs | Select-AlwaysBlueCandidate -Select @{ Architecture = "x64"; Type = "msi" } -Ignore $null).Candidate.Version | Should -Be "26.05"
        ($script:objs | Select-AlwaysBlueCandidate -Select @{ Architecture = "x64"; Type = "msi" } -Ignore @()).Ignored.Count | Should -Be 0
    }
    It "prefers x64, then a machine-wide installer, among objects of the same version" {
        $same = @(
            [PSCustomObject]@{ Version = "2.0"; Architecture = "arm"; Scope = "machine"; URI = "https://x/a-arm.exe" }
            [PSCustomObject]@{ Version = "2.0"; Architecture = "arm64"; Scope = "machine"; URI = "https://x/a-arm64.exe" }
            [PSCustomObject]@{ Version = "2.0"; Architecture = "x64"; Scope = "user"; URI = "https://x/b-user.exe" }
            [PSCustomObject]@{ Version = "2.0"; Architecture = "x64"; Scope = "machine"; URI = "https://x/c-machine.exe" }
            [PSCustomObject]@{ Version = "2.0"; Architecture = "x86"; Scope = "machine"; URI = "https://x/a-x86.exe" }
        )
        ($same | Select-AlwaysBlueCandidate).Candidate.URI | Should -Be "https://x/c-machine.exe"
        ($same | Select-AlwaysBlueCandidate -Select @{ Architecture = "arm64" }).Candidate.URI | Should -Be "https://x/a-arm64.exe"
    }
    It "never lets a preference pick an older version, and an empty Prefer falls back to the file name" {
        $mixed = @(
            [PSCustomObject]@{ Version = "2.0"; Architecture = "arm64"; URI = "https://x/z.exe" }
            [PSCustomObject]@{ Version = "1.9"; Architecture = "x64"; URI = "https://x/a.exe" }
            [PSCustomObject]@{ Version = "2.0"; Architecture = "x64"; URI = "https://x/y.exe" }
        )
        ($mixed | Select-AlwaysBlueCandidate).Candidate.URI | Should -Be "https://x/y.exe"
        ($mixed | Select-AlwaysBlueCandidate -Prefer @{}).Candidate.URI | Should -Be "https://x/y.exe"
        ($mixed | Select-AlwaysBlueCandidate -Prefer @{ Architecture = @("arm64") }).Candidate.URI | Should -Be "https://x/z.exe"
    }
    It "does not wait on an ignored release that is too young" {
        $s = $script:objs | Select-AlwaysBlueCandidate -Select @{ Architecture = "x64"; Type = "msi" } -Ignore "26.05" -MinReleaseAgeDays 2 -Now ([datetime]"2026-10-21") 6>$null
        $s.Waiting | Should -BeFalse
        $s.Candidate.Version | Should -Be "26.04"
    }
}
