function ConvertFrom-AlwaysBlueChocolateyFeed {
    <#
        .SYNOPSIS
            Reads the community feed's OData (Atom) answer into one object per package version.

        .DESCRIPTION
            Each object carries the Id as the feed spells it, Version, Title, Authors, Published (yyyy-MM-dd),
            PackageHash and its algorithm (SHA512, base64), the nupkg's download URL (ContentUrl), the gallery,
            project, licence and package-source URLs, IsPrerelease, IsApproved and PackageStatus.
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [AllowEmptyString()]
        [System.String] $Xml
    )

    if ([System.String]::IsNullOrWhiteSpace($Xml)) { return }
    $doc = [System.Xml.XmlDocument]::new()
    try { $doc.LoadXml($Xml) }
    catch {
        throw (New-AlwaysBlueErrorRecord -Code "AB2003" -Message "The Chocolatey feed answered with something that is not a package list: $($_.Exception.Message)" -Category "InvalidResult")
    }
    $ns = [System.Xml.XmlNamespaceManager]::new($doc.NameTable)
    $ns.AddNamespace("a", "http://www.w3.org/2005/Atom")
    $ns.AddNamespace("m", "http://schemas.microsoft.com/ado/2007/08/dataservices/metadata")
    $ns.AddNamespace("d", "http://schemas.microsoft.com/ado/2007/08/dataservices")

    foreach ($entry in @($doc.SelectNodes("/a:feed/a:entry", $ns))) {
        $props = $entry.SelectSingleNode("m:properties", $ns)
        if ($null -eq $props) { continue }
        $text = @{}
        foreach ($node in @($props.ChildNodes)) {
            if ($node.NodeType -ne [System.Xml.XmlNodeType]::Element) { continue }
            $isNull = $node.GetAttribute("null", "http://schemas.microsoft.com/ado/2007/08/dataservices/metadata") -eq "true"
            $text[$node.LocalName] = if ($isNull) { $null } else { $node.InnerText }
        }
        $titleNode = $entry.SelectSingleNode("a:title", $ns)
        $contentNode = $entry.SelectSingleNode("a:content", $ns)
        $authorNode = $entry.SelectSingleNode("a:author/a:name", $ns)
        $published = $null
        if ($text["Published"]) {
            $parsed = [System.DateTime]::MinValue
            if ([System.DateTime]::TryParse($text["Published"], [System.Globalization.CultureInfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::AssumeUniversal -bor [System.Globalization.DateTimeStyles]::AdjustToUniversal, [ref]$parsed)) {
                $published = $parsed.ToString("yyyy-MM-dd", [System.Globalization.CultureInfo]::InvariantCulture)
            }
        }
        [PSCustomObject]@{
            Id                   = if ($titleNode) { $titleNode.InnerText } else { $null }
            Version              = [System.String]$text["Version"]
            Title                = [System.String]$text["Title"]
            Authors              = if ($authorNode) { $authorNode.InnerText } else { $null }
            Published            = $published
            PackageHash          = [System.String]$text["PackageHash"]
            PackageHashAlgorithm = [System.String]$text["PackageHashAlgorithm"]
            PackageSize          = [System.String]$text["PackageSize"]
            ContentUrl           = if ($contentNode) { $contentNode.GetAttribute("src") } else { $null }
            GalleryUrl           = [System.String]$text["GalleryDetailsUrl"]
            ProjectUrl           = [System.String]$text["ProjectUrl"]
            LicenseUrl           = [System.String]$text["LicenseUrl"]
            PackageSourceUrl     = [System.String]$text["PackageSourceUrl"]
            IsPrerelease         = $text["IsPrerelease"] -eq "true"
            IsApproved           = $text["IsApproved"] -eq "true"
            PackageStatus        = [System.String]$text["PackageStatus"]
        }
    }
}
