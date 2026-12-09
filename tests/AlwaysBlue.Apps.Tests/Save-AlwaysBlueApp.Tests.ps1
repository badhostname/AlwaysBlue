<#
    .SYNOPSIS
        Pester tests for Save-AlwaysBlueApp using FileDrop objects (no external network needed).
#>
[OutputType()]
[Diagnostics.CodeAnalysis.SuppressMessageAttribute("PSUseDeclaredVarsMoreThanAssignments", "", Justification = "This is OK for the test files.")]
param ()

BeforeAll {
    $ModulePath = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($PSScriptRoot, "..", "..", "modules", "AlwaysBlue.Apps"))
    Import-Module -Name ([System.IO.Path]::Combine($ModulePath, "AlwaysBlue.Apps.psd1")) -Force -ErrorAction "Stop"

    $TestRoot = Join-Path -Path $env:TEMP -ChildPath ("AlwaysBlueApps-Save-" + [System.Guid]::NewGuid().ToString())
    $DropPath = Join-Path -Path $TestRoot -ChildPath "drop"
    New-Item -Path $DropPath -ItemType "Directory" -Force | Out-Null
    Copy-Item -Path (Join-Path -Path $env:SystemRoot -ChildPath "System32\notepad.exe") -Destination $DropPath -Force
    $Source = Get-Item -Path (Join-Path -Path $DropPath -ChildPath "notepad.exe")
    $SourceHash = (Get-FileHash -Path $Source.FullName -Algorithm "SHA256").Hash

    $InputObject = Get-AlwaysBlueApp -Name "FileDrop" -AppParams @{ Path = $DropPath; Filter = "*.exe" }
}

AfterAll {
    Remove-Item -Path $TestRoot -Recurse -Force -ErrorAction "SilentlyContinue"
}

Describe "Save-AlwaysBlueApp" {
    Context "-CustomPath" {
        BeforeAll {
            $OutPath = Join-Path -Path $TestRoot -ChildPath "custom"
            $Saved = $InputObject | Save-AlwaysBlueApp -CustomPath $OutPath -NoProgress
        }

        It "Downloads the file into the custom path" {
            $Saved.FullName | Should -Be (Join-Path -Path $OutPath -ChildPath "notepad.exe")
            $Saved.FullName | Should -Exist
            $Saved.Length | Should -Be $Source.Length
        }

        It "Adds a Sha256 NoteProperty that matches Get-FileHash" {
            $Saved.PSObject.Properties["Sha256"].MemberType | Should -Be "NoteProperty"
            $Saved.Sha256 | Should -Be (Get-FileHash -Path $Saved.FullName -Algorithm "SHA256").Hash
            $Saved.Sha256 | Should -Be $SourceHash
        }

        It "Returns the existing file (with Sha256) when called again without -Force" {
            $Again = $InputObject | Save-AlwaysBlueApp -CustomPath $OutPath -NoProgress
            $Again.FullName | Should -Be $Saved.FullName
            $Again.Sha256 | Should -Be $SourceHash
        }
    }

    Context "-Path" {
        It "Builds a version sub-folder under the path" {
            $OutPath = Join-Path -Path $TestRoot -ChildPath "path"
            $Saved = $InputObject | Save-AlwaysBlueApp -Path $OutPath -NoProgress
            $Saved.FullName | Should -Be (Join-Path -Path (Join-Path -Path $OutPath -ChildPath $InputObject.Version) -ChildPath "notepad.exe")
            $Saved.Sha256 | Should -Be $SourceHash
        }
    }

    Context "SHA256 verification" {
        It "Accepts a lower-case expected hash" {
            $Lower = $InputObject.PSObject.Copy()
            $Lower.Sha256 = $SourceHash.ToLowerInvariant()
            $OutPath = Join-Path -Path $TestRoot -ChildPath "lower"
            $Saved = $Lower | Save-AlwaysBlueApp -CustomPath $OutPath -NoProgress
            $Saved.Sha256 | Should -Be $SourceHash
        }

        It "Throws and deletes the file when the expected Sha256 does not match" {
            $Bad = $InputObject.PSObject.Copy()
            $Bad.Sha256 = "0000000000000000000000000000000000000000000000000000000000000000"
            $OutPath = Join-Path -Path $TestRoot -ChildPath "bad"
            { $Bad | Save-AlwaysBlueApp -CustomPath $OutPath -NoProgress } | Should -Throw -ExpectedMessage "*SHA256 mismatch*"
            Join-Path -Path $OutPath -ChildPath "notepad.exe" | Should -Not -Exist
        }

        It "Still computes Sha256 when the input object has no Sha256 property" {
            $NoHash = [PSCustomObject] @{
                Version  = $InputObject.Version
                URI      = $InputObject.URI
                Filename = $InputObject.Filename
            }
            $OutPath = Join-Path -Path $TestRoot -ChildPath "nohash"
            $Saved = $NoHash | Save-AlwaysBlueApp -CustomPath $OutPath -NoProgress
            $Saved.Sha256 | Should -Be $SourceHash
        }
    }

    Context "Input validation" {
        It "Throws when the input object has no URI" {
            { [PSCustomObject] @{ Version = "1.0" } | Save-AlwaysBlueApp -CustomPath $TestRoot } | Should -Throw
        }
    }

    Context "Temporary file, reuse and progress" {
        It "Downloads to a .part file, moves it into place and reports progress up to 100%" {
            $OutPath = Join-Path -Path $TestRoot -ChildPath "part"
            $Saved = $InputObject | Save-AlwaysBlueApp -CustomPath $OutPath -NoProgress -InformationVariable info
            $Saved.Sha256 | Should -Be $SourceHash
            Get-ChildItem -Path $OutPath -Filter "*.part" | Should -BeNullOrEmpty
            $lines = @($info | ForEach-Object { "$($_.MessageData)" })
            $lines | Where-Object { $_ -like "Downloading notepad.exe: *" } | Should -Not -BeNullOrEmpty
            $lines[-1] | Should -BeLike "*(100%)"
            @($info | Where-Object { $_.Tags -contains "AlwaysBlue.Progress" }).Count | Should -Be $lines.Count
        }

        It "Leaves neither the file nor the .part behind when the download fails" {
            $OutPath = Join-Path -Path $TestRoot -ChildPath "broken"
            InModuleScope AlwaysBlue.Apps -Parameters @{ Item = $InputObject; Out = $OutPath } {
                param($Item, $Out)
                Mock Invoke-AlwaysBlueDownload { [System.IO.File]::WriteAllText($OutFile, "half"); throw "connection reset" }
                { $Item | Save-AlwaysBlueApp -CustomPath $Out -NoProgress } | Should -Throw "*connection reset*"
            }
            Get-ChildItem -Path $OutPath -File | Should -BeNullOrEmpty
        }

        It "Reuses a file whose SHA-256 is the published one, even with -Force" {
            $OutPath = Join-Path -Path $TestRoot -ChildPath "reuse"
            $first = $InputObject | Save-AlwaysBlueApp -CustomPath $OutPath -NoProgress
            InModuleScope AlwaysBlue.Apps -Parameters @{ Item = $InputObject; Out = $OutPath; Hash = $SourceHash } {
                param($Item, $Out, $Hash)
                Mock Invoke-AlwaysBlueDownload { throw "must not download" }
                $again = $Item | Save-AlwaysBlueApp -CustomPath $Out -NoProgress -Force -SkipIfSha256 $Hash -InformationVariable info
                $again.Sha256 | Should -Be $Hash
                "$($info[0].MessageData)" | Should -BeLike "Reusing notepad.exe*"
                Should -Invoke Invoke-AlwaysBlueDownload -Times 0
            }
            (Get-Item $first.FullName).Length | Should -Be (Get-Item $Source.FullName).Length
        }

        It "Downloads again with -Force when the file on disk does not match" {
            $OutPath = Join-Path -Path $TestRoot -ChildPath "stale"
            New-Item -Path $OutPath -ItemType "Directory" -Force | Out-Null
            [System.IO.File]::WriteAllText((Join-Path $OutPath "notepad.exe"), "an older build")
            $Saved = $InputObject | Save-AlwaysBlueApp -CustomPath $OutPath -NoProgress -Force -SkipIfSha256 $SourceHash
            $Saved.Sha256 | Should -Be $SourceHash
        }

        It "Formats the progress line with the size when it is known" {
            InModuleScope AlwaysBlue.Apps {
                Format-AlwaysBlueDownloadProgress -Name "x.msi" -Bytes 4404020 -Total 12582912 | Should -Be "Downloading x.msi: 4.2 of 12.0 MB (35%)"
                Format-AlwaysBlueDownloadProgress -Name "x.msi" -Bytes 1048576 | Should -Be "Downloading x.msi: 1.0 MB"
                Format-AlwaysBlueDownloadProgress -Name "x.msi" -Bytes 20 -Total 10 | Should -BeLike "*(100%)"
            }
        }

        It "Adds the speed and the time left once the speed is known" {
            InModuleScope AlwaysBlue.Apps {
                Format-AlwaysBlueDownloadProgress -Name "x.msi" -Bytes 4404020 -Total 12582912 -BytesPerSecond 3250585 | Should -Be "Downloading x.msi: 4.2 of 12.0 MB, 3.1 MB/s, about 3s left (35%)"
                Format-AlwaysBlueDownloadProgress -Name "x.msi" -Bytes 0 -Total 104857600 -BytesPerSecond 870400 | Should -Be "Downloading x.msi: 0.0 of 100.0 MB, 850 KB/s, about 2m 01s left (0%)"
                Format-AlwaysBlueDownloadProgress -Name "x.msi" -Bytes 1048576 -BytesPerSecond 2097152 | Should -Be "Downloading x.msi: 1.0 MB, 2.0 MB/s"
                Format-AlwaysBlueDownloadProgress -Name "x.msi" -Bytes 1048576 -Total 12582912 -BytesPerSecond -1 | Should -Be "Downloading x.msi: 1.0 of 12.0 MB (8%)"
            }
        }
    }
}
Describe "Save-AlwaysBlueApp file names" {
    It "Names the file after the URL's path, never its query string or fragment" {
        InModuleScope AlwaysBlue.Apps {
            Get-AlwaysBlueUriFileName -Uri "https://zoom.us/client/7.2.5.51704/ZoomInstallerFull.msi?archType=x64" | Should -Be "ZoomInstallerFull.msi"
            Get-AlwaysBlueUriFileName -Uri "https://example.com/dl/setup.exe#latest" | Should -Be "setup.exe"
            Get-AlwaysBlueUriFileName -Uri "https://example.com/dl/My%20App%20Setup.msi" | Should -Be "My App Setup.msi"
            Get-AlwaysBlueUriFileName -Uri "https://example.com/dl/setup.exe" | Should -Be "setup.exe"
            Get-AlwaysBlueUriFileName -Uri "C:\drop\notepad.exe" | Should -Be "notepad.exe"
            Get-AlwaysBlueUriFileName -Uri "\server\share\tool.msi" | Should -Be "tool.msi"
            Get-AlwaysBlueUriFileName -Uri "installer.msi" | Should -Be "installer.msi"
        }
    }

    It "Downloads a URL with a query string to the path's leaf and a .part beside it" {
        $OutPath = Join-Path -Path $TestRoot -ChildPath "query"
        $Item = [PSCustomObject]@{ Version = "7.2.51704"; URI = "https://zoom.us/client/7.2.5.51704/ZoomInstallerFull.msi?archType=x64" }
        $Result = InModuleScope AlwaysBlue.Apps -Parameters @{ Item = $Item; Out = $OutPath } {
            param($Item, $Out)
            Mock Invoke-AlwaysBlueDownload { [System.IO.File]::WriteAllText($OutFile, "msi bytes"); $script:PartSeen = $OutFile }
            $saved = $Item | Save-AlwaysBlueApp -CustomPath $Out -NoProgress
            [PSCustomObject]@{ FullName = $saved.FullName; Part = $script:PartSeen }
        }
        $Result.FullName | Should -Be (Join-Path -Path $OutPath -ChildPath "ZoomInstallerFull.msi")
        $Result.FullName | Should -Exist
        $Result.Part | Should -Be (Join-Path -Path $OutPath -ChildPath "ZoomInstallerFull.msi.part")
        $Result.Part | Should -Not -Exist
    }
}
