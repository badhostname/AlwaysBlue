// Ported from Unwrapped: src/Unwrapped.GUI/ViewModels/SettingsViewModel.cs - keep near-verbatim; port fixes by diff.
// AlwaysBlue: trimmed to Appearance (theme) and Logging (verbose UI trace),
// plus a read-only Pipeline configuration card. The data folder and the log
// level are SHOWN, not edited: the pipeline reads its data folder from
// alwaysblue.json (Paths.DataRoot) and the logger its level from
// ALWAYSBLUE_LOG_LEVEL / appsettings.json, never from settings.json, so an
// editable box here would pretend to change something it does not. The
// update channel, the privacy card and the sync scope return with their
// phases; the tenants, ConfigMgr sites and domains are edited the way Wrapp
// does it (EnvironmentEditorViewModel, written to alwaysblue.json); the
// policy accessor is replaced by an always-editable one so the XAML keeps
// its IsEnabled bindings.
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AlwaysBlue.Config;
using AlwaysBlue.Models;
using AlwaysBlue.Services;

namespace AlwaysBlue.ViewModels;

public partial class SettingsViewModel : StatusViewModelBase
{
    /// <summary>Notifications on this PC (saved at once, not by Save Settings).</summary>
    public ToastSettings Toasts { get; } = new();

    private readonly AppSettings _settings;
    private readonly AlwaysBlueConfig? _config;
    private readonly IAuthSession? _auth;

    public string[] AvailableThemes { get; }

    [ObservableProperty] private string _selectedTheme;
    [ObservableProperty] private bool _verboseUiTrace;

    /// <summary>Policy lock state for the XAML: <c>IsEnabled="{Binding Policy[Theme].IsEditable}"</c>. Nothing is locked in this phase.</summary>
    public SettingsUiStateAccessor Policy { get; } = new();

    /// <param name="config">The pipeline configuration the GUI runs with (CorePipelineService.Config); null shows "unknown".</param>
    /// <param name="auth">The technician's sign-in, for the tenants' status; null shows them without one.</param>
    /// <param name="environment">The Tenants / Sites / Domains editors; null (no configuration) hides them.</param>
    public SettingsViewModel(AppSettings settings, AlwaysBlueConfig? config = null, IAuthSession? auth = null, EnvironmentEditorViewModel? environment = null)
    {
        _settings = settings;
        _config = config;
        _auth = auth;
        Environment = environment ?? (config is null ? null : new EnvironmentEditorViewModel(config, auth));
        AvailableThemes = ThemeService.Available().Select(t => t.Name).ToArray();
        _selectedTheme   = settings.Theme;
        _verboseUiTrace  = settings.VerboseUiTrace;
    }

    /// <summary>The Updates card: this version, a check of the release feed, Update and restart.</summary>
    public UpdatesViewModel Updates { get; } = new();

    // -----------------------------------------------------------------------
    // Tenants, ConfigMgr sites and domains (alwaysblue.json, plus what the bundles carry)
    // -----------------------------------------------------------------------

    /// <summary>The editors over alwaysblue.json's Tenants, Sites and Domains; null when there is no configuration to edit.</summary>
    public EnvironmentEditorViewModel? Environment { get; }

    public bool HasEnvironment => Environment is not null;

    /// <summary>Where the technician's sign-ins are kept (DPAPI-protected, this Windows account only).</summary>
    public string MsalCachePathText => _auth?.CachePath ?? PlatformConfig.MsalCachePath;

    // -----------------------------------------------------------------------
    // Pipeline configuration (read-only)
    // -----------------------------------------------------------------------

    /// <summary>The alwaysblue.json in use, or a note that built-in defaults apply.</summary>
    public string ConfigFileText => _config is null ? "Unknown"
        : _config.ConfigPath ?? "None found: built-in defaults are in use";

    public bool HasConfigFile => _config?.ConfigPath is not null;

    /// <summary>Where downloads, bundles, packages and run history go (Paths.DataRoot, resolved).</summary>
    public string DataRootText => _config?.Paths.ResolvedDataRoot is { Length: > 0 } p ? p : "Unknown";

    /// <summary>Where the app policies are (Paths.CatalogPath, resolved).</summary>
    public string CatalogFolderText => _config?.Paths.ResolvedCatalogPath is { Length: > 0 } p ? p : "Unknown";

    public string PublishText => _config is null ? "Unknown"
        : _config.Features.Publish ? "On: apps with Publish on are published to Intune"
        : "Off: no app is published, whatever its app policy says";

    public string DryRunText => _config is null ? "Unknown"
        : _config.Features.DryRun ? "On: publishing signs in and checks everything, but uploads nothing"
        : "Off";

    /// <summary>The mail server (Smtp), or that none is set up: mail goes out only with Smtp.Host set and Features.Notify on.</summary>
    public string NotificationsText
    {
        get
        {
            if (_config is null) return "Unknown";
            if (string.IsNullOrWhiteSpace(_config.Smtp.Host)) return "Not configured: no mail is sent. Set Smtp.Host (and Smtp.From) in alwaysblue.json.";
            var smtp = _config.Smtp;
            var from = string.IsNullOrWhiteSpace(smtp.From) ? $"alwaysblue@{System.Environment.MachineName.ToLowerInvariant()} (default)" : smtp.From;
            var owners = _config.Notifications.Owners.Count;
            return $"{smtp.Host}:{smtp.Port}, STARTTLS {(smtp.UseStartTls ? "on" : "off")}, from {from}, "
                   + (string.IsNullOrWhiteSpace(smtp.Credential) ? "no sign-in" : $"sign-in {smtp.Credential}")
                   + $"; {owners} owner address{(owners == 1 ? "" : "es")}" + (_config.Notifications.RunSummary ? ", run summary on" : ", run summary off");
        }
    }

    public string NotifyFeatureText => _config is null ? "Unknown"
        : _config.Features.Notify ? "On: apps send mail for the events in their Notify on list" + (string.IsNullOrWhiteSpace(_config.Smtp.Host) ? " (once a mail server is set up)" : "")
        : "Off: no app sends mail, whatever its app policy says";

    /// <summary>Where secret references (secret:&lt;name&gt;) are resolved.</summary>
    public string SecretsText => _config is null ? "Unknown"
        : _config.Secrets.Provider + (string.IsNullOrWhiteSpace(_config.Secrets.Vault) ? "" : $", vault {_config.Secrets.Vault}");

    public string ProxyText => _config is null ? "Unknown"
        : string.IsNullOrWhiteSpace(_config.Proxy.Url) ? "The system proxy"
        : _config.Proxy.Url + (_config.Proxy.Bypass.Count > 0 ? $"; bypassed for {string.Join(", ", _config.Proxy.Bypass)}" : "");

    public string SigningText => _config is null ? "Unknown"
        : _config.Features.SignScripts
            ? $"On: certificate {_config.Signing.CertThumbprint ?? "(not set)"}" + (string.IsNullOrWhiteSpace(_config.Signing.TimestampServer) ? "" : $", time stamp {_config.Signing.TimestampServer}")
            : "Off: the scripts AlwaysBlue generates are not signed";

    public string RetentionText => _config is null ? "Unknown"
        : $"Keep {_config.Retention.KeepVersions} version{(_config.Retention.KeepVersions == 1 ? "" : "s")} per app (downloads, bundles, packages); quarantined downloads kept {_config.Retention.QuarantineDays} day{(_config.Retention.QuarantineDays == 1 ? "" : "s")}";

    /// <summary>Wrapp's PSADT v4 scaffold the psadt-v4 built-in template needs.</summary>
    public string PsadtFrameworkText => _config is null ? "Unknown"
        : _config.Paths.ResolvedWrappPsadtFrameworkPath is { Length: > 0 } p ? p
        : "Not found: the psadt-v4 built-in template cannot build until Paths.WrappPsadtFrameworkPath points at Wrapp's psadt-template folder";

    // -----------------------------------------------------------------------
    // Logging (the level is read-only here)
    // -----------------------------------------------------------------------

    /// <summary>The level the log is running at now.</summary>
    public string LogLevelText => PlatformConfig.LogLevel.ToString();

    partial void OnSelectedThemeChanged(string value)
    {
        // Theme applies live (matching Wrapp's behavior); Save persists it.
        App.ApplyTheme(value);
    }

    [RelayCommand]
    private void OpenConfigFile()
    {
        if (_config?.ConfigPath is { } path && File.Exists(path)) FluentDialog.OpenInExplorer(path);
    }

    [RelayCommand]
    private void OpenDataRoot()
    {
        if (_config?.Paths.ResolvedDataRoot is not { Length: > 0 } root) return;
        try { Directory.CreateDirectory(root); } catch (Exception ex) { AppLogger.Warn($"Settings: could not create {root} ({ex.Message})"); }
        FluentDialog.OpenInExplorer(root);
    }

    [RelayCommand]
    private Task SaveAsync() => RunBusyAsync(async () =>
    {
        // Only what this page edits: the data folder and the log level live elsewhere (see the class comment).
        _settings.Theme          = SelectedTheme;
        _settings.VerboseUiTrace = VerboseUiTrace;
        UiTrace.Enabled = VerboseUiTrace;

        SettingsService.Save(_settings);
        // Unsaved tenants, sites or domains go to alwaysblue.json with the same click.
        if (Environment is { IsDirty: true })
        {
            var ok = await Environment.SaveCoreAsync();
            StatusText = ok ? $"Settings saved. {Environment.StatusText}" : $"Settings saved; tenants, sites and domains were not: {Environment.StatusText}";
            StatusIsError = !ok;
            return;
        }
        StatusText = "Settings saved.";
    }, "settings-save");
}

/// <summary>Per-setting UI state for XAML binding: <c>IsEnabled="{Binding Policy[Theme].IsEditable}"</c>.</summary>
public sealed record SettingsUiState(bool IsLocked)
{
    public bool IsEditable => !IsLocked;
}

/// <summary>Indexer the Settings XAML binds to. Unwrapped reads the enterprise policy here; nothing is locked yet.</summary>
public sealed class SettingsUiStateAccessor
{
    public SettingsUiState this[string key] => new(false);
}
