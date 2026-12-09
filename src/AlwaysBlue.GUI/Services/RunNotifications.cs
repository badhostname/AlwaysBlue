// AlwaysBlue: what this PC is told when a run ends (the service's runs too, read
// from the state's run records): a notification per app that failed or took a
// new version, several at once folded into one, sources the technician muted
// left out. Clicking one opens AlwaysBlue at the app's row (TrayService).
using AlwaysBlue.Catalog;
using AlwaysBlue.State;

namespace AlwaysBlue.Services;

/// <summary>One notification: title, text, the app it opens (null: Runs), and whether it reports a failure.</summary>
public sealed record RunToast(string Title, string Text, string? App, bool IsFailure);

/// <summary>The notification settings of this PC, kept in ViewPrefs.</summary>
public static class ToastPrefs
{
    public const string EnabledKey = "Toasts.Enabled";
    public static string MuteKey(ProviderKind source) => $"Toasts.Mute.{source}";

    public static bool Enabled => ViewPrefs.GetBool(EnabledKey, true);
    public static bool IsMuted(ProviderKind source) => ViewPrefs.GetBool(MuteKey(source), false);
    public static IReadOnlySet<ProviderKind> Muted => Enum.GetValues<ProviderKind>().Where(IsMuted).ToHashSet();
}

/// <summary>Settings' "Notifications on this PC" card: each switch saves at once.</summary>
public sealed class ToastSettings : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    public bool Enabled
    {
        get => ToastPrefs.Enabled;
        set { ViewPrefs.Set(ToastPrefs.EnabledKey, value); OnPropertyChanged(); }
    }

    public bool Evergreen { get => !ToastPrefs.IsMuted(ProviderKind.Evergreen); set => Mute(ProviderKind.Evergreen, !value); }
    public bool Custom { get => !ToastPrefs.IsMuted(ProviderKind.AlwaysBlue); set => Mute(ProviderKind.AlwaysBlue, !value); }
    public bool WinGet { get => !ToastPrefs.IsMuted(ProviderKind.WinGet); set => Mute(ProviderKind.WinGet, !value); }
    public bool Chocolatey { get => !ToastPrefs.IsMuted(ProviderKind.Chocolatey); set => Mute(ProviderKind.Chocolatey, !value); }
    public bool Store { get => !ToastPrefs.IsMuted(ProviderKind.Store); set => Mute(ProviderKind.Store, !value); }

    private void Mute(ProviderKind source, bool muted, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        ViewPrefs.Set(ToastPrefs.MuteKey(source), muted);
        OnPropertyChanged(name);
    }
}

public static class RunToastPlanner
{
    /// <summary>More than this many apps in one run become one summary notification.</summary>
    public const int MaxSingle = 3;

    /// <summary>The notifications for a finished run; none when notifications are off or every app is muted or had nothing new.</summary>
    public static IReadOnlyList<RunToast> For(RunRecord run, IReadOnlyDictionary<string, CatalogEntry> policies,
        IReadOnlySet<ProviderKind> muted, bool enabled = true)
    {
        if (!enabled) return Array.Empty<RunToast>();
        bool Heard(AppRunSummary a) => !policies.TryGetValue(a.Name, out var p) || !muted.Contains(p.Source.Provider);
        string Title(AppRunSummary a) => policies.TryGetValue(a.Name, out var p) && !string.IsNullOrWhiteSpace(p.DisplayName) ? p.DisplayName : a.Name;

        var failed = run.Apps.Where(a => a.Outcome == AppOutcome.Failed && Heard(a)).ToList();
        var taken = run.Apps.Where(a => a.Outcome == AppOutcome.Succeeded && a.Version is not null && Heard(a)).ToList();
        if (failed.Count + taken.Count == 0) return Array.Empty<RunToast>();

        if (failed.Count + taken.Count > MaxSingle)
        {
            var parts = new List<string>();
            if (taken.Count > 0) parts.Add($"{taken.Count} new version{(taken.Count == 1 ? "" : "s")}");
            if (failed.Count > 0) parts.Add($"{failed.Count} failed");
            var names = string.Join(", ", failed.Concat(taken).Take(4).Select(Title)) + (failed.Count + taken.Count > 4 ? "..." : "");
            return new[] { new RunToast($"AlwaysBlue: {string.Join(", ", parts)}", names, null, failed.Count > 0) };
        }

        var toasts = new List<RunToast>();
        foreach (var a in failed)
            toasts.Add(new RunToast($"{Title(a)} failed", $"{a.FailedStage}: {(a.ErrorCode is null ? "" : $"[{a.ErrorCode}] ")}{a.Error}", a.Name, true));
        foreach (var a in taken)
        {
            var done = a.Stages.TryGetValue(global::AlwaysBlue.Pipeline.StageNames.Publish, out var s) && s == StageStatus.Succeeded ? "published"
                     : a.PackagePath is not null ? "packaged" : "downloaded";
            toasts.Add(new RunToast($"{Title(a)} {a.Version} {done}", a.Detail ?? $"Version {a.Version} is {done}.", a.Name, false));
        }
        return toasts;
    }
}
