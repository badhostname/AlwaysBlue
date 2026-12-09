// AlwaysBlue.Core: the four stage adapters. Each one is a thin call into the
// AlwaysBlue.Pipeline PowerShell module, which is where discovery selection,
// version policy, download verification, the bundle upgrade, the Prepare
// steps and the wrap actually live, so a technician can run every stage by
// hand in a console. C# keeps what belongs to orchestration: resume
// decisions from the state store, folder conventions, error mapping.
using System.Management.Automation;
using System.Security.Cryptography;
using System.Text.Json;
using AlwaysBlue.Catalog;
using AlwaysBlue.PowerShell;
using AlwaysBlue.Scheduling;
using AlwaysBlue.State;

namespace AlwaysBlue.Pipeline;

/// <summary>Maps a failed PowerShell invocation to the typed error the orchestrator understands.</summary>
public static class PsErrors
{
    public static AlwaysBlueException ToException(PsInvocationResult r, string fallbackCode, string context)
    {
        var code = r.FirstErrorCode ?? fallbackCode;
        var cls = ErrorCodes.ClassOf(code);
        var text = r.ErrorText;
        // An AlwaysBlue cmdlet's message starts with "[ABnnnn] "; the exception carries the code and every display adds it once.
        var own = System.Text.RegularExpressions.Regex.Match(text, @"^\[AB\d{4}\]\s*");
        var msg = own.Success ? text[own.Length..] : $"{context}: {text}";
        return new AlwaysBlueException(cls, code, msg);
    }

    public static string Json(object value) => JsonSerializer.Serialize(value, CatalogStore.JsonOptions);
}

public static class VersionCandidateMapper
{
    public static VersionCandidate FromPsObject(PSObject o, string provider)
    {
        var uri = o.Str("URI") ?? o.Str("Uri") ?? o.Str("Download") ?? string.Empty;
        return new VersionCandidate
        {
            Version = (o.Str("Version") ?? string.Empty).Trim(),
            Uri = uri.Trim(),
            Filename = o.Str("Filename") ?? o.Str("FileName"),
            Sha256 = o.Str("Sha256")?.Trim().ToLowerInvariant(),
            Size = o.Long("Size"),
            Architecture = o.Str("Architecture"),
            Channel = o.Str("Channel"),
            Type = o.Str("Type") ?? o.Str("InstallerType"),
            Language = o.Str("Language"),
            Platform = o.Str("Platform"),
            Release = o.Str("Release"),
            Date = o.Date("Date"),
            Scope = o.Str("Scope"),
            InstallerType = o.Str("InstallerType"),
            Publisher = o.Str("Publisher"),
            ManifestUrl = o.Str("ManifestUrl"),
            Provider = provider,
            Raw = o.AllProperties(),
        };
    }
}

