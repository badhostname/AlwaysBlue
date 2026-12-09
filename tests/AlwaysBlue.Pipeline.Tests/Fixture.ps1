# Shared fixture for the AlwaysBlue.Pipeline tests: a minimal Wrapp bundle (the same shape the C# BundleFixture used).
$script:FixtureConfig = @'
{
  "App": { "ScriptFramework": "Appease", "Company": "Igor Pavlov", "Name": "7-Zip", "Language": "EN", "EXEFile": "", "MSIFile": "7z2409-x64.msi", "GUID": "{23170F69-40C1-2702-2409-000001000000}", "DotVersion": "24.09", "Version": "24_09", "IconFile": "Icon\\7-Zip.png" },
  "Script": {
    "Detect": { "Expression_Default": "A", "Tests": [ { "Name": "A", "Symbol": "A", "Path": "C:\\Program Files\\7-Zip\\7z.exe", "Property": "ProductVersion", "Operator": "-ge", "Value": "24.09" } ] },
    "Install": { "Tag": "7-Zip_24_09_Install" },
    "Uninstall": { "Tag": "7-Zip_24_09_Uninstall" },
    "IntunePackager": { "Tag": "7-Zip_24_09_IntunePackager", "Packages": [ { "AppName": "Igor Pavlov 7-Zip 24.09", "AppVersion": "24.09", "InstallCommand": "msiexec /i {{MSIFile}} /qn", "DetectionRules": [ { "Type": "MSI", "ProductCode": "{23170F69-40C1-2702-2409-000001000000}", "ProductVersion": "24.09" } ], "Assignments": [ { "AppName": "Igor Pavlov 7-Zip 24.09", "Type": "Group", "GroupID": "{{EvalGroup}}" } ] } ] },
    "SCCMPackager": { "Tag": "7-Zip_24_09_SCCMPackager", "Packages": [ { "AppName": "Igor Pavlov 7-Zip 24_09", "SoftwareVersion": "24.09", "Deployments": [ { "AppName": "Igor Pavlov 7-Zip 24_09", "Collection": "AB Eval" } ] } ] }
  },
  "IntuneTenant": { "Comment": "old layout", "00000000-0000-0000-0000-000000000001": { "AuthFlow": "Interactive", "Assignments": [ { "AppName": "Igor Pavlov 7-Zip 24.09", "Type": "Group", "GroupID": "00000000-0000-0000-0000-0000000000AA", "Intent": "available" } ] } },
  "SCCMSite": { "CB1": { "AppFolder": "CB1:\\Application", "DeploymentGroups": ["DPs"], "Deployments": [ { "AppName": "Igor Pavlov 7-Zip 24_09", "Collection": "AB Eval" } ] } },
  "Domain": { "corp.example": { "IsDistPath": "\\\\fs\\apps", "AppFolder": "7-Zip", "TagFolder": "\\\\fs\\tag" } }
}
'@

function New-FixtureBundle {
    param ([Parameter(Mandatory = $true)][string] $Root)
    New-Item -ItemType Directory -Path (Join-Path $Root "Script") -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $Root "B") -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $Root "Shortcuts") -Force | Out-Null
    $utf8 = [System.Text.UTF8Encoding]::new($false)
    [System.IO.File]::WriteAllText((Join-Path $Root "Script\Config.json"), $script:FixtureConfig, $utf8)
    [System.IO.File]::WriteAllText((Join-Path $Root "Script\InstallScript.ps1"), "msiexec /i `"`$PSScriptRoot\..\B\{{MSIFile}}`" TRANSFORMS=custom.mst /qn {{InstallArgs}}`r`n# version {{DotVersion}} tag 7-Zip_24_09_Install`r`n", $utf8)
    [System.IO.File]::WriteAllText((Join-Path $Root "Script\DetectScript.ps1"), "# detect 24.09`r`n", $utf8)
    [System.IO.File]::WriteAllText((Join-Path $Root "B\7z2409-x64.msi"), "old installer bytes", $utf8)
    [System.IO.File]::WriteAllText((Join-Path $Root "B\custom.mst"), "transform bytes", $utf8)
    [System.IO.File]::WriteAllText((Join-Path $Root "Shortcuts\Install.lnk"), "lnk", $utf8)
    return $Root
}

function New-TempRoot {
    param ([string] $Prefix = "ab")
    $p = Join-Path ([System.IO.Path]::GetTempPath()) ("$Prefix-" + [guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Path $p -Force | Out-Null
    return $p
}
