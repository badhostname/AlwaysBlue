BeforeAll {
    $script:Fixtures = Join-Path -Path $PSScriptRoot -ChildPath "Fixtures"
}

Describe "ConvertFrom-AlwaysBlueWinGetYaml" {
    It "keeps every scalar a string, so versions keep their digits" {
        $m = "PackageVersion: `"26.05`"`nOther: 8.10`nFlag: true" | ConvertFrom-AlwaysBlueWinGetYaml
        $m.PackageVersion | Should -BeExactly "26.05"
        $m.Other | Should -BeExactly "8.10"
        $m.Flag | Should -BeOfType [System.String]
    }
    It "reads lists at the key's indent and indented under it" {
        $a = "Commands:`n- 7z`n- `"001`"`nNext: x" | ConvertFrom-AlwaysBlueWinGetYaml
        $a.Commands | Should -Be @("7z", "001")
        $a.Next | Should -Be "x"
        $b = "Installers:`n  - Architecture: x64`n    Scope: machine`n  - Architecture: x86" | ConvertFrom-AlwaysBlueWinGetYaml
        $b.Installers.Count | Should -Be 2
        $b.Installers[0].Scope | Should -Be "machine"
        $b.Installers[1].Architecture | Should -Be "x86"
    }
    It "keeps a one-item list and an empty inline list as lists" {
        $m = "Tags:`n- only" | ConvertFrom-AlwaysBlueWinGetYaml
        ($m.Tags -is [System.Object[]]) | Should -BeTrue
        $m.Tags.Count | Should -Be 1
        $e = "Empty: []" | ConvertFrom-AlwaysBlueWinGetYaml
        ($e.Empty -is [System.Object[]]) | Should -BeTrue
        $e.Empty.Count | Should -Be 0
    }
    It "reads quoting, inline lists, comments and block scalars" {
        $yaml = @(
            "# comment"
            "Single: 'it''s'"
            "Double: `"a \`"b\`" \u00e9`""
            "Inline: [a, 'b c']"
            "Plain: value # trailing comment"
            "Url: https://x.example/a#frag"
            "Literal: |-"
            "  line one"
            "    indented"
            "Folded: >-"
            "  one"
            "  two"
            ""
            "  three"
        ) -join "`n"
        $m = ConvertFrom-AlwaysBlueWinGetYaml -Yaml $yaml
        $m.Single | Should -BeExactly "it's"
        $m.Double | Should -BeExactly "a `"b`" $([char]0xe9)"
        $m.Inline | Should -Be @("a", "b c")
        $m.Plain | Should -BeExactly "value"
        $m.Url | Should -BeExactly "https://x.example/a#frag"
        $m.Literal | Should -BeExactly "line one`n  indented"
        $m.Folded | Should -BeExactly "one two`nthree"
    }
    It "reads the saved 7-Zip installer manifest" {
        $text = [System.IO.File]::ReadAllText((Join-Path $script:Fixtures "7zip.7zip\26.05\7zip.7zip.installer.yaml"))
        $m = ConvertFrom-AlwaysBlueWinGetYaml -Yaml $text
        $m.Installers.Count | Should -Be 6
        $m.Installers[1].InstallerSwitches.InstallLocation | Should -BeExactly '/D="<INSTALLPATH>"'
        $m.Installers[5].AppsAndFeaturesEntries[0].UpgradeCode | Should -Be "{23170F69-40C1-2702-0000-000004000000}"
        $m.FileExtensions[0] | Should -BeExactly "001"
    }
    It "fails with AB2004 on a line that is not YAML it understands" {
        { "Key: value`nnot a mapping line" | ConvertFrom-AlwaysBlueWinGetYaml } | Should -Throw "*AB2004*"
    }
}

Describe "Get-AlwaysBlueWinGetManifestPath" {
    It "maps <id> to <path>" -ForEach @(
        @{ id = "7zip.7zip"; path = "manifests/7/7zip/7zip" }
        @{ id = "Notepad++.Notepad++"; path = "manifests/n/Notepad++/Notepad++" }
        @{ id = "Google.Chrome.Beta"; path = "manifests/g/Google/Chrome/Beta" }
    ) {
        Get-AlwaysBlueWinGetManifestPath -PackageIdentifier $id | Should -BeExactly $path
    }
    It "refuses an identifier that could leave the folder" {
        { Get-AlwaysBlueWinGetManifestPath -PackageIdentifier "..\x" } | Should -Throw
        { Get-AlwaysBlueWinGetManifestPath -PackageIdentifier "a b" } | Should -Throw
    }
}

Describe "Get-AlwaysBlueWinGetVersion from saved manifests" {
    It "parses <id> offline into Evergreen-shaped objects" -ForEach @(
        @{ id = "7zip.7zip"; version = "26.05"; count = 6; publisher = "Igor Pavlov" }
        @{ id = "Notepad++.Notepad++"; version = "8.9.8.1"; count = 7; publisher = "Notepad++ Team" }
        @{ id = "Google.Chrome"; version = "156.0.8078.48"; count = 3; publisher = "Google LLC" }
    ) {
        $all = @(Get-AlwaysBlueWinGetVersion -PackageIdentifier $id -ManifestPath (Join-Path $script:Fixtures $id))
        $all.Count | Should -Be $count
        foreach ($o in $all) {
            $o.Version | Should -BeExactly $version
            $o.URI | Should -Match "^https://"
            $o.Sha256 | Should -Match "^[0-9a-f]{64}$"
            $o.Publisher | Should -BeExactly $publisher
            $o.PackageIdentifier | Should -BeExactly $id
            $o.Source | Should -Be "WinGet"
        }
    }
    It "inherits root-level fields: Chrome's wix type and machine scope reach every installer" {
        $all = @(Get-AlwaysBlueWinGetVersion -PackageIdentifier "Google.Chrome" -ManifestPath (Join-Path $script:Fixtures "Google.Chrome"))
        $all | ForEach-Object { $_.InstallerType | Should -Be "wix"; $_.Type | Should -Be "msi"; $_.Scope | Should -Be "machine"; $_.Date | Should -Be "2026-10-20" }
    }
    It "maps winget installer types to file types: wix is msi, nullsoft is exe, a zip stays zip" {
        $npp = @(Get-AlwaysBlueWinGetVersion -PackageIdentifier "Notepad++.Notepad++" -ManifestPath (Join-Path $script:Fixtures "Notepad++.Notepad++"))
        ($npp | Where-Object InstallerType -eq "wix").Type | Should -Be "msi"
        @($npp | Where-Object InstallerType -eq "nullsoft")[0].Type | Should -Be "exe"
        $zip = @($npp | Where-Object Type -eq "zip")
        $zip.Count | Should -Be 3
        $zip[0].NestedInstallerType | Should -Be "portable"
        $zip[0].Scope | Should -BeExactly ""
    }

    Context "a package with overrides, platforms, an old single-file manifest and a sub-package" {
        BeforeAll {
            $script:contoso = @(Get-AlwaysBlueWinGetVersion -PackageIdentifier "Contoso.Tool" -ManifestPath (Join-Path $script:Fixtures "Contoso.Tool"))
        }
        It "returns the newest versions first and skips the sub-package folder" {
            @($script:contoso.Version | Select-Object -Unique) | Should -Be @("2.10.0", "2.9.1")
        }
        It "leaves out an installer for Windows.Universal only" {
            @($script:contoso | Where-Object { $_.Version -eq "2.10.0" }).Count | Should -Be 3
            $script:contoso | Where-Object Type -eq "msix" | Should -BeNullOrEmpty
        }
        It "merges installer switches key by key and lets the installer override the type" {
            $user = $script:contoso | Where-Object { $_.Scope -eq "user" }
            $user.InstallerType | Should -Be "inno"
            $user.Type | Should -Be "exe"
            $user.SilentArgs | Should -Be "/VERYSILENT"
            $machine = $script:contoso | Where-Object { $_.Version -eq "2.10.0" -and $_.Architecture -eq "x64" -and $_.Scope -eq "machine" }
            $machine.SilentArgs | Should -Be "/qn"
            $machine.UpgradeCode | Should -Be "{22222222-2222-2222-2222-222222222222}"
            $machine.MinimumOSVersion | Should -Be "10.0.17763.0"
        }
        It "takes the file type from InstallerType when the URL has no file name" {
            ($script:contoso | Where-Object Architecture -eq "arm64").Type | Should -Be "msi"
        }
        It "reads the default locale the version manifest names (en-GB), with escaped quotes" {
            ($script:contoso | Where-Object Version -eq "2.10.0")[0].Publisher | Should -BeExactly 'Contoso "Tools" Ltd'
        }
        It "reads an older single-file manifest" {
            $old = $script:contoso | Where-Object Version -eq "2.9.1"
            $old.Type | Should -Be "msi"
            $old.URI | Should -Match "2\.9\.1"
        }
        It "returns only as many versions as asked" {
            @(Get-AlwaysBlueWinGetVersion -PackageIdentifier "Contoso.Tool" -ManifestPath (Join-Path $script:Fixtures "Contoso.Tool") -VersionCount 1).Version | Select-Object -Unique | Should -Be "2.10.0"
        }
    }
}

Describe "Choosing a winget installer with Select-AlwaysBlueCandidate" {
    BeforeAll {
        $script:sevenZip = @(Get-AlwaysBlueWinGetVersion -PackageIdentifier "7zip.7zip" -ManifestPath (Join-Path $script:Fixtures "7zip.7zip"))
        $script:contoso = @(Get-AlwaysBlueWinGetVersion -PackageIdentifier "Contoso.Tool" -ManifestPath (Join-Path $script:Fixtures "Contoso.Tool"))
    }
    It "takes the x64 msi when Select asks for it" {
        $s = $script:sevenZip | Select-AlwaysBlueCandidate -Select @{ Architecture = "x64"; Type = "msi" }
        $s.Candidate.URI | Should -Be "https://github.com/ip7z/7zip/releases/download/26.05/7z2605-x64.msi"
    }
    It "prefers x64 over arm and arm64 when Select leaves the architecture open" {
        ($script:sevenZip | Select-AlwaysBlueCandidate -Select @{ Type = "exe" }).Candidate.Architecture | Should -Be "x64"
    }
    It "takes arm64 when Select pins it" {
        ($script:sevenZip | Select-AlwaysBlueCandidate -Select @{ Architecture = "arm64" }).Candidate.URI | Should -Match "arm64\.exe$"
    }
    It "prefers the machine-wide installer over the per-user one" {
        $s = $script:contoso | Select-AlwaysBlueCandidate -Select @{ Architecture = "x64" }
        $s.Candidate.Scope | Should -Be "machine"
        $s.Candidate.Version | Should -Be "2.10.0"
    }
    It "takes the per-user installer only when Select asks for it" {
        ($script:contoso | Select-AlwaysBlueCandidate -Select @{ Scope = "user" }).Candidate.InstallerType | Should -Be "inno"
    }
    It "falls back to the older version when the newest is ignored" {
        ($script:contoso | Select-AlwaysBlueCandidate -Select @{ Architecture = "x64"; Type = "msi" } -Ignore "2.10.0" 6>$null).Candidate.Version | Should -Be "2.9.1"
    }
    It "waits on a release younger than MinReleaseAgeDays, using ReleaseDate" {
        $s = $script:sevenZip | Select-AlwaysBlueCandidate -Select @{ Architecture = "x64"; Type = "msi" } -MinReleaseAgeDays 7 -Now ([datetime]"2026-10-24")
        $s.Waiting | Should -BeTrue
    }
}

Describe "Get-AlwaysBlueWinGetVersion over GitHub (requests mocked)" {
    BeforeAll {
        $script:cache = Join-Path ([System.IO.Path]::GetTempPath()) ("ab-winget-" + [System.Guid]::NewGuid().ToString("N"))
        $script:root = Join-Path $PSScriptRoot "Fixtures\7zip.7zip"
    }
    AfterAll { Remove-Item -LiteralPath $script:cache -Recurse -Force -ErrorAction SilentlyContinue }

    It "lists folders through the API, reads files raw, caches them and reuses the listing on 304" {
        InModuleScope AlwaysBlue.Sources.WinGet -Parameters @{ Root = $script:root; Cache = $script:cache } {
            param($Root, $Cache)
            $script:calls = [System.Collections.Generic.List[System.String]]::new()
            Mock Invoke-AlwaysBlueWinGetRequest {
                $script:calls.Add($Uri)
                if ($Uri -like "https://api.github.com/*") {
                    if ($ETag -eq '"v1"') { return [PSCustomObject]@{ Status = 304; Content = $null; ETag = '"v1"' } }
                    $json = '[{"name":".validation","type":"file","sha":"0"},{"name":"26.04","type":"dir","sha":"t2604"},{"name":"26.05","type":"dir","sha":"t2605"}]'
                    return [PSCustomObject]@{ Status = 200; Content = $json; ETag = '"v1"' }
                }
                $file = [System.IO.Path]::GetFileName(([System.Uri]$Uri).AbsolutePath)
                $local = Join-Path $Root "26.05\$file"
                if ($Uri -like "*/26.05/*" -and (Test-Path -LiteralPath $local)) {
                    return [PSCustomObject]@{ Status = 200; Content = [System.IO.File]::ReadAllText($local); ETag = $null }
                }
                return [PSCustomObject]@{ Status = 404; Content = $null; ETag = $null }
            }
            $first = @(Get-AlwaysBlueWinGetVersion -PackageIdentifier "7zip.7zip" -CachePath $Cache -VersionCount 1)
            $first.Count | Should -Be 6
            $first[0].ManifestUrl | Should -Be "https://github.com/microsoft/winget-pkgs/tree/master/manifests/7/7zip/7zip/26.05"
            $script:calls[0] | Should -Be "https://api.github.com/repos/microsoft/winget-pkgs/contents/manifests/7/7zip/7zip?ref=master"
            $script:calls | Where-Object { $_ -like "https://raw.githubusercontent.com/microsoft/winget-pkgs/master/manifests/7/7zip/7zip/26.05/*" } | Should -Not -BeNullOrEmpty
            $script:calls.Clear()
            $second = @(Get-AlwaysBlueWinGetVersion -PackageIdentifier "7zip.7zip" -CachePath $Cache -VersionCount 1)
            $second.Count | Should -Be 6
            $script:calls.Count | Should -Be 1
        }
    }
    It "reads a version folder again when its git tree hash changes" {
        InModuleScope AlwaysBlue.Sources.WinGet -Parameters @{ Root = $script:root; Cache = $script:cache } {
            param($Root, $Cache)
            $script:raw = 0
            Mock Invoke-AlwaysBlueWinGetRequest {
                if ($Uri -like "https://api.github.com/*") {
                    return [PSCustomObject]@{ Status = 200; Content = '[{"name":"26.05","type":"dir","sha":"t2605-edited"}]'; ETag = '"v2"' }
                }
                $script:raw++
                $local = Join-Path $Root ("26.05\" + [System.IO.Path]::GetFileName(([System.Uri]$Uri).AbsolutePath))
                if (Test-Path -LiteralPath $local) { return [PSCustomObject]@{ Status = 200; Content = [System.IO.File]::ReadAllText($local); ETag = $null } }
                return [PSCustomObject]@{ Status = 404; Content = $null; ETag = $null }
            }
            @(Get-AlwaysBlueWinGetVersion -PackageIdentifier "7zip.7zip" -CachePath $Cache -VersionCount 1).Count | Should -Be 6
            $script:raw | Should -BeGreaterThan 0
        }
    }
    It "escapes + in the Notepad++ path" {
        InModuleScope AlwaysBlue.Sources.WinGet -Parameters @{ Cache = $script:cache } {
            param($Cache)
            Mock Invoke-AlwaysBlueWinGetRequest { return [PSCustomObject]@{ Status = 404; Content = $null; ETag = $null } }
            { Get-AlwaysBlueWinGetVersion -PackageIdentifier "Notepad++.Notepad++" -CachePath $Cache } | Should -Throw "*AB2001*case-sensitive*"
            Should -Invoke Invoke-AlwaysBlueWinGetRequest -Times 1 -ParameterFilter { $Uri -like "*/manifests/n/Notepad%2B%2B/Notepad%2B%2B?ref=master" }
        }
    }
    It "passes the rate-limit error (AB2002) through" {
        InModuleScope AlwaysBlue.Sources.WinGet -Parameters @{ Cache = $script:cache } {
            param($Cache)
            Mock Invoke-AlwaysBlueWinGetRequest { throw (New-AlwaysBlueErrorRecord -Code "AB2002" -Message "The GitHub API rate limit is exhausted" -Category "ResourceUnavailable") }
            { Get-AlwaysBlueWinGetVersion -PackageIdentifier "Google.Chrome" -CachePath $Cache } | Should -Throw -ErrorId "AB2002*"
        }
    }
}

Describe "Get-AlwaysBlueWinGetPackageInfo" {
    It "reads Chrome's description, homepage and licence from the saved default-locale manifest" {
        $i = Get-AlwaysBlueWinGetPackageInfo -PackageIdentifier "Google.Chrome" -ManifestPath (Join-Path $script:Fixtures "Google.Chrome")
        $i.PSObject.TypeNames | Should -Contain "AlwaysBlue.WinGetPackageInfo"
        $i.Version | Should -Be "156.0.8078.48"
        $i.PackageName | Should -Be "Google Chrome"
        $i.Publisher | Should -Be "Google LLC"
        $i.Description | Should -BeLike "Chrome is the official web browser*"
        $i.ShortDescription | Should -Be "The Fast & Secure Web Browser Built to be Yours"
        $i.Homepage | Should -Be "https://www.google.com/chrome/"
        $i.License | Should -Be "Freeware"
        $i.LicenseUrl | Should -Be "https://www.google.com/chrome/terms/"
        $i.Moniker | Should -Be "chrome"
        $i.Tags | Should -Contain "browser"
        $i.IconUrl | Should -BeNullOrEmpty
    }
    It "falls back to the short description and picks the default-theme PNG at the largest size" {
        $i = Get-AlwaysBlueWinGetPackageInfo -PackageIdentifier "Contoso.Tool" -ManifestPath (Join-Path $script:Fixtures "Contoso.Tool")
        $i.Version | Should -Be "2.10.0"
        $i.Locale | Should -Be "en-GB"
        $i.Description | Should -Be "A tool that is only here for the tests."
        $i.ReleaseNotesUrl | Should -Be "https://contoso.example/tool/releases/2.10.0"
        $i.IconUrl | Should -Be "https://contoso.example/tool/icon-128.png"
        $i.IconSha256 | Should -BeExactly "abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789"
        $i.IconFileType | Should -Be "png"
    }
    It "reads a named version, including an older single-file manifest" {
        $i = Get-AlwaysBlueWinGetPackageInfo -PackageIdentifier "Contoso.Tool" -Version "2.9.1" -ManifestPath (Join-Path $script:Fixtures "Contoso.Tool")
        $i.Version | Should -Be "2.9.1"
        $i.License | Should -Be "Proprietary"
        $i.Description | Should -Be "The previous release."
    }
    It "fails with AB2001 when the version has no locale manifest" {
        { Get-AlwaysBlueWinGetPackageInfo -PackageIdentifier "Contoso.Tool" -Version "9.9.9" -ManifestPath (Join-Path $script:Fixtures "Contoso.Tool") } | Should -Throw -ErrorId "AB2001*"
    }
    It "reads a named version raw, with no GitHub API call, and caches it" {
        $cache = Join-Path ([System.IO.Path]::GetTempPath()) ("ab-winget-" + [System.Guid]::NewGuid().ToString("N"))
        try {
            InModuleScope AlwaysBlue.Sources.WinGet -Parameters @{ Root = (Join-Path $script:Fixtures "7zip.7zip"); Cache = $cache } {
                param($Root, $Cache)
                $script:calls = [System.Collections.Generic.List[System.String]]::new()
                Mock Invoke-AlwaysBlueWinGetRequest {
                    $script:calls.Add($Uri)
                    $local = Join-Path $Root ("26.05\" + [System.IO.Path]::GetFileName(([System.Uri]$Uri).AbsolutePath))
                    if (Test-Path -LiteralPath $local) { return [PSCustomObject]@{ Status = 200; Content = [System.IO.File]::ReadAllText($local); ETag = $null } }
                    return [PSCustomObject]@{ Status = 404; Content = $null; ETag = $null }
                }
                $i = Get-AlwaysBlueWinGetPackageInfo -PackageIdentifier "7zip.7zip" -Version "26.05" -CachePath $Cache
                $i.PackageName | Should -Be "7-Zip"
                $i.ManifestUrl | Should -Be "https://github.com/microsoft/winget-pkgs/tree/master/manifests/7/7zip/7zip/26.05"
                $script:calls | Where-Object { $_ -like "https://api.github.com/*" } | Should -BeNullOrEmpty
                $script:calls.Count | Should -Be 2
                $script:calls.Clear()
                (Get-AlwaysBlueWinGetPackageInfo -PackageIdentifier "7zip.7zip" -Version "26.05" -CachePath $Cache).Publisher | Should -Be $i.Publisher
                $script:calls.Count | Should -Be 0
            }
        }
        finally { Remove-Item -LiteralPath $cache -Recurse -Force -ErrorAction SilentlyContinue }
    }
}

Describe "Module" {
    It "exports only the documented commands" {
        (Get-Command -Module AlwaysBlue.Sources.WinGet).Name | Sort-Object | Should -Be @("ConvertFrom-AlwaysBlueWinGetYaml", "Get-AlwaysBlueWinGetManifestPath", "Get-AlwaysBlueWinGetPackageInfo", "Get-AlwaysBlueWinGetVersion")
    }
}
