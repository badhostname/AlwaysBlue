function Get-AlwaysBlueMsiProperty {
    <#
        .SYNOPSIS
            Reads properties (ProductCode, ProductVersion, ...) from an MSI's Property table through WindowsInstaller.Installer.
            Returns a hashtable of name -> value (null when absent). Every COM object is released, so the MSI is not left locked.
    #>
    [OutputType([System.Collections.Hashtable])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Path,

        [Parameter(Mandatory = $false)]
        [System.String[]] $Name = @("ProductCode", "ProductVersion")
    )

    $result = @{}
    $installer = $null; $db = $null
    try {
        $installer = New-Object -ComObject "WindowsInstaller.Installer"
        $db = $installer.GetType().InvokeMember("OpenDatabase", "InvokeMethod", $null, $installer, @($Path, 0))
        foreach ($n in $Name) {
            $view = $null; $rec = $null
            try {
                $view = $db.GetType().InvokeMember("OpenView", "InvokeMethod", $null, $db, @("SELECT Value FROM Property WHERE Property = '$($n.Replace("'", "''"))'"))
                $view.GetType().InvokeMember("Execute", "InvokeMethod", $null, $view, $null) | Out-Null
                $rec = $view.GetType().InvokeMember("Fetch", "InvokeMethod", $null, $view, $null)
                $result[$n] = if ($null -ne $rec) { [System.String]$rec.GetType().InvokeMember("StringData", "GetProperty", $null, $rec, 1) } else { $null }
                $view.GetType().InvokeMember("Close", "InvokeMethod", $null, $view, $null) | Out-Null
            }
            finally {
                foreach ($o in @($rec, $view)) { if ($null -ne $o) { [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($o) } }
            }
        }
    }
    finally {
        foreach ($o in @($db, $installer)) { if ($null -ne $o) { [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($o) } }
    }
    return $result
}
