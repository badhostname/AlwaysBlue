function ConvertFrom-AlwaysBlueChocolateyScript {
    <#
        .SYNOPSIS
            Reads what a Chocolatey package's tools\chocolateyInstall.ps1 downloads and runs, without running it.

        .DESCRIPTION
            The script is parsed with PowerShell's own parser. The vendor URLs, checksums, file type, silent
            arguments and embedded installer files are taken from the argument hashtable (@packageArgs), the
            parameters of Install-ChocolateyPackage, Install-ChocolateyZipPackage, Install-ChocolateyInstallPackage
            or Get-ChocolateyWebFile (named or positional), or failing that the variables $url, $url64, $checksum...
            A value is used only when it is a plain string, a variable holding one, or a double-quoted string built from
            those and $env:ChocolateyPackageVersion; anything computed at install time is reported as Unresolved.

            This is a heuristic: packages are written by hand and vary. Returns Command, FileType, SilentArgs,
            SoftwareName, Downloads (Architecture, Url, Checksum, ChecksumType), EmbeddedFiles (Architecture, Name)
            and Unresolved (the keys that were there but could not be read).

        .PARAMETER Script
            The text of chocolateyInstall.ps1.

        .PARAMETER Version
            The package version, for $env:ChocolateyPackageVersion.

        .PARAMETER PackageId
            The package ID, for $env:ChocolateyPackageName.

        .EXAMPLE
            ConvertFrom-AlwaysBlueChocolateyScript -Script (Get-Content .\tools\chocolateyInstall.ps1 -Raw) -Version 157.0.8103.15
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [AllowEmptyString()]
        [System.String] $Script,

        [Parameter(Mandatory = $false)]
        [System.String] $Version = "",

        [Parameter(Mandatory = $false)]
        [System.String] $PackageId = ""
    )

    $tokens = $null
    $parseErrors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseInput($Script, [ref]$tokens, [ref]$parseErrors)

    $vars = [ordered]@{
        "env:chocolateypackageversion" = $Version
        "env:packageversion"           = $Version
        "env:chocolateypackagename"    = $PackageId
    }
    foreach ($a in @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] }, $true))) {
        if ($a.Left -isnot [System.Management.Automation.Language.VariableExpressionAst]) { continue }
        $name = $a.Left.VariablePath.UserPath.ToLowerInvariant()
        # $x += ... (or any other operator) changes the value at install time: from then on it is unknown.
        $vars[$name] = if ($a.Operator -eq [System.Management.Automation.Language.TokenKind]::Equals) { Resolve-AlwaysBlueChocolateyExpression -Ast $a.Right -Variables $vars } else { $null }
    }

    # One spelling per argument, as the helpers accept several.
    $aliases = @{
        url = "url"; url32 = "url"; url32bit = "url"; url64 = "url64bit"; url64bit = "url64bit"
        checksum = "checksum"; checksum32 = "checksum"; checksum64 = "checksum64"
        checksumtype = "checksumtype"; checksumtype32 = "checksumtype"; checksumtype64 = "checksumtype64"
        filetype = "filetype"; installertype = "filetype"; installfiletype = "filetype"
        silentargs = "silentargs"; softwarename = "softwarename"
        file = "file"; file32 = "file"; file64 = "file64"; filefullpath = "file"
    }
    $values = [ordered]@{}
    $raw = [ordered]@{}
    $unresolved = [System.Collections.Generic.List[System.String]]::new()
    $add = {
        param($Key, $Ast)
        $k = $Key.ToLowerInvariant()
        if (-not $aliases.ContainsKey($k)) { return }
        $k = $aliases[$k]
        if ($values.Contains($k) -and $null -ne $values[$k]) { return }
        $v = Resolve-AlwaysBlueChocolateyExpression -Ast $Ast -Variables $vars
        $values[$k] = $v
        $raw[$k] = $Ast.Extent.Text
    }

    foreach ($h in @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.HashtableAst] }, $true))) {
        foreach ($pair in $h.KeyValuePairs) {
            if ($pair.Item1 -is [System.Management.Automation.Language.StringConstantExpressionAst]) { & $add $pair.Item1.Value $pair.Item2 }
        }
    }

    $positional = @{
        "install-chocolateypackage"        = @("packagename", "filetype", "silentargs", "url", "url64bit")
        "install-chocolateyzippackage"     = @("packagename", "url", "unziplocation", "url64bit")
        "install-chocolateyinstallpackage" = @("packagename", "filetype", "silentargs", "file", "file64")
        "get-chocolateywebfile"            = @("packagename", "filefullpath", "url", "url64bit")
    }
    $command = $null
    foreach ($c in @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] }, $true))) {
        $cmdName = [System.String]$c.GetCommandName()
        if (-not $cmdName -or -not $positional.ContainsKey($cmdName.ToLowerInvariant())) { continue }
        if ($null -eq $command) { $command = $cmdName }
        $order = $positional[$cmdName.ToLowerInvariant()]
        $position = 0
        $elements = @($c.CommandElements)
        for ($i = 1; $i -lt $elements.Count; $i++) {
            $el = $elements[$i]
            if ($el -is [System.Management.Automation.Language.CommandParameterAst]) {
                $argAst = $el.Argument
                if ($null -eq $argAst -and ($i + 1) -lt $elements.Count -and $elements[$i + 1] -isnot [System.Management.Automation.Language.CommandParameterAst]) {
                    $i++
                    $argAst = $elements[$i]
                }
                if ($null -ne $argAst) { & $add $el.ParameterName $argAst }
                continue
            }
            if ($el -is [System.Management.Automation.Language.VariableExpressionAst] -and $el.Splatted) { continue }
            if ($position -lt $order.Count) { & $add $order[$position] $el }
            $position++
        }
    }

    # Older scripts set $url, $url64, $checksum... and pass them along.
    foreach ($name in @("url", "url32", "url64", "url64bit", "checksum", "checksum32", "checksum64", "checksumtype", "checksumtype64", "filetype", "installertype", "silentargs")) {
        if ($vars.Contains($name) -and $null -ne $vars[$name]) {
            $k = $aliases[$name]
            if (-not $values.Contains($k) -or $null -eq $values[$k]) { $values[$k] = $vars[$name]; $raw[$k] = "`$$name" }
        }
    }
    foreach ($k in $values.Keys) { if ($null -eq $values[$k]) { $unresolved.Add($k) } }

    $isUrl = { param($u) $u -and $u -match '^https?://' }
    $downloads = [System.Collections.Generic.List[System.Object]]::new()
    $has64 = & $isUrl $values["url64bit"]
    if (& $isUrl $values["url"]) {
        $downloads.Add([PSCustomObject]@{
                Architecture = if ($has64) { "x86" } else { Get-AlwaysBlueChocolateyArchitecture -Text $values["url"] }
                Url          = $values["url"]
                Checksum     = $values["checksum"]
                ChecksumType = $values["checksumtype"]
            })
    }
    if ($has64) {
        $downloads.Add([PSCustomObject]@{
                Architecture = "x64"
                Url          = $values["url64bit"]
                Checksum     = $values["checksum64"]
                ChecksumType = if ($values["checksumtype64"]) { $values["checksumtype64"] } else { $values["checksumtype"] }
            })
    }

    # An embedded installer is named by its file; the folder ($toolsDir) is the package's own, so only the leaf counts.
    $embedded = [System.Collections.Generic.List[System.Object]]::new()
    foreach ($k in @("file", "file64")) {
        if (-not $raw.Contains($k)) { continue }
        $text = if ($values[$k]) { $values[$k] } else { $raw[$k].Trim("'", '"') }
        $leaf = ($text -split '[\\/]')[-1]
        if (-not $leaf -or $leaf -match '[$*?()]') { continue }
        $arch = if ($k -eq "file64") { "x64" } elseif ($raw.Contains("file64")) { "x86" } else { Get-AlwaysBlueChocolateyArchitecture -Text $leaf }
        $embedded.Add([PSCustomObject]@{ Architecture = $arch; Name = $leaf })
    }

    $silent = $values["silentargs"]
    [PSCustomObject]@{
        PSTypeName    = "AlwaysBlue.ChocolateyScript"
        Command       = $command
        FileType      = if ($values["filetype"]) { ([System.String]$values["filetype"]).ToLowerInvariant() } else { $null }
        SilentArgs    = $silent
        SoftwareName  = $values["softwarename"]
        Downloads     = $downloads.ToArray()
        EmbeddedFiles = $embedded.ToArray()
        Unresolved    = $unresolved.ToArray()
        ParseErrors   = @($parseErrors).Count
    }
}
