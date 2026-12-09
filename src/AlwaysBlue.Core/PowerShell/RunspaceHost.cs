// AlwaysBlue.Core: the one PowerShell host. A RunspacePool with Evergreen,
// AlwaysBlue.Apps and (when present) Wrapp.Packager imported, the pattern of
// Wrapp.GUI/Services/PowerShellService.cs: scripts run on pooled runspaces,
// every call clears the globals Wrapp's token bridge may have injected, and
// Write-WrappStep objects on the output stream are lifted into progress.
using System.Collections;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using AlwaysBlue.Logging;

namespace AlwaysBlue.PowerShell;

public sealed class RunspaceHostOptions
{
    public List<string> ModulePaths { get; } = new();
    public Dictionary<string, string> EnvironmentVariables { get; } = new(StringComparer.OrdinalIgnoreCase);
    public int MaxRunspaces { get; set; } = 3;

    /// <summary>Cmdlets implemented in .NET that every runspace sees without a module import (the GUI's Invoke-WrappTokenRefresh).</summary>
    public List<SessionStateCmdletEntry> Cmdlets { get; } = new();
}

public sealed class PsInvocationResult
{
    public List<PSObject> Output { get; } = new();
    public List<PSObject> Steps { get; } = new();
    public List<string> Errors { get; } = new();
    /// <summary>FullyQualifiedErrorId of each error, in order. AlwaysBlue cmdlets put their AB code first ("AB4004,Invoke-AlwaysBluePrepare").</summary>
    public List<string> ErrorIds { get; } = new();
    public List<string> Warnings { get; } = new();
    public List<string> Verbose { get; } = new();
    public List<string> Information { get; } = new();
    public bool HadErrors => Errors.Count > 0;
    public TimeSpan Duration { get; internal set; }

    public string ErrorText => string.Join(Environment.NewLine, Errors);

    private static readonly System.Text.RegularExpressions.Regex CodeRx = new(@"\bAB\d{4}\b", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>The first AB error code found in the error ids or texts, or null.</summary>
    public string? FirstErrorCode
    {
        get
        {
            foreach (var id in ErrorIds) { var m = CodeRx.Match(id); if (m.Success) return m.Value; }
            foreach (var e in Errors) { var m = CodeRx.Match(e); if (m.Success) return m.Value; }
            return null;
        }
    }
}

public sealed class RunspaceHost : IDisposable
{
    /// <summary>
    /// Every script runs inside this wrapper: the body becomes a script block
    /// invoked with the caller's parameters, and the finally clears the
    /// globals Wrapp's token bridge may have injected, on the same runspace
    /// the body used (a pooled runspace is not pinned between invocations).
    /// </summary>
    private const string Wrapper = @"
param([string]$__Body, [hashtable]$__Params, [object[]]$__TokenMap)
$__sb = [scriptblock]::Create($__Body)
if ($__TokenMap -and $__TokenMap.Count -gt 0) {
    $Global:WrappTokenMap = @{}
    foreach ($__e in $__TokenMap) { $Global:WrappTokenMap[[string]$__e.TenantId] = $__e }
}
try {
    if ($__Params -and $__Params.Count -gt 0) { & $__sb @__Params } else { & $__sb }
}
finally {
    Remove-Variable -Scope Global -Name AccessToken, AuthenticationHeader, AccessTokenTenantID, WrappMsalRefreshHandle, WrappTokenMap -ErrorAction SilentlyContinue
}
";

    private readonly RunspaceHostOptions _options;
    private readonly IAbLog _log;
    private readonly Lazy<RunspacePool> _pool;
    private bool _disposed;

    public RunspaceHost(RunspaceHostOptions options, IAbLog log)
    {
        _options = options;
        _log = log;
        _pool = new Lazy<RunspacePool>(CreatePool, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public IReadOnlyList<string> ModulePaths => _options.ModulePaths;

    /// <summary>
    /// Asked before every call for the tokens a signed-in technician holds. Each entry is one tenant
    /// (properties TenantId, AccessToken, ExpiresOnUtc, Scopes, ClientId, RefreshHandle: the contract of
    /// Wrapp's Use-WrappTenantToken) and becomes $Global:WrappTokenMap[TenantId] for that call only; the
    /// wrapper clears the map afterwards. Null or empty = the call signs in on its own, as it does today.
    /// </summary>
    public Func<IReadOnlyList<PSObject>?>? TokenMapProvider { get; set; }

    /// <summary>
    /// PowerShell finds its own built-in modules (Microsoft.PowerShell.Utility...) under $PSHOME\Modules, and $PSHOME
    /// defaults to the exe's folder. Installed, that folder holds AlwaysBlue's own modules\ (Windows names ignore case),
    /// so the built-ins were never found and every call failed. The SDK ships them under runtimes\win\lib\net8.0\Modules:
    /// point $PSHOME there and put that folder first on PSModulePath, as Wrapp's PowerShellService does.
    /// </summary>
    internal static void UseBundledPowerShellHome(string baseDirectory)
    {
        var (psHome, psModulePath) = BundledPowerShellHome(baseDirectory,
            Environment.GetEnvironmentVariable("PSHOME"), Environment.GetEnvironmentVariable("PSModulePath"));
        Environment.SetEnvironmentVariable("PSHOME", psHome);
        Environment.SetEnvironmentVariable("PSModulePath", psModulePath);
    }

    /// <summary>
    /// What $PSHOME and PSModulePath become for an exe in <paramref name="baseDirectory"/>: unchanged unless the SDK's
    /// built-in modules are there; then PSHOME (when unset) is their folder's parent and that folder leads PSModulePath once.
    /// </summary>
    internal static (string? PsHome, string? PsModulePath) BundledPowerShellHome(string baseDirectory, string? psHome, string? psModulePath)
    {
        var home = Path.Combine(baseDirectory, "runtimes", "win", "lib", "net8.0");
        var builtIns = Path.Combine(home, "Modules");
        if (!Directory.Exists(Path.Combine(builtIns, "Microsoft.PowerShell.Utility"))) return (psHome, psModulePath);
        var path = psModulePath ?? "";
        if (!path.Split(';').Any(p => string.Equals(p.TrimEnd('\\'), builtIns, StringComparison.OrdinalIgnoreCase)))
            path = builtIns + (path.Length > 0 ? ";" + path : "");
        return (string.IsNullOrEmpty(psHome) ? home : psHome, path);
    }

    private RunspacePool CreatePool()
    {
        foreach (var (k, v) in _options.EnvironmentVariables)
            Environment.SetEnvironmentVariable(k, v);
        UseBundledPowerShellHome(AppContext.BaseDirectory);

        var iss = InitialSessionState.CreateDefault2();
        iss.ExecutionPolicy = Microsoft.PowerShell.ExecutionPolicy.Bypass;
        iss.ThreadOptions = PSThreadOptions.Default;
        var existing = _options.ModulePaths.Where(p => File.Exists(p) || Directory.Exists(p)).ToArray();
        if (existing.Length > 0) iss.ImportPSModule(existing);
        foreach (var cmdlet in _options.Cmdlets) iss.Commands.Add(cmdlet);
        foreach (var missing in _options.ModulePaths.Except(existing))
            _log.Warn($"PowerShell: module path not found, not imported: {missing}", "RunspaceHost");

        var pool = RunspaceFactory.CreateRunspacePool(iss);
        pool.SetMaxRunspaces(Math.Max(1, _options.MaxRunspaces));
        pool.Open();
        _log.Info($"PowerShell: runspace pool open (max {_options.MaxRunspaces}); modules: {string.Join(", ", existing.Select(Path.GetFileName))}", "RunspaceHost");
        return pool;
    }

    /// <summary>Opens the pool now (it imports the modules) instead of on the first call. Call off the UI thread.</summary>
    public void WarmUp()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _ = _pool.Value;
    }

    /// <summary>Runs a script with named parameters on a pooled runspace. Cancellation stops the pipeline.</summary>
    public async Task<PsInvocationResult> InvokeAsync(
        string script,
        IReadOnlyDictionary<string, object?>? parameters = null,
        IProgress<string>? status = null,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var result = new PsInvocationResult();
        var sw = System.Diagnostics.Stopwatch.StartNew();

        using var ps = System.Management.Automation.PowerShell.Create();
        ps.RunspacePool = _pool.Value;
        var bound = new Hashtable(StringComparer.OrdinalIgnoreCase);
        if (parameters is not null)
            foreach (var (k, v) in parameters) bound[k] = ToPowerShell(v);
        var tokenMap = TokenMapProvider?.Invoke();
        ps.AddScript(Wrapper).AddParameter("__Body", script).AddParameter("__Params", bound)
          .AddParameter("__TokenMap", tokenMap is { Count: > 0 } ? tokenMap.ToArray() : null);

        var output = new PSDataCollection<PSObject>();
        output.DataAdded += (_, e) =>
        {
            var item = output[e.Index];
            if (item?.Properties["_Type"]?.Value?.ToString() == "WrappStep")
            {
                result.Steps.Add(item);
                var step = item.Properties["Step"]?.Value?.ToString();
                var kind = item.Properties["Kind"]?.Value?.ToString();
                var detail = item.Properties["Detail"]?.Value?.ToString();
                status?.Report($"{step} {kind}{(string.IsNullOrEmpty(detail) ? "" : ": " + detail)}");
            }
        };
        ps.Streams.Warning.DataAdded += (_, e) => result.Warnings.Add(ps.Streams.Warning[e.Index].Message);
        ps.Streams.Verbose.DataAdded += (_, e) => result.Verbose.Add(ps.Streams.Verbose[e.Index].Message);
        ps.Streams.Information.DataAdded += (_, e) =>
        {
            var msg = ps.Streams.Information[e.Index].MessageData?.ToString() ?? string.Empty;
            result.Information.Add(msg);
            status?.Report(msg);
        };
        ps.Streams.Error.DataAdded += (_, e) =>
        {
            var er = ps.Streams.Error[e.Index];
            result.Errors.Add(FormatError(er));
            result.ErrorIds.Add(er.FullyQualifiedErrorId ?? string.Empty);
        };

        using var reg = ct.Register(() =>
        {
            try { ps.BeginStop(null, null); } catch (Exception) { }
        });

        // Synchronous Invoke on a worker thread (the Wrapp PowerShellService pattern):
        // BeginInvoke/EndInvoke with an output collection was observed to never complete
        // on a pooled runspace, while Invoke completes and honours Stop.
        try
        {
            await Task.Run(() => ps.Invoke<PSObject>(null, output), CancellationToken.None).ConfigureAwait(false);
        }
        catch (PipelineStoppedException)
        {
            ct.ThrowIfCancellationRequested();
            throw;
        }
        catch (RuntimeException ex)
        {
            result.Errors.Add(ex.ErrorRecord is not null ? FormatError(ex.ErrorRecord) : ex.Message);
            result.ErrorIds.Add(ex.ErrorRecord?.FullyQualifiedErrorId ?? string.Empty);
        }

        ct.ThrowIfCancellationRequested();
        foreach (var o in output)
            if (o is not null && o.Properties["_Type"]?.Value?.ToString() != "WrappStep") result.Output.Add(o);

        result.Duration = sw.Elapsed;
        return result;
    }

    private static string FormatError(ErrorRecord er)
    {
        var pos = er.InvocationInfo?.PositionMessage;
        var text = er.Exception?.Message ?? er.ToString();
        // An AlwaysBlue cmdlet's error ("[ABnnnn] ...") already says what failed; the script position adds only noise.
        if (text.StartsWith("[AB", StringComparison.Ordinal)) return text;
        return string.IsNullOrWhiteSpace(pos) ? text : $"{text} {pos.Replace(Environment.NewLine, " ")}";
    }

    private static object? ToPowerShell(object? value) => value switch
    {
        null => null,
        IReadOnlyDictionary<string, string> d => ToHashtable(d),
        IReadOnlyDictionary<string, object?> d => ToHashtable(d),
        _ => value,
    };

    private static Hashtable ToHashtable<T>(IReadOnlyDictionary<string, T> d)
    {
        var h = new Hashtable(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in d) h[k] = v;
        return h;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_pool.IsValueCreated)
        {
            try { _pool.Value.Close(); _pool.Value.Dispose(); } catch (Exception) { }
        }
    }
}

/// <summary>Reads properties off the PSObjects app functions return.</summary>
public static class PsObjectExtensions
{
    public static string? Str(this PSObject o, string name)
    {
        var p = o.Properties[name];
        if (p is null) return null;
        var v = p.Value;
        if (v is PSObject inner) v = inner.BaseObject;
        return v?.ToString();
    }

    public static long? Long(this PSObject o, string name)
    {
        var s = o.Str(name);
        return long.TryParse(s, out var n) ? n : null;
    }

    public static DateTimeOffset? Date(this PSObject o, string name)
    {
        var p = o.Properties[name];
        if (p is null) return null;
        var v = p.Value is PSObject inner ? inner.BaseObject : p.Value;
        return v switch
        {
            DateTime dt => new DateTimeOffset(dt.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(dt, DateTimeKind.Utc) : dt),
            DateTimeOffset dto => dto,
            string s when DateTimeOffset.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var d) => d,
            _ => null,
        };
    }

    public static bool Bool(this PSObject o, string name)
    {
        var p = o.Properties[name];
        var v = p?.Value is PSObject inner ? inner.BaseObject : p?.Value;
        return v switch { bool b => b, string s => string.Equals(s, "True", StringComparison.OrdinalIgnoreCase), _ => false };
    }

    public static PSObject? Obj(this PSObject o, string name)
    {
        var v = o.Properties[name]?.Value;
        return v switch { null => null, PSObject p => p, _ => PSObject.AsPSObject(v) };
    }

    /// <summary>An array property's items as PSObjects (one item or none are fine too).</summary>
    public static IReadOnlyList<PSObject> Objects(this PSObject o, string name)
    {
        var v = o.Properties[name]?.Value;
        if (v is PSObject p) v = p.BaseObject;
        return v switch
        {
            null => Array.Empty<PSObject>(),
            string => new[] { PSObject.AsPSObject(v) },
            System.Collections.IEnumerable e => e.Cast<object?>().Where(x => x is not null).Select(x => x as PSObject ?? PSObject.AsPSObject(x!)).ToList(),
            _ => new[] { PSObject.AsPSObject(v) },
        };
    }

    public static IReadOnlyList<string> Strings(this PSObject o, string name)
    {
        var v = o.Properties[name]?.Value;
        if (v is PSObject p) v = p.BaseObject;
        return v switch
        {
            null => Array.Empty<string>(),
            string s => new[] { s },
            System.Collections.IEnumerable e => e.Cast<object?>().Select(x => (x is PSObject q ? q.BaseObject : x)?.ToString() ?? string.Empty).ToList(),
            _ => new[] { v.ToString() ?? string.Empty },
        };
    }

    public static IReadOnlyDictionary<string, string?> AllProperties(this PSObject o)
    {
        var d = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in o.Properties)
        {
            try { d[p.Name] = p.Value is PSObject inner ? inner.BaseObject?.ToString() : p.Value?.ToString(); }
            catch (Exception) { d[p.Name] = null; }
        }
        return d;
    }
}
