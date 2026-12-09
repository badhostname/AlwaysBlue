// AlwaysBlue: the sign-in gate in front of a run that may publish. The pure
// part (which apps a run takes, which tenants they publish to, which of those
// need the technician's sign-in) is testable without MSAL; the gate itself
// signs in silently first and prompts only for what is missing, and cancels
// the run when the technician cancels a prompt.
using AlwaysBlue.Catalog;
using AlwaysBlue.Config;
using AlwaysBlue.Models;
using AlwaysBlue.Pipeline;
using AlwaysBlue.Scheduling;
using AlwaysBlue.State;

namespace AlwaysBlue.Services;

public static class RunSignIn
{
    /// <summary>The apps a run with these options takes, the orchestrator's way (enabled and due, or the named ones, or every enabled app when forced).</summary>
    public static IReadOnlyList<CatalogEntry> AppsInRun(IEnumerable<CatalogEntry> entries, RunOptions options, Func<string, AppState> state, DateTimeOffset nowUtc)
    {
        var explicitNames = options.Names is { Length: > 0 };
        return entries
            .Where(e => e.Enabled || explicitNames)
            .Where(e => !explicitNames || options.Names!.Any(n => string.Equals(n, e.Name, StringComparison.OrdinalIgnoreCase)))
            .Where(e => ScheduleEvaluator.IsDue(e.Schedule, state(e.Name), nowUtc, options.Force || explicitNames))
            .ToList();
    }

    /// <summary>True when the run reaches the Publish stage (no StopAfter, or one at or after Publish).</summary>
    public static bool ReachesPublish(RunOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.StopAfter)) return true;
        var order = StageNames.Order.ToList();
        var stop = order.FindIndex(s => string.Equals(s, options.StopAfter, StringComparison.OrdinalIgnoreCase));
        var publish = order.IndexOf(StageNames.Publish);
        return stop < 0 || stop >= publish;
    }

    /// <summary>
    /// The tenants the technician must be signed in to before this run, from
    /// alwaysblue.json alone: the same as the overload below over an
    /// environment that knows no bundle.
    /// </summary>
    public static IReadOnlyList<TenantConfig> TenantsToSignIn(AlwaysBlueConfig config, IEnumerable<CatalogEntry> appsInRun, RunOptions options)
        => TenantsToSignIn(config, BundleEnvironment.Collect(config, Array.Empty<CatalogEntry>()), appsInRun, options);

    /// <summary>
    /// The tenants the technician must be signed in to before this run: for
    /// every app with Publish on, the Interactive / DeviceCode tenants a run
    /// of it meets (<see cref="KnownEnvironment.TenantsFor"/>: the policy's
    /// own targets, else the tenants its bundles carry, else every configured
    /// tenant), so a bundle that names DEV and PROD prompts for both even when
    /// alwaysblue.json has neither. A target nobody knows (not in the file,
    /// not in a bundle) is left to the run to report. Each tenant once, in
    /// the environment's order (alwaysblue.json's first). Empty when
    /// Features.Publish is off or the run stops before Publish.
    /// </summary>
    public static IReadOnlyList<TenantConfig> TenantsToSignIn(AlwaysBlueConfig config, KnownEnvironment known, IEnumerable<CatalogEntry> appsInRun, RunOptions options)
    {
        if (!config.Features.Publish || !ReachesPublish(options)) return Array.Empty<TenantConfig>();
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in appsInRun.Where(a => a.Publish.Enabled && a.Packaging.Enabled))
            foreach (var t in known.TenantsFor(app))
                wanted.Add(t.Key.Trim());
        return known.Tenants
            .Select(k => k.Tenant)
            .Where(t => AuthFlows.NeedsSignIn(AuthFlows.Parse(t.AuthFlow)))
            .Where(t => wanted.Contains(t.Key))
            .ToList();
    }

    /// <summary>
    /// Before a run: a valid token for every tenant in <paramref name="tenants"/>,
    /// silently when the cache allows, else with the tenant's sign-in (WAM /
    /// browser / device code), pinned to the tenant. Returns false when the
    /// technician cancelled a prompt (the run must not start), or when the token
    /// lacks a permission the publish needs (the tenant has not consented), and
    /// says why in <paramref name="reason"/>.
    /// </summary>
    public static async Task<(bool Ok, string? Reason)> EnsureSignedInAsync(IAuthSession auth, IReadOnlyList<TenantConfig> tenants, CancellationToken ct = default)
    {
        foreach (var tenant in tenants)
        {
            var name = string.IsNullOrWhiteSpace(tenant.Name) ? tenant.Key : tenant.Name;
            try
            {
                var token = await auth.TryGetTokenAsync(tenant, ct).ConfigureAwait(false);
                if (token is null)
                {
                    if (!auth.IsAvailable) return (false, $"Sign in to {name} is needed to publish, and sign-in is not available in this session.");
                    token = await auth.SignInAsync(tenant, interactive: false, ct).ConfigureAwait(false);
                }
                if (MissingPermissions(tenant, token) is { Length: > 0 } missing)
                    return (false, $"The run was cancelled: signed in to {name} as {token.UserPrincipalName}, but the tenant has not granted {GraphScopes.Words(missing)}, so publishing to it would fail. An administrator must consent to it first.");
            }
            catch (OperationCanceledException)
            {
                return (false, $"The run was cancelled: sign in to {name} was cancelled. Apps in this run publish to that tenant.");
            }
            catch (Exception ex)
            {
                return (false, $"The run was cancelled: sign in to {name} failed. {ex.Message}");
            }
        }
        return (true, null);
    }

    /// <summary>
    /// The permissions a publish to the tenant needs that the token does not carry. Entra puts every
    /// scope the tenant consented to for the client into the token, so an empty answer means the
    /// publish can go; a token that names no scopes at all (an unknown issuer) is not judged.
    /// </summary>
    public static string[] MissingPermissions(TenantConfig tenant, MsalTokenResult token)
        => token.Scopes.Length == 0 ? Array.Empty<string>() : GraphScopes.Missing(token.Scopes, GraphScopes.For(tenant));
}
