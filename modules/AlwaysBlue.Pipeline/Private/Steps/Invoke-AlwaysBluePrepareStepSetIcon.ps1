function Invoke-AlwaysBluePrepareStepSetIcon {
    <#
        .SYNOPSIS
            Prepare verb SetIcon: copies the image Path (PNG or JPEG, judged by its bytes) into the bundle's Icon folder and names it in
            Config.json (App.IconFile, IconUserChosen, the packages' icons). {{Icon}} is the image the run resolved for the app.
            Name is the file stem (default App.Name); Force (default true) replaces an icon the bundle already has.
    #>
    [CmdletBinding(SupportsShouldProcess = $false)]
    param ($Step, $Context, $Values, $Label)

    $pathText = Get-AlwaysBlueStepValue -Step $Step -Name "Path"
    if ([System.String]::IsNullOrWhiteSpace($pathText)) {
        throw (New-AlwaysBlueErrorRecord -Code "AB4004" -Message "Prepare $Label failed: the step names no Path" -Category "InvalidData")
    }
    # {{Icon}} expands to nothing when the run found no image for the app: that is "nothing matched", not a path.
    $expanded = Expand-AlwaysBluePlaceholder -InputObject $pathText -Values $Values
    if ([System.String]::IsNullOrWhiteSpace($expanded)) { Test-AlwaysBlueStepMissing -Step $Step -Label $Label -What "$pathText (empty)" | Out-Null; return }
    $path = Resolve-AlwaysBluePreparePath -Path $pathText -Root $Context["Bundle"] -Values $Values
    $found = @(Resolve-AlwaysBlueGlob -Glob $path)
    if ($found.Count -eq 0) { Test-AlwaysBlueStepMissing -Step $Step -Label $Label -What $pathText | Out-Null; return }
    if ($found.Count -gt 1) {
        throw (New-AlwaysBlueErrorRecord -Code "AB4004" -Message "Prepare $Label failed: $pathText matched $($found.Count) files; it must name one" -Category "InvalidData")
    }

    $force = $true
    $forceValue = Get-AlwaysBlueConditionField -Condition $Step -Name "Force"
    if ($null -ne $forceValue -and -not [System.String]::IsNullOrWhiteSpace([System.String]$forceValue)) {
        $force = if ($forceValue -is [System.Boolean]) { $forceValue } else { [System.Convert]::ToBoolean([System.String]$forceValue) }
    }
    $iconParams = @{ Bundle = $Context["Bundle"]; Path = $found[0]; Force = $force }
    $name = Get-AlwaysBlueStepValue -Step $Step -Name "Name"
    if (-not [System.String]::IsNullOrWhiteSpace($name)) { $iconParams["Name"] = Expand-AlwaysBluePlaceholder -InputObject $name -Values $Values }
    $result = Set-AlwaysBlueBundleIcon @iconParams
    Write-AlwaysBlueLog -Message "Prepare ${Label}: icon $($result.Detail)"
}
