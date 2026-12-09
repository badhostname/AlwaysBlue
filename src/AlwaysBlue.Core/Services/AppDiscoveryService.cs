// AlwaysBlue.Core: raw discovery through the PowerShell host, for the CLI's
// `discover` listing and the GUI. The Discover stage itself asks the
// AlwaysBlue.Pipeline module to select and judge the version
// (Select-AlwaysBlueCandidate, Test-AlwaysBlueVersionPolicy).
using AlwaysBlue.Catalog;
using AlwaysBlue.Logging;
using AlwaysBlue.Pipeline;
using AlwaysBlue.PowerShell;
using AlwaysBlue.Sources;

namespace AlwaysBlue.Services;

public sealed class AppDiscoveryService
{
    private readonly RunspaceHost _host;
    private readonly IAbLog _log;

    public AppDiscoveryService(RunspaceHost host, IAbLog log)
    {
        _host = host;
        _log = log;
    }

    public static string CommandFor(ProviderKind provider) => SourceKinds.For(provider).DiscoverCommand;

    /// <summary>Every object the app function returned, unfiltered.</summary>
    public async Task<IReadOnlyList<VersionCandidate>> DiscoverAsync(SourceSpec source, IProgress<string>? status, CancellationToken ct)
    {
        var kind = SourceKinds.For(source.Provider);
        var command = kind.DiscoverCommand;
        var described = kind.Describe(source.App);
        var script = $@"
param($Name, $AppParams)
$ErrorActionPreference = 'Stop'
{kind.DiscoverExpression}
";
        var parameters = new Dictionary<string, object?>
        {
            ["Name"] = source.App,
            ["AppParams"] = source.AppParams.Count > 0 ? source.AppParams : null,
        };

        PsInvocationResult result;
        try { result = await _host.InvokeAsync(script, parameters, status, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            throw new AlwaysBlueException(ErrorClass.Transient, ErrorCodes.TransientPowerShell, $"{described} could not run: {ex.Message}", ex);
        }

        foreach (var w in result.Warnings) _log.Warn($"{command} {source.App}: {w}", "Discover");
        if (result.HadErrors) throw PsErrors.ToException(result, ErrorCodes.ProviderFailed, described);

        var list = new List<VersionCandidate>();
        foreach (var o in result.Output)
        {
            if (string.IsNullOrWhiteSpace(o.Str("Version"))) continue;
            if (string.Equals(o.Str("Version"), "RateLimited", StringComparison.OrdinalIgnoreCase))
                throw new AlwaysBlueException(ErrorClass.Provider, ErrorCodes.ProviderRateLimited, $"{described}: the GitHub API rate limit is exhausted (set GitHubToken)");
            var c = VersionCandidateMapper.FromPsObject(o, command);
            if (c.Uri.Length > 0) list.Add(c);
        }
        if (list.Count == 0)
            throw new AlwaysBlueException(ErrorClass.Provider, ErrorCodes.ProviderEmpty, $"{described} returned no objects with Version and URI");
        return list;
    }
}
