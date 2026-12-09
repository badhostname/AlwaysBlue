// Ported from Wrapp: src/Wrapp.GUI/Services/InvokeWrappTokenRefreshCommand.cs - keep near-verbatim; port fixes by diff.
// AlwaysBlue: registered through PipelineBuilder's configureHost
// (RunspaceHostOptions.Cmdlets) instead of Wrapp's PowerShellService.CreatePool;
// the refresh is pinned to the entry's tenant and reported to the registry, and
// when the silent refresh needs the technician the GUI is asked to sign in
// again (MsalRefreshRegistry.SignInRequired) before the module's own tiers.
using System.Management.Automation;
using Microsoft.Identity.Client;

namespace AlwaysBlue.Services;

/// <summary>
/// PowerShell cmdlet that performs a silent MSAL token refresh on behalf of a
/// PS script, without ever giving PS direct access to the live
/// <see cref="IPublicClientApplication"/>.
///
/// The cmdlet receives an opaque handle GUID produced by
/// <see cref="MsalRefreshRegistry.Register"/>; it looks up the registered
/// IPCA / IAccount / scopes tuple and calls <c>AcquireTokenSilent</c> with
/// <c>WithForceRefresh(true)</c>. The result is emitted as a PSCustomObject
/// matching the shape Wrapp.Packager's Invoke-TokenRefreshIfNeeded reads
/// (AccessToken, ExpiresOn, Scopes, TenantId).
/// </summary>
[Cmdlet(VerbsLifecycle.Invoke, "WrappTokenRefresh")]
[OutputType(typeof(PSObject))]
public sealed class InvokeWrappTokenRefreshCommand : PSCmdlet
{
    [Parameter(Mandatory = true)]
    [ValidateNotNullOrEmpty]
    public string Handle { get; set; } = string.Empty;

    protected override void ProcessRecord()
    {
        if (!Guid.TryParse(Handle, out var handleGuid))
        {
            WriteError(new ErrorRecord(
                new ArgumentException("Handle must be a GUID-shaped string."),
                "InvalidHandle",
                ErrorCategory.InvalidArgument,
                Handle));
            return;
        }

        if (!MsalRefreshRegistry.TryGet(handleGuid, out var ctx))
        {
            // No matching entry -- treat as "refresh capability not available"
            // so the PS caller can fall through to the next tier (the module's
            // own refresh or interactive re-auth). A warning, not an error, so
            // the pipeline does not blow up.
            WriteWarning("Invoke-WrappTokenRefresh: handle not registered (refresh capability not available).");
            return;
        }

        try
        {
            var request = ctx.App
                .AcquireTokenSilent(ctx.Scopes, ctx.Account)
                .WithForceRefresh(true);
            if (!string.IsNullOrWhiteSpace(ctx.TenantId))
                request = request.WithTenantId(ctx.TenantId);
            var authResult = request
                .ExecuteAsync()
                .GetAwaiter()
                .GetResult();

            if (authResult is null || string.IsNullOrEmpty(authResult.AccessToken))
            {
                WriteWarning("Invoke-WrappTokenRefresh: AcquireTokenSilent returned no token.");
                return;
            }

            AppLogger.Info($"[MSAL] Token refreshed mid-run for tenant {authResult.TenantId} (expires {authResult.ExpiresOn.UtcDateTime:HH:mm:ss} UTC)");
            MsalRefreshRegistry.NotifyRefreshed(handleGuid, authResult);
            WriteObject(ToOutput(authResult));
        }
        catch (MsalUiRequiredException ex)
        {
            // Silent refresh failed because the user needs to re-auth. Not a
            // bug. With a GUI around, it asks the technician now (the run
            // waits on this thread); without one, or when the prompt is
            // cancelled, the caller falls back to the next tier. The warning
            // stream records the reason without leaking details to the error
            // stream.
            if (MsalRefreshRegistry.SignInRequired is { } signIn)
            {
                AppLogger.Info($"[MSAL] Mid-run refresh for tenant {ctx.TenantId} needs a sign-in ({ex.ErrorCode}); asking the technician");
                WriteWarning($"Invoke-WrappTokenRefresh: the sign-in for tenant {ctx.TenantId} ran out; waiting for the technician to sign in again.");
                AlwaysBlue.Models.MsalTokenResult? fresh = null;
                try { fresh = signIn(handleGuid, ctx.TenantId).GetAwaiter().GetResult(); }
                catch (Exception signInEx) { AppLogger.Warn($"[MSAL] Mid-run sign-in for tenant {ctx.TenantId} failed: {signInEx.Message}"); }
                if (fresh is not null && !string.IsNullOrEmpty(fresh.AccessToken))
                {
                    AppLogger.Info($"[MSAL] Signed in again mid-run for tenant {fresh.TenantId} (expires {fresh.ExpiresOnUtc:HH:mm:ss} UTC)");
                    WriteObject(ToOutput(fresh.AccessToken, new DateTimeOffset(fresh.ExpiresOnUtc, TimeSpan.Zero), fresh.Scopes, fresh.TenantId));
                    return;
                }
            }
            WriteWarning($"Invoke-WrappTokenRefresh: silent refresh requires UI ({ex.ErrorCode}).");
        }
        catch (Exception ex)
        {
            WriteError(new ErrorRecord(
                ex,
                "TokenRefreshFailed",
                ErrorCategory.AuthenticationError,
                Handle));
        }
    }

    /// <summary>The shape Wrapp.Packager's Invoke-TokenRefreshIfNeeded reads (AccessToken, ExpiresOn, Scopes, TenantId).</summary>
    private static PSObject ToOutput(AuthenticationResult authResult)
        => ToOutput(authResult.AccessToken, authResult.ExpiresOn, authResult.Scopes?.ToArray() ?? Array.Empty<string>(), authResult.TenantId);

    private static PSObject ToOutput(string accessToken, DateTimeOffset expiresOn, string[] scopes, string tenantId)
    {
        var output = new PSObject();
        output.Properties.Add(new PSNoteProperty("AccessToken", accessToken));
        output.Properties.Add(new PSNoteProperty("ExpiresOn",   expiresOn));
        output.Properties.Add(new PSNoteProperty("Scopes",      scopes));
        output.Properties.Add(new PSNoteProperty("TenantId",    tenantId));
        return output;
    }
}
