BeforeDiscovery {
    $script:Events = @("NewVersion", "Packaged", "Failure", "IntegrityFailure", "ProviderDegraded", "Downgrade", "EvaluationReminder", "RunSummary")
}

BeforeAll {
    . (Join-Path $PSScriptRoot "Fixture.ps1")

    # Every token the shipped templates use, the way AlwaysBlue.Core's NotifyModel fills them.
    function New-SampleModel {
        @{
            App = "7zip"; DisplayName = "7-Zip"; Company = "Igor Pavlov & Co"; Version = "24.09"; DotVersion = "24.09"; PreviousVersion = "24.08"
            Provider = "Get-EvergreenApp"; SourceApp = "7zip"; DiscoveredUtc = "2026-10-26 02:00 UTC"; Uri = "https://www.7-zip.org/a/7z2409-x64.msi"
            Sha256 = "ab" * 32; Signer = "CN=Igor Pavlov"; Size = "1,900,000 bytes"
            DownloadPath = "D:\AB\Work\Downloads\7zip\24.09\7z2409-x64.msi"; BundlePath = "D:\AB\Work\Bundles\7zip\24_09"; PackagePath = "D:\AB\Work\Output\7zip\7-Zip_24_09.intunewin"
            EvaluationGroup = "AB-Eval-7zip"; Intent = "available"; AssignedTo = "tech@corp.example"; EvaluationStatus = "Pending"; EvaluationNotes = ""
            AssignCommand = "AlwaysBlueService evaluate --name 7zip --version 24.09 --assign me"
            Steps = @("Install on a test device", "Open an archive", "Check the file association")
            IntuneApps = @(@{ Tenant = "00000000-0000-0000-0000-000000000001"; Name = "Igor Pavlov 7-Zip 24.09"; Id = "app-1"; Url = "https://intune.microsoft.com/#view/Microsoft_Intune_Apps/SettingsMenu/~/0/appId/app-1" })
            RunId = "20261026-020000-abc123"; Host = "RUNNER01"; Now = "2026-10-26 02:05 UTC"
            Stage = "Acquire"; ErrorCode = "AB3002"; ErrorClass = "Integrity"; Error = "SHA256 mismatch"; ConsecutiveFailures = "3"; QuarantinePath = "D:\AB\State\quarantine"; LogPath = "D:\AB\Logs\AlwaysBlue.log"
            ReportedVersion = "24.07"; CurrentVersion = "24.09"; Reason = "'24.07' is lower than the recorded 24.09"
            DaysPending = "8"; NotifiedUtc = "2026-10-18 02:00 UTC"
            StartedUtc = "2026-10-26 02:00 UTC"; EndedUtc = "2026-10-26 02:05 UTC"; Duration = "00:05:00"; DryRun = "no"; Total = "3"; Succeeded = "1"; NothingNew = "1"; Failed = "1"; Skipped = "0"
            Apps = @(@{ Name = "7zip"; Outcome = "Succeeded"; Version = "24.09"; Detail = "24.09" }, @{ Name = "Chrome"; Outcome = "Failed"; Version = ""; Detail = "Discover [AB2003] boom" })
            Updated = @(@{ Name = "7zip"; Outcome = "Succeeded"; Version = "24.09"; Detail = "24.09" })
            Failures = @(@{ Name = "Chrome"; Outcome = "Failed"; Version = ""; Detail = "Discover [AB2003] boom" })
            Notes = @("Catalog entry 'Broken' skipped: invalid")
            FatalError = ""; User = "svc-alwaysblue"
        }
    }

    $script:Smtp = @{ Host = "smtp.test.invalid"; Port = 25; UseStartTls = $true; From = "alwaysblue@test.invalid"; Credential = $null }
}

Describe "Send-AlwaysBlueNotification rendering" {
    It "renders <_> from the module templates with no token left over, and never sends in preview" -ForEach $script:Events {
        Mock Send-AlwaysBlueMailMessage -ModuleName "AlwaysBlue.Pipeline" { }
        $r = Send-AlwaysBlueNotification -Event $_ -Model (New-SampleModel) -To "tech@test.invalid" -Smtp $script:Smtp -Preview 6>$null
        $r.Status | Should -Be "Succeeded"
        $r.Event | Should -Be $_
        $r.Sent | Should -BeFalse
        $r.Preview | Should -BeTrue
        $r.Subject | Should -Match "^\[AlwaysBlue\] "
        $r.Subject | Should -Not -Match "\{\{"
        $r.HtmlBody | Should -Match "<html"
        $r.HtmlBody | Should -Not -Match "\{\{"
        $r.TextBody | Should -Not -Match "<html"
        $r.TextBody | Should -Not -Match "\{\{"
        $r.TextBody.Length | Should -BeGreaterThan 100
        Should -Invoke Send-AlwaysBlueMailMessage -ModuleName "AlwaysBlue.Pipeline" -Times 0
    }

    It "tells the technician everything in NewVersion: facts, admin-center link, bundle, checklist, assign command" {
        $r = Send-AlwaysBlueNotification -Event NewVersion -Model (New-SampleModel) -To "tech@test.invalid" -Preview 6>$null
        $r.Subject | Should -Be "[AlwaysBlue] 7-Zip 24.09 is ready for evaluation"
        foreach ($body in @($r.HtmlBody, $r.TextBody)) {
            $body | Should -Match "24\.08"
            $body | Should -Match "https://intune\.microsoft\.com/#view/Microsoft_Intune_Apps/SettingsMenu/~/0/appId/app-1"
            $body | Should -Match ([regex]::Escape("D:\AB\Work\Bundles\7zip\24_09"))
            $body | Should -Match "Install on a test device"
            $body | Should -Match "Check the file association"
            $body | Should -Match "AlwaysBlueService evaluate --name 7zip --version 24\.09 --assign me"
            $body | Should -Match "AB-Eval-7zip"
            $body | Should -Match "CN=Igor Pavlov"
        }
        # Values are HTML-encoded in the HTML body only.
        $r.HtmlBody | Should -Match "Igor Pavlov &amp; Co"
        $r.TextBody | Should -Match "Igor Pavlov & Co"
    }

    It "keeps an unknown token literal, renders an empty list as nothing, and reads .NET dictionaries and lists from the orchestrator" {
        $root = New-TempRoot
        try {
            $utf8 = [System.Text.UTF8Encoding]::new($false)
            [System.IO.File]::WriteAllText((Join-Path $root "Packaged.subject.txt"), "S {{DisplayName}} {{Mystery}}", $utf8)
            [System.IO.File]::WriteAllText((Join-Path $root "Packaged.html"), "<p>{{#each IntuneApps}}[{{Name}}|{{Id}}|{{DisplayName}}]{{/each}}</p><ul>{{#each Steps}}<li>{{.}}</li>{{/each}}</ul>{{#each Nothing}}never{{/each}}", $utf8)
            [System.IO.File]::WriteAllText((Join-Path $root "Packaged.txt"), "{{#each Steps}}- {{.}}`n{{/each}}", $utf8)
            $model = [System.Collections.Generic.Dictionary[System.String, System.Object]]::new([System.StringComparer]::OrdinalIgnoreCase)
            $model["DisplayName"] = "7-Zip"
            $apps = [System.Collections.Generic.List[System.Object]]::new()
            $app = [System.Collections.Generic.Dictionary[System.String, System.Object]]::new([System.StringComparer]::OrdinalIgnoreCase)
            $app["Name"] = "7-Zip 24.09"; $app["Id"] = "app-1"
            $apps.Add($app)
            $model["IntuneApps"] = $apps
            $model["Steps"] = [System.Collections.Generic.List[System.String]]@("one", "two")
            $model["Nothing"] = [System.Collections.Generic.List[System.String]]::new()
            $r = Send-AlwaysBlueNotification -Event Packaged -Model $model -To "a@test.invalid" -TemplatesPath $root -Preview 6>$null
            $r.Subject | Should -Be "S 7-Zip {{Mystery}}"
            $r.HtmlBody | Should -Be "<p>[7-Zip 24.09|app-1|7-Zip]</p><ul><li>one</li><li>two</li></ul>"
            $r.TextBody | Should -Be "- one`n- two`n"
        }
        finally { Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue }
    }

    It "takes a template from the override folder file by file, the rest from the module" {
        $root = New-TempRoot
        try {
            [System.IO.File]::WriteAllText((Join-Path $root "NewVersion.subject.txt"), "Subject: Custom {{DisplayName}} {{Version}}", [System.Text.UTF8Encoding]::new($false))
            $r = Send-AlwaysBlueNotification -Event NewVersion -Model (New-SampleModel) -To "a@test.invalid" -TemplatesPath $root -Preview 6>$null
            $r.Subject | Should -Be "Custom 7-Zip 24.09"
            $r.HtmlBody | Should -Match "Evaluation checklist"
            $r.TextBody | Should -Match "Evaluation checklist"
        }
        finally { Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue }
    }

    It "fails with AB4009 when a template is missing from the module and the override folder" {
        Mock Get-AlwaysBlueMailTemplatePath -ModuleName "AlwaysBlue.Pipeline" -ParameterFilter { $Kind -eq "txt" } { $null }
        { Send-AlwaysBlueNotification -Event Failure -Model (New-SampleModel) -To "a@test.invalid" -Preview } | Should -Throw -ErrorId "AB4009*"
    }
}

Describe "Send-AlwaysBlueNotification sending" {
    It "skips without sending when there is nobody to tell" {
        Mock Send-AlwaysBlueMailMessage -ModuleName "AlwaysBlue.Pipeline" { }
        $r = Send-AlwaysBlueNotification -Event RunSummary -Model (New-SampleModel) -To @() -Smtp $script:Smtp 6>$null
        $r.Status | Should -Be "Skipped"
        $r.Sent | Should -BeFalse
        $r.Subject | Should -Match "^\[AlwaysBlue\] Run"
        Should -Invoke Send-AlwaysBlueMailMessage -ModuleName "AlwaysBlue.Pipeline" -Times 0
    }

    It "sends one multipart message through the transport with the SMTP settings and deduplicated recipients" {
        Mock Send-AlwaysBlueMailMessage -ModuleName "AlwaysBlue.Pipeline" { }
        $r = Send-AlwaysBlueNotification -Event Failure -Model (New-SampleModel) -To @("a@test.invalid", " a@test.invalid ", "b@test.invalid", "") -Smtp $script:Smtp 6>$null
        $r.Status | Should -Be "Succeeded"
        $r.Sent | Should -BeTrue
        $r.Preview | Should -BeFalse
        $r.To | Should -Be @("a@test.invalid", "b@test.invalid")
        $r.From | Should -Be "alwaysblue@test.invalid"
        Should -Invoke Send-AlwaysBlueMailMessage -ModuleName "AlwaysBlue.Pipeline" -Times 1 -ParameterFilter {
            $Smtp["Host"] -eq "smtp.test.invalid" -and $From -eq "alwaysblue@test.invalid" -and $To.Count -eq 2 -and $Subject -like "*Acquire failed*" -and $HtmlBody -like "*<html*" -and $TextBody -notlike "*<html*"
        }
    }

    It "maps an SMTP failure to AB1004 and keeps the server's message" {
        Mock Send-AlwaysBlueMailMessage -ModuleName "AlwaysBlue.Pipeline" { throw [System.Net.Mail.SmtpException]::new([System.Net.Mail.SmtpStatusCode]::MailboxUnavailable, "5.1.1 User unknown") }
        { Send-AlwaysBlueNotification -Event Failure -Model (New-SampleModel) -To "a@test.invalid" -Smtp $script:Smtp 6>$null } | Should -Throw -ErrorId "AB1004*"
        try { Send-AlwaysBlueNotification -Event Failure -Model (New-SampleModel) -To "a@test.invalid" -Smtp $script:Smtp 6>$null }
        catch { $_.Exception.Message | Should -Match "User unknown" }
    }

    It "refuses to send without Smtp.Host or Smtp.From (AB9001), but previews fine without them" {
        Mock Send-AlwaysBlueMailMessage -ModuleName "AlwaysBlue.Pipeline" { }
        { Send-AlwaysBlueNotification -Event Failure -Model (New-SampleModel) -To "a@test.invalid" 6>$null } | Should -Throw -ErrorId "AB9001*"
        { Send-AlwaysBlueNotification -Event Failure -Model (New-SampleModel) -To "a@test.invalid" -Smtp @{ Host = "smtp.test.invalid" } 6>$null } | Should -Throw -ErrorId "AB9001*"
        (Send-AlwaysBlueNotification -Event Failure -Model (New-SampleModel) -To "a@test.invalid" -Preview 6>$null).Status | Should -Be "Succeeded"
        Should -Invoke Send-AlwaysBlueMailMessage -ModuleName "AlwaysBlue.Pipeline" -Times 0
    }
}
