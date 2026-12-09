function Set-AlwaysBlueJsonValue {
    <#
        .SYNOPSIS
            Sets one value in a JSON file by dotted path, creating objects on the way: Script.IntunePackager.Packages[0].InstallCommand.

        .DESCRIPTION
            Objects are addressed by property name, arrays by [index]; an index past the end fails. The file is rewritten
            with its property order intact, UTF-8 without BOM. Pass -InputObject instead of -Path to edit an object in memory.

        .EXAMPLE
            Set-AlwaysBlueJsonValue -Path .\Script\Config.json -JsonPath "App.IconUserChosen" -Value $true
    #>
    [CmdletBinding(SupportsShouldProcess = $false, DefaultParameterSetName = "File")]
    param (
        [Parameter(Mandatory = $true, ParameterSetName = "File")]
        [System.String] $Path,

        [Parameter(Mandatory = $true, ParameterSetName = "Object")]
        [System.Object] $InputObject,

        [Parameter(Mandatory = $true)]
        [System.String] $JsonPath,

        [Parameter(Mandatory = $false)]
        [AllowNull()]
        [System.Object] $Value
    )

    $root = if ($PSCmdlet.ParameterSetName -eq "File") { Get-Content -LiteralPath $Path -Raw -Encoding "UTF8" | ConvertFrom-Json } else { $InputObject }

    $tokens = @([regex]::Matches($JsonPath, '([^.\[\]]+)|\[(\d+)\]') | ForEach-Object {
            if ($_.Groups[1].Success) { [PSCustomObject]@{ Key = $_.Groups[1].Value; Index = -1 } }
            else { [PSCustomObject]@{ Key = ""; Index = [int]$_.Groups[2].Value } }
        })
    if ($tokens.Count -eq 0) { throw [System.ArgumentException]::new("Empty JSON path", "JsonPath") }

    $current = $root
    for ($i = 0; $i -lt $tokens.Count; $i++) {
        $t = $tokens[$i]
        $last = ($i -eq $tokens.Count - 1)
        if ($t.Index -ge 0) {
            if ($current -isnot [System.Array] -and $current -isnot [System.Collections.IList]) { throw "${JsonPath}: expected an array before [$($t.Index)]" }
            if ($t.Index -ge $current.Count) { throw "${JsonPath}: index $($t.Index) is past the end ($($current.Count) items)" }
            if ($last) { $current[$t.Index] = $Value; break }
            $current = $current[$t.Index]
            if ($null -eq $current) { throw "${JsonPath}: null at [$($t.Index)]" }
        }
        else {
            if ($current -isnot [System.Management.Automation.PSCustomObject]) { throw "${JsonPath}: expected an object before '$($t.Key)'" }
            $prop = $current.PSObject.Properties[$t.Key]
            if ($last) {
                if ($null -eq $prop) { $current | Add-Member -MemberType "NoteProperty" -Name $t.Key -Value $Value }
                else { $prop.Value = $Value }
                break
            }
            if ($null -eq $prop -or $null -eq $prop.Value) {
                $child = [PSCustomObject]@{}
                if ($null -eq $prop) { $current | Add-Member -MemberType "NoteProperty" -Name $t.Key -Value $child } else { $prop.Value = $child }
                $current = $child
            }
            else { $current = $prop.Value }
        }
    }

    if ($PSCmdlet.ParameterSetName -eq "File") { Write-AlwaysBlueJsonFile -Path $Path -InputObject $root }
}
