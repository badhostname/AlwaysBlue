function Send-AlwaysBlueNotification {
    <#
        .SYNOPSIS
            Renders one notification event from its mail templates and sends it (or, with -Preview, only renders it).

        .DESCRIPTION
            Templates live in the module's Templates\Mail folder, three files per event:
              <Event>.subject.txt   one line, the subject
              <Event>.html          the HTML body (values HTML-encoded on the way in)
              <Event>.txt           the plain-text body
            A -TemplatesPath folder overrides them file by file: an event whose .html is in the override folder and whose
            .txt is not takes the .html from there and the .txt from the module. A template missing from both is AB4009.

            Templates use {{Token}} for a model value (case-insensitive; an unknown token stays literal so a typo is
            visible) and {{#each List}}...{{/each}} once per item of a list, where {{.}} is the item (a string) and
            {{Prop}} an item's key, falling back to the model. Blocks do not nest. The orchestrator builds the model
            (AlwaysBlue.Core NotifyModel); by hand, any hashtable works. Tokens the shipped templates use:
              every app event      App, DisplayName, Company, Version, PreviousVersion, Provider, SourceApp, DiscoveredUtc,
                                   Sha256, Signer, Size, DownloadPath, BundlePath, PackagePath, EvaluationGroup, Intent,
                                   AssignedTo, AssignCommand, Steps (list), IntuneApps (list: Tenant, Name, Id, Url),
                                   RunId, Host, Now
              Failure, IntegrityFailure, ProviderDegraded   + Stage, ErrorCode, Error, ConsecutiveFailures, QuarantinePath, LogPath
              Downgrade            + ReportedVersion, CurrentVersion, Reason
              EvaluationReminder   + DaysPending, NotifiedUtc, EvaluationStatus, EvaluationNotes
              RunSummary           RunId, Host, StartedUtc, EndedUtc, Duration, DryRun, Total, Succeeded, NothingNew, Failed,
                                   Skipped, Apps / Updated / Failures (lists: Name, Outcome, Version, Detail), Notes (list)

            Transport (Channel Mail, the only one yet): System.Net.Mail.SmtpClient with Smtp.Host, Smtp.Port (25),
            Smtp.UseStartTls (EnableSsl), Smtp.From, and Smtp.Credential (a PSCredential, or $null for an anonymous
            relay); the message is multipart, text and HTML. An SMTP failure is AB1004 with the server's message.

            The result (AlwaysBlue.Result): Event, Channel, Subject, To, From, Sent, Preview, HtmlBody, TextBody.
            No recipients is a Skipped result, not an error. -Preview renders and returns Sent = $false.

        .EXAMPLE
            Send-AlwaysBlueNotification -Event NewVersion -Model @{ DisplayName = "7-Zip"; Version = "24.09" } -To tech@corp.example -Preview

        .EXAMPLE
            Send-AlwaysBlueNotification -Event RunSummary -Model $model -To owners@corp.example -Smtp @{ Host = "smtp.corp.example"; Port = 587; UseStartTls = $true; From = "alwaysblue@corp.example"; Credential = $cred }
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [ValidateSet("NewVersion", "Packaged", "Failure", "IntegrityFailure", "ProviderDegraded", "Downgrade", "EvaluationReminder", "RunSummary")]
        [System.String] $Event,

        [Parameter(Mandatory = $true)]
        [System.Collections.IDictionary] $Model,

        [Parameter(Mandatory = $false)]
        [AllowNull()]
        [AllowEmptyCollection()]
        [System.String[]] $To,

        [Parameter(Mandatory = $false)]
        [System.Collections.IDictionary] $Smtp,

        [Parameter(Mandatory = $false)]
        [System.String] $TemplatesPath,

        [Parameter(Mandatory = $false)]
        [ValidateSet("Mail")]
        [System.String] $Channel = "Mail",

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter] $Preview
    )

    $recipients = [System.String[]]@(@($To) | Where-Object { -not [System.String]::IsNullOrWhiteSpace($_) } | ForEach-Object { $_.Trim() } | Select-Object -Unique)

    $templates = @{}
    foreach ($kind in @("subject.txt", "html", "txt")) {
        $path = Get-AlwaysBlueMailTemplatePath -Event $Event -Kind $kind -TemplatesPath $TemplatesPath
        if ($null -eq $path) {
            $where = if ($TemplatesPath) { "$TemplatesPath or the module's Templates\Mail" } else { "the module's Templates\Mail" }
            $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB4009" -Message "Mail template $Event.$kind not found in $where" -Category "ObjectNotFound" -TargetObject $Event))
        }
        $templates[$kind] = [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8)
    }

    $subjectLines = @((Expand-AlwaysBlueMailTemplate -Template $templates["subject.txt"] -Model $Model) -split "`r?`n" | Where-Object { -not [System.String]::IsNullOrWhiteSpace($_) })
    $subject = if ($subjectLines.Count -gt 0) { $subjectLines[0].Trim() -replace "^Subject:\s*", "" } else { "[AlwaysBlue] $Event" }
    $html = Expand-AlwaysBlueMailTemplate -Template $templates["html"] -Model $Model -Html
    $text = Expand-AlwaysBlueMailTemplate -Template $templates["txt"] -Model $Model

    $from = if ($null -ne $Smtp -and $null -ne $Smtp["From"]) { [System.String]$Smtp["From"] } else { "" }
    $properties = @{
        Event    = $Event
        Channel  = $Channel
        Subject  = $subject
        To       = $recipients
        From     = $from
        Sent     = $false
        Preview  = [System.Boolean]$Preview
        HtmlBody = $html
        TextBody = $text
    }

    if ($recipients.Count -eq 0) {
        Write-AlwaysBlueLog -Message "$Event has no recipients; nothing sent"
        return (New-AlwaysBlueResult -Status "Skipped" -Detail "No recipients for $Event" -Properties $properties)
    }
    if ($Preview) {
        return (New-AlwaysBlueResult -Status "Succeeded" -Detail "Rendered $Event for $($recipients -join ', ') (preview, not sent)" -Properties $properties)
    }

    $smtpHost = if ($null -ne $Smtp -and $null -ne $Smtp["Host"]) { [System.String]$Smtp["Host"] } else { "" }
    if ([System.String]::IsNullOrWhiteSpace($smtpHost)) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9001" -Message "SMTP not configured: Smtp.Host is required to send $Event" -Category "InvalidArgument" -TargetObject $Event))
    }
    if ([System.String]::IsNullOrWhiteSpace($from)) {
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB9001" -Message "SMTP not configured: Smtp.From is required to send $Event" -Category "InvalidArgument" -TargetObject $Event))
    }

    try {
        Send-AlwaysBlueMailMessage -Smtp $Smtp -From $from -To $recipients -Subject $subject -TextBody $text -HtmlBody $html
    }
    catch {
        $detail = $_.Exception.Message
        if ($_.Exception -is [System.Net.Mail.SmtpException]) { $detail = "$detail (status $($_.Exception.StatusCode))" }
        if ($null -ne $_.Exception.InnerException) { $detail = "$detail $($_.Exception.InnerException.Message)" }
        $PSCmdlet.ThrowTerminatingError((New-AlwaysBlueErrorRecord -Code "AB1004" -Message "SMTP $($smtpHost): $detail" -Category "ConnectionError" -TargetObject $Event -InnerException $_.Exception))
    }
    Write-AlwaysBlueLog -Message "Sent $Event to $($recipients -join ', '): $subject"
    $properties["Sent"] = $true
    New-AlwaysBlueResult -Status "Succeeded" -Detail "Sent $Event to $($recipients -join ', ')" -Properties $properties
}
