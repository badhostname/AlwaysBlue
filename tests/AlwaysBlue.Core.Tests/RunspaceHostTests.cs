using AlwaysBlue.Logging;
using AlwaysBlue.PowerShell;
using Xunit;

namespace AlwaysBlue.Tests;

/// <summary>In-process PowerShell host: these run real runspaces (no modules) and must stay fast.</summary>
public class RunspaceHostTests
{
    private static RunspaceHost NewHost(params string[] modules)
    {
        var o = new RunspaceHostOptions { MaxRunspaces = 2 };
        o.ModulePaths.AddRange(modules);
        return new RunspaceHost(o, new MemoryLog());
    }

    [Fact(Timeout = 60000)]
    public async Task Script_output_is_captured()
    {
        using var host = NewHost();
        var r = await host.InvokeAsync("[PSCustomObject]@{ A = 1; B = 'two' }; 'plain'");
        Assert.False(r.HadErrors, r.ErrorText);
        Assert.Equal(2, r.Output.Count);
        Assert.Equal("1", r.Output[0].Str("A"));
        Assert.Equal("plain", r.Output[1].BaseObject?.ToString());
    }

    [Fact(Timeout = 60000)]
    public async Task Parameters_and_hashtables_cross_the_boundary()
    {
        using var host = NewHost();
        var r = await host.InvokeAsync("param($Name, $Map) \"$Name=$($Map['k'])\"",
            new Dictionary<string, object?> { ["Name"] = "x", ["Map"] = new Dictionary<string, string> { ["k"] = "v" } });
        Assert.Equal("x=v", r.Output.Single().BaseObject?.ToString());
    }

    [Fact(Timeout = 60000)]
    public async Task Errors_are_reported_not_thrown()
    {
        using var host = NewHost();
        var r = await host.InvokeAsync("throw 'bang'");
        Assert.True(r.HadErrors);
        Assert.Contains("bang", r.ErrorText);
        var r2 = await host.InvokeAsync("Write-Error 'soft'; 'still here'");
        Assert.True(r2.HadErrors);
        Assert.Single(r2.Output);
    }

    [Fact(Timeout = 60000)]
    public async Task Wrapp_step_objects_become_progress_not_output()
    {
        using var host = NewHost();
        var seen = new List<string>();
        var r = await host.InvokeAsync("[PSCustomObject]@{ _Type='WrappStep'; Package='x'; Step='Wrapping'; Kind='Start' }; 'result'",
            null, new Progress<string>(s => { lock (seen) seen.Add(s); }));
        Assert.Single(r.Output);
        Assert.Single(r.Steps);
    }

    [Fact(Timeout = 60000)]
    public async Task Cancellation_stops_a_running_script()
    {
        using var host = NewHost();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.InvokeAsync("Start-Sleep -Seconds 30", null, null, cts.Token));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(20), $"took {sw.Elapsed}");
    }

    [Fact(Timeout = 60000)]
    public async Task A_signed_in_technicians_tokens_reach_the_call_and_leave_with_it()
    {
        // The GUI's AuthSession answers TokenMapProvider; Wrapp's Use-WrappTenantToken reads $Global:WrappTokenMap[TenantId].
        using var host = NewHost();
        var entry = new System.Management.Automation.PSObject();
        entry.Properties.Add(new System.Management.Automation.PSNoteProperty("TenantId", "11111111-1111-1111-1111-111111111111"));
        entry.Properties.Add(new System.Management.Automation.PSNoteProperty("AccessToken", "eyJ.fake"));
        entry.Properties.Add(new System.Management.Automation.PSNoteProperty("ExpiresOnUtc", DateTime.UtcNow.AddHours(1)));
        entry.Properties.Add(new System.Management.Automation.PSNoteProperty("Scopes", new[] { "Group.Read.All" }));
        entry.Properties.Add(new System.Management.Automation.PSNoteProperty("ClientId", "14d82eec-204b-4c2f-b7e8-296a70dab67e"));
        entry.Properties.Add(new System.Management.Automation.PSNoteProperty("RefreshHandle", Guid.NewGuid().ToString("D")));
        host.TokenMapProvider = () => new[] { entry };

        var r = await host.InvokeAsync("$Global:WrappTokenMap['11111111-1111-1111-1111-111111111111'].AccessToken");
        Assert.False(r.HadErrors, r.ErrorText);
        Assert.Equal("eyJ.fake", r.Output.Single().BaseObject?.ToString());

        host.TokenMapProvider = () => null;
        var after = await host.InvokeAsync("if ($null -eq $Global:WrappTokenMap) { 'cleared' } else { 'leaked' }");
        Assert.Equal("cleared", after.Output.Single().BaseObject?.ToString());
    }

    [Fact(Timeout = 60000)]
    public async Task A_dotnet_cmdlet_registered_in_the_options_is_callable()
    {
        var o = new RunspaceHostOptions { MaxRunspaces = 1 };
        o.Cmdlets.Add(new System.Management.Automation.Runspaces.SessionStateCmdletEntry("Get-AlwaysBlueTestEcho", typeof(TestEchoCommand), null));
        using var host = new RunspaceHost(o, new MemoryLog());
        var r = await host.InvokeAsync("Get-AlwaysBlueTestEcho -Text hi");
        Assert.False(r.HadErrors, r.ErrorText);
        Assert.Equal("echo:hi", r.Output.Single().BaseObject?.ToString());
    }

    [System.Management.Automation.Cmdlet(System.Management.Automation.VerbsCommon.Get, "AlwaysBlueTestEcho")]
    public sealed class TestEchoCommand : System.Management.Automation.PSCmdlet
    {
        [System.Management.Automation.Parameter(Mandatory = true)] public string Text { get; set; } = "";
        protected override void ProcessRecord() => WriteObject("echo:" + Text);
    }

    [Fact(Timeout = 120000)]
    public async Task Evergreen_module_imports_and_lists_apps_when_the_clone_is_present()
    {
        var repo = Config.RepoLocator.FindRepoRoot();
        var psd1 = repo is null ? null : Path.Combine(repo, "reference", "evergreen-module", "Evergreen", "Evergreen.psd1");
        var apps = repo is null ? null : Path.Combine(repo, "reference", "evergreen-apps");
        if (psd1 is null || !File.Exists(psd1) || apps is null || !Directory.Exists(apps)) return; // reference clones absent: nothing to test

        var o = new RunspaceHostOptions { MaxRunspaces = 1 };
        o.ModulePaths.Add(psd1);
        o.EnvironmentVariables["EVERGREEN_APPS_PATH"] = apps;
        using var host = new RunspaceHost(o, new MemoryLog());
        var r = await host.InvokeAsync("@(Find-EvergreenApp).Count");
        Assert.False(r.HadErrors, r.ErrorText);
        Assert.True(int.Parse(r.Output.Single().BaseObject!.ToString()!) > 500);
    }

    [Fact]
    public void Installed_the_built_in_modules_come_from_the_runtimes_folder_not_the_apps_own_modules_folder()
    {
        // The installed folder holds AlwaysBlue's modules\ and the SDK's runtimes\win\lib\net8.0\Modules\Microsoft.PowerShell.Utility.
        // Pure (no process environment touched: other test classes open runspaces in parallel).
        var root = Directory.CreateTempSubdirectory("ab-pshome-").FullName;
        var bare = Directory.CreateTempSubdirectory("ab-pshome-bare-").FullName;
        var home = Path.Combine(root, "runtimes", "win", "lib", "net8.0");
        var builtIns = Path.Combine(home, "Modules");
        Directory.CreateDirectory(Path.Combine(builtIns, "Microsoft.PowerShell.Utility"));
        Directory.CreateDirectory(Path.Combine(root, "modules", "AlwaysBlue.Apps"));
        try
        {
            Assert.Equal((home, builtIns + @";C:\Somewhere\Modules"), RunspaceHost.BundledPowerShellHome(root, null, @"C:\Somewhere\Modules"));
            Assert.Equal((home, builtIns), RunspaceHost.BundledPowerShellHome(root, "", null));
            // A PSHOME someone set is kept, and the folder is added once only.
            Assert.Equal((@"C:\Theirs", builtIns + ";x"), RunspaceHost.BundledPowerShellHome(root, @"C:\Theirs", builtIns + ";x"));
            // A folder without the SDK's modules (a framework-dependent build) changes nothing.
            Assert.Equal(((string?)null, (string?)"x"), RunspaceHost.BundledPowerShellHome(bare, null, "x"));
        }
        finally
        {
            Directory.Delete(root, true);
            Directory.Delete(bare, true);
        }
    }
}
