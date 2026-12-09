function Get-AlwaysBlueCredManSecret {
    <#
        .SYNOPSIS
            Reads a generic credential from the Windows Credential Manager of the current user (advapi32 CredRead) and returns
            UserName plus the secret as a SecureString built straight from the credential blob, or $null when there is none.
            Windows only (Windows PowerShell 5.1 and PowerShell 7); the P/Invoke type is compiled once per session.
    #>
    [OutputType([System.Management.Automation.PSObject])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [System.String] $Name
    )

    if ([System.Environment]::OSVersion.Platform -ne [System.PlatformID]::Win32NT) {
        throw "the Windows Credential Manager is only available on Windows"
    }
    if (-not ("AlwaysBlue.CredMan" -as [System.Type])) {
        $source = @"
using System;
using System.Runtime.InteropServices;
using System.Security;

namespace AlwaysBlue
{
    public static class CredMan
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct CREDENTIAL
        {
            public uint Flags;
            public uint Type;
            public string TargetName;
            public string Comment;
            public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
            public uint CredentialBlobSize;
            public IntPtr CredentialBlob;
            public uint Persist;
            public uint AttributeCount;
            public IntPtr Attributes;
            public string TargetAlias;
            public string UserName;
        }

        [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

        [DllImport("advapi32.dll", EntryPoint = "CredFree")]
        private static extern void CredFree(IntPtr credential);

        /// <summary>UserName and the secret as a SecureString, or null when no generic credential has that target name.</summary>
        public static object[] Read(string target)
        {
            IntPtr p;
            if (!CredRead(target, 1, 0, out p)) return null;
            try
            {
                var c = (CREDENTIAL)Marshal.PtrToStructure(p, typeof(CREDENTIAL));
                var s = new SecureString();
                int chars = (int)(c.CredentialBlobSize / 2);
                for (int i = 0; i < chars; i++) s.AppendChar((char)Marshal.ReadInt16(c.CredentialBlob, i * 2));
                s.MakeReadOnly();
                return new object[] { c.UserName, s };
            }
            finally { CredFree(p); }
        }
    }
}
"@
        Add-Type -TypeDefinition $source -ErrorAction "Stop"
    }

    $entry = [AlwaysBlue.CredMan]::Read($Name)
    if ($null -eq $entry) { return $null }
    [PSCustomObject]@{ UserName = [System.String]$entry[0]; Secret = $entry[1] }
}
