BeforeAll {
    $script:Fixtures = Join-Path -Path $PSScriptRoot -ChildPath "Fixtures\Chocolatey"
    Add-Type -AssemblyName "System.IO.Compression"

    # A nupkg in memory: a zip of the given files (path in the package -> text, or $null for an empty installer).
    function New-TestNupkg {
        param([System.Collections.IDictionary] $Files)
        $ms = [System.IO.MemoryStream]::new()
        $zip = [System.IO.Compression.ZipArchive]::new($ms, [System.IO.Compression.ZipArchiveMode]::Create, $true)
        foreach ($k in $Files.Keys) {
            $entry = $zip.CreateEntry($k)
            $s = $entry.Open()
            if ($null -ne $Files[$k]) { $b = [System.Text.Encoding]::UTF8.GetBytes([System.String]$Files[$k]); $s.Write($b, 0, $b.Length) }
            $s.Dispose()
        }
        $zip.Dispose()
        , $ms.ToArray()
    }

    # The files of a saved fixture version, as New-TestNupkg takes them.
    function Get-FixtureFiles {
        param([System.String] $Folder)
        $root = (Resolve-Path -LiteralPath $Folder).ProviderPath.TrimEnd('\') + '\'
        $files = [ordered]@{}
        foreach ($f in Get-ChildItem -LiteralPath $Folder -Recurse -File) {
            $rel = $f.FullName.Substring($root.Length).Replace('\', '/')
            $files[$rel] = if ($f.Length -gt 0) { [System.IO.File]::ReadAllText($f.FullName) } else { $null }
        }
        $files
    }

    function Get-Sha512 {
        param([System.Byte[]] $Bytes)
        $h = [System.Security.Cryptography.SHA512]::Create()
        try { [System.Convert]::ToBase64String($h.ComputeHash($Bytes)) } finally { $h.Dispose() }
    }

    # A minimal feed answer with one entry per version.
    function New-TestFeed {
        param([System.String] $Id, [System.Object[]] $Entries)
        $items = foreach ($e in $Entries) {
            $pre = if ($e.Pre) { "true" } else { "false" }
            $approved = if ($e.Unapproved) { "false" } else { "true" }
            $status = if ($e.Unapproved) { "Submitted" } else { "Approved" }
            @"
  <entry>
    <title type="text">$Id</title>
    <author><name>Vendor Inc.</name></author>
    <content type="application/zip" src="https://feed.example/api/v2/package/$Id/$($e.Version)" />
    <m:properties>
      <d:Version>$($e.Version)</d:Version>
      <d:Title>$Id app</d:Title>
      <d:Published m:type="Edm.DateTime">2026-10-0$($e.Day)T10:00:00</d:Published>
      <d:PackageHash>$($e.Hash)</d:PackageHash>
      <d:PackageHashAlgorithm>SHA512</d:PackageHashAlgorithm>
      <d:GalleryDetailsUrl>https://feed.example/packages/$Id/$($e.Version)</d:GalleryDetailsUrl>
      <d:IsPrerelease m:type="Edm.Boolean">$pre</d:IsPrerelease>
      <d:IsApproved m:type="Edm.Boolean">$approved</d:IsApproved>
      <d:PackageStatus>$status</d:PackageStatus>
      <d:Copyright m:null="true"></d:Copyright>
    </m:properties>
  </entry>
"@
        }
        @"
<?xml version="1.0" encoding="utf-8" standalone="yes"?>
<feed xmlns:d="http://schemas.microsoft.com/ado/2007/08/dataservices" xmlns:m="http://schemas.microsoft.com/ado/2007/08/dataservices/metadata" xmlns="http://www.w3.org/2005/Atom">
$($items -join "`n")
</feed>
"@
    }
}

Describe "ConvertFrom-AlwaysBlueChocolateyScript" {
    It "reads the argument hashtable of the saved Google Chrome script" {
        $text = [System.IO.File]::ReadAllText((Join-Path $script:Fixtures "GoogleChrome\157.0.8103.15\tools\chocolateyInstall.ps1"))
        $s = ConvertFrom-AlwaysBlueChocolateyScript -Script $text -Version "157.0.8103.15" -PackageId "GoogleChrome"
        $s.Command | Should -Be "Install-ChocolateyPackage"
        $s.FileType | Should -Be "msi"
        $s.Downloads.Count | Should -Be 2
        $s.Downloads[0].Architecture | Should -Be "x86"
        $s.Downloads[1].Architecture | Should -Be "x64"
        $s.Downloads[1].Url | Should -BeExactly "https://dl.google.com/dl/chrome/install/googlechromestandaloneenterprise64.msi"
        $s.Downloads[1].Checksum | Should -Be "a31bd8a4746069a128bf3beefdaa246c792af5f15bbf06af0259abc895c9609b"
        $s.Downloads[1].ChecksumType | Should -Be "sha256"
        # The silent arguments name $env:TEMP, known only at install time.
        $s.SilentArgs | Should -BeNullOrEmpty
        $s.Unresolved | Should -Contain "silentargs"
    }
    It "names the embedded installers by their file, whatever folder variable holds them" {
        $text = [System.IO.File]::ReadAllText((Join-Path $script:Fixtures "notepadplusplus.install\8.9.8.1\tools\chocolateyInstall.ps1"))
        $s = ConvertFrom-AlwaysBlueChocolateyScript -Script $text -Version "8.9.8.1"
        $s.Downloads.Count | Should -Be 0
        $s.SilentArgs | Should -BeExactly "/S"
        ($s.EmbeddedFiles | ForEach-Object { "$($_.Architecture)=$($_.Name)" }) | Should -Be @("x86=npp.8.9.8.1.Installer.exe", "x64=npp.8.9.8.1.Installer.x64.exe")
    }
    It "reads positional and named arguments, variables and the package version, and never guesses a computed value" {
        $text = @'
$ErrorActionPreference = 'Stop'
$url = "https://vendor.example/app-$env:ChocolateyPackageVersion.msi"
$checksum = 'ABABABABABABABABABABABABABABABABABABABABABABABABABABABABABABABAB'
$computed = 'AB' * 32
$sa = '/qn'
$sa += ' REBOOT=0'
Install-ChocolateyPackage 'app' 'msi' $sa $url -Url64bit "https://vendor.example/app-${env:ChocolateyPackageVersion}-x64.msi" -Checksum64 (Get-Content x.txt)
'@
        $s = ConvertFrom-AlwaysBlueChocolateyScript -Script $text -Version "2.1.0"
        $s.Downloads.Count | Should -Be 2
        $s.Downloads[0].Url | Should -BeExactly "https://vendor.example/app-2.1.0.msi"
        $s.Downloads[0].Checksum | Should -Be ("AB" * 32)
        $s.Downloads[1].Url | Should -BeExactly "https://vendor.example/app-2.1.0-x64.msi"
        $s.Downloads[1].Checksum | Should -BeNullOrEmpty
        $s.FileType | Should -Be "msi"
        $s.SilentArgs | Should -BeNullOrEmpty
        $s.Unresolved | Should -Contain "silentargs"
        $s.Unresolved | Should -Contain "checksum64"
    }
    It "reads nothing from a script that is not Chocolatey's, and does not run it" {
        $marker = Join-Path $TestDrive "ran.txt"
        $s = ConvertFrom-AlwaysBlueChocolateyScript -Script "Set-Content -Path '$marker' -Value x; Write-Host hello"
        $s.Downloads.Count | Should -Be 0
        $s.EmbeddedFiles.Count | Should -Be 0
        Test-Path $marker | Should -BeFalse
    }
}

Describe "ConvertFrom-AlwaysBlueChocolateyVerification" {
    It "reads the vendor URLs and checksums of the saved 7-Zip notes" {
        $text = [System.IO.File]::ReadAllText((Join-Path $script:Fixtures "7zip.install\26.5.0\legal\VERIFICATION.txt"))
        $v = @(ConvertFrom-AlwaysBlueChocolateyVerification -Text $text)
        $v.Count | Should -Be 2
        $v[0].Architecture | Should -Be "x86"
        $v[0].Url | Should -BeExactly "https://github.com/ip7z/7zip/releases/download/26.05/7z2605.exe"
        $v[0].Checksum | Should -Be "6435A470FE7C4769962DBED8A60C641EE21401C833CED06077C80E33E7845A5E"
        $v[1].Architecture | Should -Be "x64"
        $v[1].ChecksumType | Should -Be "sha256"
    }
    It "leaves out licence links and returns nothing for free text" {
        @(ConvertFrom-AlwaysBlueChocolateyVerification -Text "The licence is at <https://vendor.example/license.txt> and <https://vendor.example/>.").Count | Should -Be 0
        @(ConvertFrom-AlwaysBlueChocolateyVerification -Text "Ask the vendor.").Count | Should -Be 0
    }
}

Describe "Get-AlwaysBlueChocolateyVersion from saved packages" {
    It "returns Evergreen-shaped objects for a package that downloads from the vendor" {
        $all = @(Get-AlwaysBlueChocolateyVersion -PackageId GoogleChrome -FeedPath (Join-Path $script:Fixtures "GoogleChrome"))
        $all.Count | Should -Be 6
        ($all | Select-Object -ExpandProperty Version -Unique) | Should -Be @("157.0.8103.15", "156.0.8078.48", "156.0.8078.36")
        $x64 = $all | Where-Object { $_.Version -eq "157.0.8103.15" -and $_.Architecture -eq "x64" }
        $x64.Type | Should -Be "msi"
        $x64.Sha256 | Should -Match '^[0-9a-f]{64}$'
        $x64.InstallerSource | Should -Be "Script"
        $x64.Heuristic | Should -BeTrue
        $x64.Date | Should -Be "2026-10-23"
        $x64.Publisher | Should -Be "Google LLC."
        $x64.PackageIdentifier | Should -Be "GoogleChrome"
        $x64.ManifestUrl | Should -Be "https://community.chocolatey.org/packages/GoogleChrome/157.0.8103.15"
        $x64.Source | Should -Be "Chocolatey"
    }
    It "names a file for a URL without an extension" {
        $vs = @(Get-AlwaysBlueChocolateyVersion -PackageId vscode.install -FeedPath (Join-Path $script:Fixtures "vscode.install") -VersionCount 1)
        $vs.Count | Should -Be 1
        $vs[0].URI | Should -BeExactly "https://update.code.visualstudio.com/1.143.1/win32-x64/stable"
        $vs[0].FileName | Should -Be "vscode.install-1.143.1-x64.exe"
        $vs[0].Type | Should -Be "exe"
    }
    It "takes the vendor's download from VERIFICATION.txt when the installer is embedded" {
        $zip = @(Get-AlwaysBlueChocolateyVersion -PackageId 7zip.install -FeedPath (Join-Path $script:Fixtures "7zip.install") -VersionCount 2)
        $zip.Count | Should -Be 4
        $zip[1].InstallerSource | Should -Be "Verification"
        $zip[1].URI | Should -BeExactly "https://github.com/ip7z/7zip/releases/download/26.05/7z2605-x64.exe"
        $zip[1].Sha256 | Should -Be "fd99e86f57d8f429ef5ed045bf98315af962e2309b0f1ba87a147a44c71647d0"
        $zip[1].SilentArgs | Should -BeExactly "/S"
        $zip[2].Version | Should -Be "26.4.0"
    }
    It "lets Select-AlwaysBlueCandidate pick the x64 MSI" {
        $pick = Get-AlwaysBlueChocolateyVersion -PackageId GoogleChrome -FeedPath (Join-Path $script:Fixtures "GoogleChrome") |
            Select-AlwaysBlueCandidate -Select @{ Architecture = "x64"; Type = "msi" }
        $pick.Candidate.Version | Should -Be "157.0.8103.15"
        $pick.Candidate.URI | Should -Match "enterprise64\.msi$"
        # With a minimum release age, the versions published days ago give way to the newest old enough (Date is the publication day).
        (Get-AlwaysBlueChocolateyVersion -PackageId GoogleChrome -FeedPath (Join-Path $script:Fixtures "GoogleChrome") |
            Select-AlwaysBlueCandidate -Select @{ Architecture = "x64" } -MinReleaseAgeDays 7 -Now ([datetime]"2026-10-25")).Candidate.Version | Should -Be "156.0.8078.36"
    }
    It "fails on a metapackage and names the package to use" {
        { Get-AlwaysBlueChocolateyVersion -PackageId vlc -FeedPath (Join-Path $script:Fixtures "vlc") } |
            Should -Throw -ErrorId "AB2001" -ExpectedMessage "*vlc.install*"
    }
}

Describe "Get-AlwaysBlueChocolateyVersion over the network (mocked)" {
    BeforeAll {
        $script:cache = Join-Path $TestDrive "cache"
        $files = Get-FixtureFiles -Folder (Join-Path $script:Fixtures "notepadplusplus.install\8.9.8.1")
        $script:nppBytes = New-TestNupkg -Files $files
        $script:nppFeed = New-TestFeed -Id "notepadplusplus.install" -Entries @(
            @{ Version = "8.9.9-beta"; Day = 9; Hash = "x"; Pre = $true }
            @{ Version = "8.9.9"; Day = 8; Hash = "x"; Unapproved = $true }
            @{ Version = "8.9.8.1"; Day = 7; Hash = (Get-Sha512 $script:nppBytes) }
        )
    }
    It "reads the newest approved release, checks the package hash and caches what it read" {
        InModuleScope AlwaysBlue.Sources.Chocolatey -Parameters @{ Feed = $script:nppFeed; Bytes = $script:nppBytes; Cache = $script:cache } {
            param($Feed, $Bytes, $Cache)
            Mock Invoke-AlwaysBlueChocolateyRequest -MockWith { [PSCustomObject]@{ Status = 200; Content = $Feed; Bytes = $null } } -ParameterFilter { -not $Binary }
            Mock Invoke-AlwaysBlueChocolateyRequest -MockWith { [PSCustomObject]@{ Status = 200; Content = $null; Bytes = $Bytes } } -ParameterFilter { $Binary }
            $all = @(Get-AlwaysBlueChocolateyVersion -PackageId notepadplusplus.install -Source "https://feed.example/api/v2" -CachePath $Cache)
            $all.Count | Should -Be 2
            $all[0].Version | Should -Be "8.9.8.1"
            $all[1].URI | Should -Match "npp\.8\.9\.8\.1\.Installer\.x64\.exe$"
            Should -Invoke Invoke-AlwaysBlueChocolateyRequest -Times 1 -Exactly -ParameterFilter { $Uri -like "*FindPackagesById()?id='notepadplusplus.install'*orderby=Published*" }
            Should -Invoke Invoke-AlwaysBlueChocolateyRequest -Times 1 -Exactly -ParameterFilter { $Binary -and $Uri -eq "https://feed.example/api/v2/package/notepadplusplus.install/8.9.8.1" }
            Test-Path (Join-Path $Cache "notepadplusplus.install\8.9.8.1.json") | Should -BeTrue

            # The second check reads the package from the cache.
            $again = @(Get-AlwaysBlueChocolateyVersion -PackageId notepadplusplus.install -Source "https://feed.example/api/v2" -CachePath $Cache)
            $again.Count | Should -Be 2
            Should -Invoke Invoke-AlwaysBlueChocolateyRequest -Times 1 -Exactly -ParameterFilter { $Binary }
        }
    }
    It "refuses a package whose bytes do not match the feed's hash" {
        InModuleScope AlwaysBlue.Sources.Chocolatey -Parameters @{ Bytes = $script:nppBytes; Feed = (New-TestFeed -Id "npp" -Entries @(@{ Version = "1.0.0"; Day = 1; Hash = "bm90IHRoZSBoYXNo" })) } {
            param($Feed, $Bytes)
            Mock Invoke-AlwaysBlueChocolateyRequest -MockWith { [PSCustomObject]@{ Status = 200; Content = $Feed; Bytes = $null } } -ParameterFilter { -not $Binary }
            Mock Invoke-AlwaysBlueChocolateyRequest -MockWith { [PSCustomObject]@{ Status = 200; Content = $null; Bytes = $Bytes } } -ParameterFilter { $Binary }
            { Get-AlwaysBlueChocolateyVersion -PackageId npp -CachePath (Join-Path $TestDrive "c2") } | Should -Throw -ErrorId "AB3002"
        }
    }
    It "says when there is no such package" {
        InModuleScope AlwaysBlue.Sources.Chocolatey -Parameters @{ Feed = (New-TestFeed -Id "x" -Entries @()) } {
            param($Feed)
            Mock Invoke-AlwaysBlueChocolateyRequest -MockWith { [PSCustomObject]@{ Status = 200; Content = $Feed; Bytes = $null } }
            { Get-AlwaysBlueChocolateyVersion -PackageId nosuch } | Should -Throw -ErrorId "AB2001" -ExpectedMessage "*no Chocolatey package nosuch*"
        }
    }
    It "falls back to the nupkg when only the embedded installer can be found" {
        $bytes = New-TestNupkg -Files ([ordered]@{
                "tools/chocolateyInstall.ps1" = "`$f = Get-Item `"`$toolsDir\*.msi`"`nInstall-ChocolateyInstallPackage -PackageName app -FileType msi -File `$f"
                "tools/App-1.2.0-x64.msi"     = $null
                "app.nuspec"                  = "<package><metadata><id>app</id></metadata></package>"
            })
        $feed = New-TestFeed -Id "app" -Entries @(@{ Version = "1.2.0"; Day = 1; Hash = (Get-Sha512 $bytes) })
        InModuleScope AlwaysBlue.Sources.Chocolatey -Parameters @{ Feed = $feed; Bytes = $bytes } {
            param($Feed, $Bytes)
            Mock Invoke-AlwaysBlueChocolateyRequest -MockWith { [PSCustomObject]@{ Status = 200; Content = $Feed; Bytes = $null } } -ParameterFilter { -not $Binary }
            Mock Invoke-AlwaysBlueChocolateyRequest -MockWith { [PSCustomObject]@{ Status = 200; Content = $null; Bytes = $Bytes } } -ParameterFilter { $Binary }
            $o = @(Get-AlwaysBlueChocolateyVersion -PackageId app -CachePath (Join-Path $TestDrive "c3"))
            $o.Count | Should -Be 1
            $o[0].Type | Should -Be "nupkg"
            $o[0].InstallerSource | Should -Be "Package"
            $o[0].Heuristic | Should -BeFalse
            $o[0].EmbeddedFile | Should -Be "tools/App-1.2.0-x64.msi"
            $o[0].Architecture | Should -Be "x64"
            $o[0].InstallerType | Should -Be "msi"
            $o[0].FileName | Should -Be "app.1.2.0.nupkg"
            $sha = [System.Security.Cryptography.SHA256]::Create()
            $o[0].Sha256 | Should -Be ([System.BitConverter]::ToString($sha.ComputeHash($Bytes)).Replace("-", "").ToLowerInvariant())
            $sha.Dispose()
        }
    }
    It "fails with the reason when the script works out its download at install time and nothing is embedded" {
        $bytes = New-TestNupkg -Files ([ordered]@{
                "tools/chocolateyInstall.ps1" = "`$build = Get-Build`n`$packageArgs = @{ url = `$build.Url; checksum = `$build.Checksum; fileType = 'exe' }`nInstall-ChocolateyPackage @packageArgs"
                "app.nuspec"                  = "<package><metadata><id>app</id></metadata></package>"
            })
        $feed = New-TestFeed -Id "app" -Entries @(@{ Version = "158.0"; Day = 1; Hash = (Get-Sha512 $bytes) })
        InModuleScope AlwaysBlue.Sources.Chocolatey -Parameters @{ Feed = $feed; Bytes = $bytes } {
            param($Feed, $Bytes)
            Mock Invoke-AlwaysBlueChocolateyRequest -MockWith { [PSCustomObject]@{ Status = 200; Content = $Feed; Bytes = $null } } -ParameterFilter { -not $Binary }
            Mock Invoke-AlwaysBlueChocolateyRequest -MockWith { [PSCustomObject]@{ Status = 200; Content = $null; Bytes = $Bytes } } -ParameterFilter { $Binary }
            { Get-AlwaysBlueChocolateyVersion -PackageId app -CachePath (Join-Path $TestDrive "c4") } |
                Should -Throw -ErrorId "AB2001" -ExpectedMessage "*works out url, checksum when it runs*winget or Evergreen*"
        }
    }
}

Describe "Version order" {
    It "sorts by number, and a release after its pre-release" {
        InModuleScope AlwaysBlue.Sources.Chocolatey {
            $v = @("26.9.0", "26.10.0", "26.10.0-beta2", "3.0.21", "26.10")
            ($v | Sort-Object -Property @{ Expression = { Get-AlwaysBlueChocolateySortKey -Version $_ } } -Descending) |
                Should -Be @("26.10.0", "26.10", "26.10.0-beta2", "26.9.0", "3.0.21")
        }
    }
}

Describe "Chocolatey module" {
    It "exports only the documented commands" {
        (Get-Command -Module AlwaysBlue.Sources.Chocolatey).Name | Sort-Object |
            Should -Be @("ConvertFrom-AlwaysBlueChocolateyScript", "ConvertFrom-AlwaysBlueChocolateyVerification", "Get-AlwaysBlueChocolateyVersion")
    }
}
