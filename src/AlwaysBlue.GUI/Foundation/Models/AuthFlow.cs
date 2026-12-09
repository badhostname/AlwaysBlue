// Ported from Wrapp: src/Wrapp.GUI/Models/Enums/AuthFlow.cs - keep near-verbatim; port fixes by diff.
// AlwaysBlue: ManagedIdentity is added (alwaysblue.json allows it); the enum
// maps the AuthFlow strings of TenantConfig, and the helpers say which flows
// need a technician's sign-in in the GUI (the app-only flows are handled on
// the PowerShell side, by Wrapp.Packager's own sign-in).
namespace AlwaysBlue.Models;

/// <summary>
/// MSAL authentication flow selected per tenant for acquiring tokens against
/// Microsoft Graph. Serialises as the Pascal-case member name so the
/// PowerShell side and alwaysblue.json keep the same words.
/// </summary>
public enum AuthFlow
{
    /// <summary>Interactive sign-in (WAM broker, browser fallback): the technician's own account.</summary>
    Interactive,
    /// <summary>Device code flow: a code to enter on another device.</summary>
    DeviceCode,
    /// <summary>App-only: a client secret (resolved on the PowerShell side).</summary>
    ClientSecret,
    /// <summary>App-only: a client certificate.</summary>
    ClientCert,
    /// <summary>App-only: the machine's managed identity.</summary>
    ManagedIdentity,
}

public static class AuthFlows
{
    /// <summary>The flow a TenantConfig.AuthFlow string names; an unknown or empty string reads as Interactive (alwaysblue.json's validation reports it).</summary>
    public static AuthFlow Parse(string? value)
        => Enum.TryParse<AuthFlow>(value?.Trim(), ignoreCase: true, out var flow) ? flow : AuthFlow.Interactive;

    /// <summary>True for the flows a technician signs in to from the GUI.</summary>
    public static bool NeedsSignIn(AuthFlow flow) => flow is AuthFlow.Interactive or AuthFlow.DeviceCode;

    /// <summary>Plain words for the Settings card and the account flyout.</summary>
    public static string Friendly(AuthFlow flow) => flow switch
    {
        AuthFlow.Interactive     => "Sign in with your account",
        AuthFlow.DeviceCode      => "Sign in with a device code",
        AuthFlow.ClientSecret    => "App-only (client secret)",
        AuthFlow.ClientCert      => "App-only (certificate)",
        AuthFlow.ManagedIdentity => "App-only (managed identity)",
        _                        => flow.ToString(),
    };
}
