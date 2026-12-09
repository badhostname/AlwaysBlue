BeforeAll {
    . (Join-Path $PSScriptRoot "Fixture.ps1")
    # Stand-in for SecretManagement's Get-Secret so the tests can Mock it whether or not the module is installed.
    function global:Get-Secret { [CmdletBinding()] param([string] $Name, [string] $Vault) }
    function Get-Plain ([System.Security.SecureString] $Secure) { [System.Management.Automation.PSCredential]::new("x", $Secure).GetNetworkCredential().Password }
}

AfterAll { Remove-Item -Path "function:global:Get-Secret" -ErrorAction SilentlyContinue }

Describe "Resolve-AlwaysBlueSecret" {
    It "refuses anything that is not a 'secret:<name>' reference (AB9001): secrets are never literal" {
        { Resolve-AlwaysBlueSecret -Reference "hunter2" -Provider Environment } | Should -Throw -ErrorId "AB9001*"
        { Resolve-AlwaysBlueSecret -Reference "secret:" -Provider Environment } | Should -Throw -ErrorId "AB9001*"
        try { Resolve-AlwaysBlueSecret -Reference "hunter2" -Provider Environment } catch { $_.Exception.Message | Should -Match "secret:<name>" }
    }

    It "Environment: the variable comes back as a SecureString; a missing one is AB9003 naming the reference and provider, never a value" {
        $env:AB_TEST_SECRET = "p@ss word"
        try {
            $s = Resolve-AlwaysBlueSecret -Reference "secret:AB_TEST_SECRET" -Provider Environment
            $s | Should -BeOfType [System.Security.SecureString]
            Get-Plain $s | Should -Be "p@ss word"
        }
        finally { Remove-Item -Path "env:AB_TEST_SECRET" -ErrorAction SilentlyContinue }
        { Resolve-AlwaysBlueSecret -Reference "secret:AB_TEST_SECRET" -Provider Environment } | Should -Throw -ErrorId "AB9003*"
        try { Resolve-AlwaysBlueSecret -Reference "secret:AB_TEST_SECRET" -Provider Environment }
        catch { $_.Exception.Message | Should -Match "secret:AB_TEST_SECRET"; $_.Exception.Message | Should -Match "Environment" }
    }

    It "SecretManagement: Get-Secret -Name -Vault; strings become SecureStrings, a stored credential keeps its user name" {
        Mock Get-Secret -ModuleName "AlwaysBlue.Pipeline" { "plain-value" } -ParameterFilter { $Name -eq "intune" -and $Vault -eq "AB" }
        Mock Get-Secret -ModuleName "AlwaysBlue.Pipeline" { [System.Management.Automation.PSCredential]::new("svc-mail", (ConvertTo-SecureString "mailpw" -AsPlainText -Force)) } -ParameterFilter { $Name -eq "smtp" }
        Get-Plain (Resolve-AlwaysBlueSecret -Reference "secret:intune" -Provider SecretManagement -Vault "AB") | Should -Be "plain-value"
        $c = Resolve-AlwaysBlueSecret -Reference "secret:smtp" -Provider SecretManagement -Vault "AB" -AsCredential
        $c | Should -BeOfType [System.Management.Automation.PSCredential]
        $c.UserName | Should -Be "svc-mail"
        $c.GetNetworkCredential().Password | Should -Be "mailpw"
        # The notifier's call shape: -AsCredential -UserName overrides the stored name.
        (Resolve-AlwaysBlueSecret -Reference "secret:smtp" -Provider SecretManagement -Vault "AB" -AsCredential -UserName "CORP\svc").UserName | Should -Be "CORP\svc"
        Should -Invoke Get-Secret -ModuleName "AlwaysBlue.Pipeline" -ParameterFilter { $Name -eq "intune" -and $Vault -eq "AB" } -Times 1
    }

    It "SecretManagement: a missing secret is AB9003 with the reference and vault; a missing module is AB9007" {
        Mock Get-Secret -ModuleName "AlwaysBlue.Pipeline" { throw "The secret missing was not found." }
        { Resolve-AlwaysBlueSecret -Reference "secret:missing" -Provider SecretManagement -Vault "AB" } | Should -Throw -ErrorId "AB9003*"
        try { Resolve-AlwaysBlueSecret -Reference "secret:missing" -Provider SecretManagement -Vault "AB" }
        catch { $_.Exception.Message | Should -Match "secret:missing"; $_.Exception.Message | Should -Match "vault 'AB'" }
        Mock Get-Command -ModuleName "AlwaysBlue.Pipeline" -ParameterFilter { $Name -eq "Get-Secret" } { $null }
        { Resolve-AlwaysBlueSecret -Reference "secret:missing" -Provider SecretManagement } | Should -Throw -ErrorId "AB9007*"
    }

    It "CredMan: a credential that does not exist is AB9003 naming the entry" {
        $name = "AlwaysBlue-Test-" + [guid]::NewGuid().ToString("N")
        { Resolve-AlwaysBlueSecret -Reference "secret:$name" -Provider CredMan } | Should -Throw -ErrorId "AB9003*"
        try { Resolve-AlwaysBlueSecret -Reference "secret:$name" -Provider CredMan } catch { $_.Exception.Message | Should -Match $name }
    }
}

Describe "Set-AlwaysBlueSecret and the Dpapi provider" {
    BeforeEach { $script:root = New-TempRoot }
    AfterEach { Remove-Item $script:root -Recurse -Force -ErrorAction SilentlyContinue }

    It "round-trips a SecureString through <Path>\<name>.xml for the same user" {
        $r = Set-AlwaysBlueSecret -Reference "secret:intune-prod" -Secret (ConvertTo-SecureString "cs-value" -AsPlainText -Force) -Path (Join-Path $script:root "secrets") 6>$null
        $r.Status | Should -Be "Succeeded"
        $r.Path | Should -Be (Join-Path $script:root "secrets\intune-prod.xml")
        Test-Path $r.Path | Should -BeTrue
        (Get-Content $r.Path -Raw) | Should -Not -Match "cs-value"
        Get-Plain (Resolve-AlwaysBlueSecret -Reference "secret:intune-prod" -Provider Dpapi -Path (Join-Path $script:root "secrets")) | Should -Be "cs-value"
    }

    It "round-trips a credential and keeps its user name" {
        $cred = [System.Management.Automation.PSCredential]::new("svc-mail", (ConvertTo-SecureString "mailpw" -AsPlainText -Force))
        Set-AlwaysBlueSecret -Reference "secret:smtp" -Credential $cred -Path (Join-Path $script:root "secrets") 6>$null | Out-Null
        $c = Resolve-AlwaysBlueSecret -Reference "secret:smtp" -Provider Dpapi -Path (Join-Path $script:root "secrets") -AsCredential
        $c.UserName | Should -Be "svc-mail"
        $c.GetNetworkCredential().Password | Should -Be "mailpw"
    }

    It "a missing file is AB9003 naming the file; a missing -Path is AB9001" {
        { Resolve-AlwaysBlueSecret -Reference "secret:nope" -Provider Dpapi -Path (Join-Path $script:root "secrets") } | Should -Throw -ErrorId "AB9003*"
        try { Resolve-AlwaysBlueSecret -Reference "secret:nope" -Provider Dpapi -Path (Join-Path $script:root "secrets") } catch { $_.Exception.Message | Should -Match "nope\.xml" }
        { Resolve-AlwaysBlueSecret -Reference "secret:nope" -Provider Dpapi } | Should -Throw -ErrorId "AB9001*"
        { Set-AlwaysBlueSecret -Reference "nope" -Secret (ConvertTo-SecureString "x" -AsPlainText -Force) -Path $script:root } | Should -Throw -ErrorId "AB9001*"
    }
}
