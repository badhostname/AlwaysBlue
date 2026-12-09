# Vendored from Evergreen (MIT, Aaron Parker) - Evergreen/Private/ConvertFrom-Jwt.ps1
function ConvertFrom-Jwt {
    param(
        [Parameter(Mandatory = $true)]
        [System.String]$Token
    )

    # Split the token into its three parts
    $parts = $Token -split '\.'
    if ($parts.Count -lt 2) {
        throw "$($MyInvocation.MyCommand): Invalid JWT: must contain at least two parts (header and payload)."
    }

    # Helper: Convert Base64URL to Base64 and decode to JSON
    # (scriptblock rather than a nested function so the file defines exactly one function)
    $DecodePart = {
        param ([System.String]$Part)
        # Fix Base64URL encoding (replace - and _)
        $replaced = $Part.Replace('-', '+').Replace('_', '/')
        # Pad string length to multiple of 4
        switch ($replaced.Length % 4) {
            2 { $replaced += '==' }
            3 { $replaced += '=' }
        }
        try {
            $json = [System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($replaced))
            return (ConvertFrom-Json -InputObject $json)
        }
        catch {
            Write-Warning -Message "ConvertFrom-Jwt: Failed to decode part: $($_.Exception.Message)"
            return $null
        }
    }

    # Return the decoded header and payload as a custom object
    [PSCustomObject]@{
        Header    = & $DecodePart -Part $parts[0]
        Payload   = & $DecodePart -Part $parts[1]
        Signature = if ($parts.Count -gt 2) { $parts[2] } else { $null }
    } | Write-Output
}
