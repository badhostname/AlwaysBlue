// AlwaysBlue.Core: every stage failure is typed. The orchestrator maps the
// class to an action (retry, degrade, quarantine, skip, stop the run) and the
// notifier maps it to an event.
namespace AlwaysBlue.Pipeline;

public enum ErrorClass
{
    /// <summary>AB1xxx: network, 429, 5xx, Graph throttling. Retried inside the stage, then the app fails for this run.</summary>
    Transient,
    /// <summary>AB2xxx: empty result, parse error, rate limited. Counts toward Degraded.</summary>
    Provider,
    /// <summary>AB3xxx: hash, signature or MSI mismatch. Quarantined, never retried automatically.</summary>
    Integrity,
    /// <summary>AB4xxx: catalog or bundle validation. The app is skipped until the file is fixed.</summary>
    Validation,
    /// <summary>AB5xxx: Graph error, collision, DP failure. The bundle is kept and publish retried next tick.</summary>
    Publish,
    /// <summary>AB9xxx: config, lock, secret resolution. Ends the run with exit code 2.</summary>
    Fatal,
}

public static class ErrorCodes
{
    public const string TransientHttp = "AB1001";
    public const string TransientTimeout = "AB1002";
    public const string TransientPowerShell = "AB1003";
    /// <summary>The SMTP server refused or dropped the message; the notification is retried by the next run that reaches it.</summary>
    public const string TransientSmtp = "AB1004";
    /// <summary>The data root's drive is too full for the download (Retention.MinFreeSpaceGB); the slot retries once space is freed.</summary>
    public const string TransientDiskSpace = "AB1005";

    public const string ProviderEmpty = "AB2001";
    public const string ProviderRateLimited = "AB2002";
    public const string ProviderFailed = "AB2003";
    public const string ProviderUnparsableVersion = "AB2004";
    public const string ProviderNoMatch = "AB2005";

    public const string IntegritySize = "AB3001";
    public const string IntegritySha256 = "AB3002";
    public const string IntegritySignature = "AB3003";
    public const string IntegritySigner = "AB3004";
    /// <summary>The version the installer carries (.msi, .exe, .msix...) differs from the discovered one (Integrity.InstallerVersion).</summary>
    public const string IntegrityInstallerVersion = "AB3005";
    public const string IntegrityScan = "AB3006";
    public const string IntegrityMissingHash = "AB3007";
    /// <summary>A policy's own check (Integrity.Checks) failed: a version inside the download differs, an inner file's hash or signature is wrong, a script threw.</summary>
    public const string IntegrityCheck = "AB3008";

    public const string ValidationCatalog = "AB4001";
    public const string ValidationBundle = "AB4002";
    public const string ValidationWrappConfig = "AB4003";
    public const string ValidationPrepareStep = "AB4004";
    public const string ValidationBundleSource = "AB4005";
    public const string ValidationWrap = "AB4006";
    public const string ValidationPublishRouting = "AB4007";
    public const string ValidationDetection = "AB4008";
    /// <summary>A mail template (&lt;Event&gt;.html, .txt or .subject.txt) is missing from the module and the override folder.</summary>
    public const string ValidationMailTemplate = "AB4009";
    public const string ValidationNotImplemented = "AB4099";

    public const string PublishGraph = "AB5001";
    public const string PublishCollision = "AB5002";
    public const string PublishConfigMgr = "AB5003";
    /// <summary>Undo refused: the app carries assignments AlwaysBlue did not create (use --force to remove them all).</summary>
    public const string PublishRollbackRefused = "AB5004";
    /// <summary>Undo failed: an assignment or the app could not be removed.</summary>
    public const string PublishRollbackFailed = "AB5005";
    /// <summary>The read-back after a publish found no such app, or an undo had nothing to remove.</summary>
    public const string PublishReadBack = "AB5006";

    public const string FatalConfig = "AB9001";
    public const string FatalLock = "AB9002";
    public const string FatalSecret = "AB9003";
    public const string FatalPowerShell = "AB9004";
    /// <summary>The code-signing certificate (Signing.CertThumbprint) is missing, has no private key, or a script could not be signed.</summary>
    public const string FatalSigning = "AB9005";
    /// <summary>A Graph token could not be acquired (token endpoint refused, certificate missing, no managed identity).</summary>
    public const string FatalAuth = "AB9006";
    /// <summary>The secrets provider is not available (SecretManagement not installed, CredMan off Windows).</summary>
    public const string FatalSecretProvider = "AB9007";
    /// <summary>A run died (a crash, a kill, a power cut) before finishing an app; the next run put the app's slot back and counts it as a failed try.</summary>
    public const string FatalInterrupted = "AB9008";

    /// <summary>The class an AB code belongs to, from its first digit (AB3xxx: Integrity...); an unknown or missing code reads as Transient.</summary>
    public static ErrorClass ClassOf(string? code)
        => code is { Length: >= 3 }
            ? code[2] switch
            {
                '1' => ErrorClass.Transient,
                '2' => ErrorClass.Provider,
                '3' => ErrorClass.Integrity,
                '4' => ErrorClass.Validation,
                '5' => ErrorClass.Publish,
                '9' => ErrorClass.Fatal,
                _ => ErrorClass.Transient,
            }
            : ErrorClass.Transient;
}

public sealed class AlwaysBlueException : Exception
{
    public ErrorClass Class { get; }
    public string Code { get; }
    public string? Stage { get; init; }

    public AlwaysBlueException(ErrorClass cls, string code, string message, Exception? inner = null)
        : base(message, inner)
    {
        Class = cls;
        Code = code;
    }

    public override string ToString() => $"[{Code}] {Message}";
}
