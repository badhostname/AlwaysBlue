function ConvertFrom-AlwaysBlueWinGetYaml {
    <#
        .SYNOPSIS
            Reads a winget manifest (YAML) into ordered hashtables and arrays.

        .DESCRIPTION
            Covers the YAML that winget-pkgs manifests use: block mappings and sequences, a sequence of
            mappings ("- Key: value"), plain, 'single' and "double" quoted scalars, inline [a, b] lists,
            block scalars (|, |-, >, >-), comments and the "---" document marker. Every scalar stays a
            string, so a version such as 26.05 or 8.10 keeps its digits. Anchors, tags and multiple
            documents are not supported; winget manifests do not use them.

        .EXAMPLE
            Get-Content -Raw .\7zip.7zip.installer.yaml | ConvertFrom-AlwaysBlueWinGetYaml
    #>
    [OutputType([System.Collections.Specialized.OrderedDictionary])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true, Position = 0, ValueFromPipeline = $true)]
        [AllowEmptyString()]
        [System.String] $Yaml
    )

    process {
        $lines = [System.Collections.Generic.List[System.Object]]::new()
        foreach ($raw in $Yaml.TrimStart([System.Char]0xFEFF) -split "\r?\n") {
            $text = $raw.TrimEnd()
            $indent = $text.Length - $text.TrimStart(" ").Length
            $lines.Add([PSCustomObject]@{ Raw = $raw; Indent = $indent; Text = $text.TrimStart(" ") })
        }
        $state = @{ Lines = $lines; Index = 0 }
        Skip-YamlInsignificant $state
        if ($state.Index -ge $lines.Count) { return [ordered]@{} }
        $first = $lines[$state.Index]
        $node = (Read-YamlNode $state $first.Indent).Value
        if ($node -is [System.Collections.IDictionary]) { return $node }
        return [ordered]@{ Value = $node }
    }
}
