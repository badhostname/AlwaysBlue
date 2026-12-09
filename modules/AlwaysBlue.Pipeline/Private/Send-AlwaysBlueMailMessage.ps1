function Send-AlwaysBlueMailMessage {
    <#
        .SYNOPSIS
            The transport: one multipart (text + HTML) message through System.Net.Mail.SmtpClient. STARTTLS when Smtp.UseStartTls, the Smtp.Credential when given, anonymous otherwise.

        .NOTES
            Throws the .NET exception (SmtpException, SmtpFailedRecipientException ...) as is; Send-AlwaysBlueNotification maps it to AB1004.
            Send-MailMessage is deprecated and is not used.
    #>
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.Collections.IDictionary] $Smtp,

        [Parameter(Mandatory = $true)]
        [System.String] $From,

        [Parameter(Mandatory = $true)]
        [System.String[]] $To,

        [Parameter(Mandatory = $true)]
        [System.String] $Subject,

        [Parameter(Mandatory = $true)]
        [AllowEmptyString()]
        [System.String] $TextBody,

        [Parameter(Mandatory = $true)]
        [AllowEmptyString()]
        [System.String] $HtmlBody
    )

    $port = 25
    if ($null -ne $Smtp["Port"] -and [System.String]$Smtp["Port"] -ne "") { $port = [System.Int32]$Smtp["Port"] }
    $client = [System.Net.Mail.SmtpClient]::new([System.String]$Smtp["Host"], $port)
    $message = [System.Net.Mail.MailMessage]::new()
    try {
        $client.DeliveryMethod = [System.Net.Mail.SmtpDeliveryMethod]::Network
        $client.EnableSsl = [System.Boolean]$Smtp["UseStartTls"]
        $client.UseDefaultCredentials = $false
        if ($Smtp["Credential"] -is [System.Management.Automation.PSCredential]) {
            $client.Credentials = $Smtp["Credential"].GetNetworkCredential()
        }

        $message.From = [System.Net.Mail.MailAddress]::new($From)
        foreach ($address in $To) { $message.To.Add($address) }
        $message.Subject = $Subject
        $message.SubjectEncoding = [System.Text.Encoding]::UTF8
        $message.BodyEncoding = [System.Text.Encoding]::UTF8
        $message.Body = $TextBody
        $message.IsBodyHtml = $false
        $message.AlternateViews.Add([System.Net.Mail.AlternateView]::CreateAlternateViewFromString($HtmlBody, [System.Text.Encoding]::UTF8, "text/html"))
        $client.Send($message)
    }
    finally {
        $message.Dispose()
        $client.Dispose()
    }
}
