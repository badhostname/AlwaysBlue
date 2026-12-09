// AlwaysBlue: the policy editor - one catalog entry as editable fields. The
// fields are copied out of the entry when the editor opens and written back
// into a copy on Save (fields the editor does not show, such as AppParams or a
// maintenance window, survive untouched). Lists show one value per line.
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AlwaysBlue.Catalog;
using AlwaysBlue.State;
using AlwaysBlue.Models;
using AlwaysBlue.Pipeline;
using AlwaysBlue.Scheduling;
using AlwaysBlue.Services;
using AlwaysBlue.Sources;
using AlwaysBlue.Views.Dialogs;

namespace AlwaysBlue.ViewModels;

public sealed partial class PolicyEditorViewModel : ObservableObject
{
    // Dropdown items: the value the file stores and the words shown (see Choices).
    public static readonly Choice[] ProviderChoices = Choices.Provider;
    public static readonly Choice[] SchemeChoices = Choices.Scheme;
    public static readonly Choice[] PolicyChoices = Choices.VersionPolicy;
    public static readonly Choice[] Sha256Choices = Choices.Sha256;
    public static readonly Choice[] AuthenticodeChoices = Choices.Authenticode;
    public static readonly Choice[] InstallerVersionChoices = Choices.InstallerVersion;
    public static readonly Choice[] PackagingSourceChoices = Choices.PackagingSource;
    public static readonly Choice[] UpgradeFromChoices = Choices.UpgradeFrom;
    public static readonly Choice[] DetectionChoices = Choices.Detection;
    public static readonly Choice[] IntuneModeChoices = Choices.IntuneMode;
    public static readonly Choice[] IntentChoices = Choices.Intent;
    public static readonly Choice[] BuiltInTemplateChoices = Choices.BuiltInTemplate;
    public static readonly string[] EveryChoices = Choices.EveryLabels;
    public static readonly Choice[] VerbChoices = Choices.Verb;
    public static readonly Choice[] CheckVerbChoices = Choices.CheckVerb;
    public static readonly Choice[] MismatchChoices = Choices.Mismatch;

    private readonly CorePipelineService _core;
    private readonly AppsViewModel _owner;
    private readonly CatalogEntry _original;
    private bool _loading = true;

    public PolicyEditorViewModel(AppRow row, CorePipelineService core, AppsViewModel owner)
    {
        _core = core;
        _owner = owner;
        _row = row;
        Issues.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasIssueErrors));
        _original = row.Entry!.Clone();
        var e = _original;

        _displayName = e.DisplayName; _company = e.Company; _enabled = e.Enabled; _priority = e.Priority.ToString(); _comment = e.Comment;
        _provider = e.Source.Provider; _app = e.Source.App; _minReleaseAgeDays = e.Source.MinReleaseAgeDays.ToString(); _allowFragile = e.Source.AllowFragile;
        foreach (var r in FilterRow.FromFilter(e.Source.Select, e.Source.Where)) SelectRows.Add(r);
        _scheme = e.Version.Scheme; _versionPattern = e.Version.Pattern ?? ""; _policy = e.Version.Policy; _max = e.Version.Max ?? ""; _ignoreText = Lines(e.Version.Ignore);
        _sha256 = e.Integrity.Sha256; _knownSha256 = e.Integrity.KnownSha256 ?? ""; _authenticode = e.Integrity.Authenticode; _installerVersion = e.Integrity.InstallerVersion;
        foreach (var c in e.Integrity.Checks) Checks.Add(CheckRow.From(c));
        _afterDiscoverInline = e.Source.AfterDiscover?.Inline ?? ""; _afterDiscoverFile = e.Source.AfterDiscover?.File ?? ""; _afterDiscoverComment = e.Source.AfterDiscover?.Comment ?? "";
        _signerSubjectsText = Lines(e.Integrity.SignerSubjects); _signerThumbprintsText = Lines(e.Integrity.SignerThumbprints); _scanWithDefender = e.Integrity.ScanWithDefender;
        _every = e.Schedule.Every; _at = e.Schedule.At ?? ""; _jitter = e.Schedule.Jitter ?? ""; _blackoutText = Lines(e.Schedule.Blackout); _paused = e.Schedule.Paused;
        _frequency = e.Schedule.Frequency; _grace = e.Schedule.Grace ?? "";
        foreach (var d in new[] { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" })
            DayOptions.Add(new FilterOption(d, d, e.Schedule.Days.Any(x => x.Trim().StartsWith(d, StringComparison.OrdinalIgnoreCase))));
        var p = e.Packaging;
        _packagingEnabled = p.Enabled; _packagingSource = p.Source; _templateBundle = p.TemplateBundle ?? ""; _builtInTemplate = p.Template; _upgradeFrom = p.UpgradeFrom;
        _bundleRoot = p.BundleRoot ?? ""; _installArgs = p.InstallArgs; _sign = p.Sign;
        _detectionMode = p.Detection.Mode; _displayNamePattern = p.Detection.DisplayNamePattern ?? ""; _detectionPath = p.Detection.Path ?? "";
        _placeInstaller = p.Prepare.PlaceInstaller; _keepText = Lines(p.Prepare.Keep); _setupFile = p.Prepare.SetupFile ?? "";
        foreach (var s in p.Prepare.Steps) Steps.Add(StepRow.From(s));
        _publishEnabled = e.Publish.Enabled; _intuneMode = e.Publish.Intune.Mode; _tenantsText = Lines(e.Publish.Intune.Tenants); _supersede = e.Publish.Intune.Supersede;
        _sitesText = Lines(e.Publish.ConfigMgr.Sites); _distribute = e.Publish.ConfigMgr.Distribute;
        _evaluationGroup = e.Assignment.EvaluationGroup ?? ""; _intent = e.Assignment.Intent; _selfServiceGroup = e.Assignment.SelfServiceGroup ?? "";
        foreach (var ev in NotifyEventRow.All()) { ev.IsOn = e.Notify.On.Contains(ev.Name, StringComparer.OrdinalIgnoreCase); NotifyEvents.Add(ev); }
        _notifyToText = Lines(e.Notify.To); _assignToText = Lines(e.Notify.AssignTo); _reminderDays = e.Notify.ReminderDays.ToString();
        _evaluationStepsText = Lines(e.Evaluation.Steps); _removeOnReject = e.Evaluation.RemoveOnReject;

        foreach (var i in row.Issues) Issues.Add($"{i.Severity}: {i.FieldPath}: {i.Message}");
        SelectRows.CollectionChanged += CollectionChanged;
        Steps.CollectionChanged += CollectionChanged;
        Checks.CollectionChanged += CollectionChanged;
        foreach (var r in SelectRows) r.PropertyChanged += ChildChanged;
        foreach (var s in Steps) s.PropertyChanged += ChildChanged;
        foreach (var c in Checks) c.PropertyChanged += ChildChanged;
        foreach (var n in NotifyEvents) n.PropertyChanged += ChildChanged;
        foreach (var d in DayOptions) d.PropertyChanged += (s, a) => { ChildChanged(s, a); OnPropertyChanged(nameof(ScheduleSummary)); };
        LoadPins();
        SelectedStep = Steps.FirstOrDefault();
        _loading = false;
    }

    // -----------------------------------------------------------------------
    // Header
    // -----------------------------------------------------------------------

    [ObservableProperty][NotifyPropertyChangedFor(nameof(Visual))] private AppRow _row;
    public string Name => _original.Name;

    /// <summary>The app's icon and description, as the Catalog shows them (null when metadata is off).</summary>
    public AppVisual? Visual => Row.Visual;

    /// <summary>Set this app's publisher, description, homepage and icon by hand (the catalog folder's _metadata.json), as the Catalog's Edit details does.</summary>
    [RelayCommand]
    private async Task EditDetailsAsync()
    {
        if (_core.Metadata is not { } metadata || Row.Entry is not { } entry)
        {
            Status = "Details can be edited when metadata is on (Metadata.Enabled in alwaysblue.json).";
            return;
        }
        var app = global::AlwaysBlue.Metadata.CatalogApps.FromPolicy(_core.Config, entry);
        var current = metadata.Service.ReadCached(app);
        var vm = new EditDetailsViewModel(app, string.IsNullOrWhiteSpace(entry.DisplayName) ? entry.Name : entry.DisplayName, current, metadata.ChosenDetails(app), metadata, Visual?.Icon);
        if (!await CatalogViewModel.ShowEditDetailsAsync(vm)) return;
        Visual?.Reload();
        OnPropertyChanged(nameof(Visual));
        Status = "Details saved to " + metadata.Service.Details.Path;
    }
    public string FilePath => Row.Path;
    public string AlwaysBlueId => _original.AlwaysBlueId.ToString();

    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _status = "";
    public ObservableCollection<string> Issues { get; } = new();

    /// <summary>True when an issue blocks the save; warnings alone show on a calmer background.</summary>
    public bool HasIssueErrors => Issues.Any(i => i.StartsWith("Error", StringComparison.OrdinalIgnoreCase));

    /// <summary>Properties that are not edits: state, status lines and what the editor shows read-only (the Files and Published cards).</summary>
    private static readonly HashSet<string> NotEdits = new(StringComparer.Ordinal)
    {
        nameof(IsDirty), nameof(IsBusy), nameof(Status), nameof(SelectedStep), nameof(SelectedCheck), nameof(Row), nameof(HasIssueErrors),
        nameof(FilesVersion), nameof(DownloadPath), nameof(BundlePath), nameof(PackagePath), nameof(HasFiles),
        nameof(EvaluationStatusText), nameof(AssigneesText), nameof(EvaluationNotesText), nameof(HasEvaluationNotes),
        nameof(PublishedApps), nameof(HasPublishedApps), nameof(CanEvaluate),
        nameof(ScheduleSummary), nameof(PinText), nameof(HasPin), nameof(LatestVersionToSkip), nameof(CanSkipLatest), nameof(PauseDate),
    };

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (!_loading && e.PropertyName is { } name && !NotEdits.Contains(name)) IsDirty = true;
    }

    private void CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null) foreach (INotifyPropertyChanged n in e.NewItems) n.PropertyChanged += ChildChanged;
        if (!_loading) IsDirty = true;
    }

    private void ChildChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_loading && e.PropertyName is not (nameof(StepRow.Summary) or nameof(StepRow.Hint)) && !(e.PropertyName ?? "").StartsWith("Show", StringComparison.Ordinal))
            IsDirty = true;
    }

    // -----------------------------------------------------------------------
    // Fields
    // -----------------------------------------------------------------------

    [ObservableProperty] private string _displayName;
    [ObservableProperty] private string _company;
    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private string _priority;
    [ObservableProperty] private string _comment;

    [ObservableProperty][NotifyPropertyChangedFor(nameof(ShowAllowFragile), nameof(AppIdLabel), nameof(IsPackagedSource))] private ProviderKind _provider;
    [ObservableProperty] private string _app;
    [ObservableProperty] private string _minReleaseAgeDays;
    /// <summary>Source.AllowFragile: let scheduled runs use a custom app whose manifest says Fragile.</summary>
    [ObservableProperty] private bool _allowFragile;
    /// <summary>Only custom apps carry the Fragile mark, so the switch only shows for them.</summary>
    public bool ShowAllowFragile => SourceKinds.For(Provider).Capabilities.CanBeFragile;

    /// <summary>The source's versions are installers to package; false for a Microsoft Store app (the Bundle and package card hides).</summary>
    public bool IsPackagedSource => SourceKinds.Downloads(Provider);
    /// <summary>What the source calls the app: App ID (Evergreen, custom apps) or Package ID (winget).</summary>
    public string AppIdLabel => SourceKinds.For(Provider).IdLabel;
    public ObservableCollection<FilterRow> SelectRows { get; } = new();

    [ObservableProperty][NotifyPropertyChangedFor(nameof(ShowVersionPattern))] private VersionScheme _scheme;
    [ObservableProperty] private string _versionPattern;
    [ObservableProperty][NotifyPropertyChangedFor(nameof(ShowMax))] private VersionPolicy _policy;
    [ObservableProperty] private string _max;
    [ObservableProperty] private string _ignoreText;
    public bool ShowVersionPattern => Scheme == VersionScheme.Pattern;
    public bool ShowMax => Policy == VersionPolicy.Pinned;

    [ObservableProperty][NotifyPropertyChangedFor(nameof(ShowKnownSha256))] private Sha256Policy _sha256;
    [ObservableProperty] private string _knownSha256;
    [ObservableProperty] private AuthenticodePolicy _authenticode;
    [ObservableProperty] private InstallerVersionPolicy _installerVersion;
    [ObservableProperty] private string _afterDiscoverInline;
    [ObservableProperty] private string _afterDiscoverFile;
    [ObservableProperty] private string _afterDiscoverComment;
    [ObservableProperty] private string _signerSubjectsText;
    [ObservableProperty] private string _signerThumbprintsText;
    [ObservableProperty] private bool _scanWithDefender;
    public bool ShowKnownSha256 => Sha256 == Sha256Policy.Pinned;

    [ObservableProperty] private string _every;

    /// <summary>
    /// The schedule box: "Every 6 hours" for PT6H, or the duration as typed.
    /// Deliberately not raised on change, so the box never rewrites what the
    /// technician is typing; Every (the stored ISO duration) is.
    /// </summary>
    public string EveryText
    {
        get => Choices.EveryToLabel(Every);
        set
        {
            // "Every 6 hours" for a file's "pt6h" is no change: opening an app must not mark it dirty.
            var iso = Choices.EveryFromLabel(value);
            if (!string.Equals(iso, (Every ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) Every = iso;
            EveryHint = Scheduling.ScheduleEvaluator.TryDuration(iso, out _) ? null : NotADuration(value, "every 6 hours, 2 days");
        }
    }

    /// <summary>Shown under a schedule box whose text is not a duration; null when it is.</summary>
    [ObservableProperty] private string? _everyHint;
    [ObservableProperty] private string? _jitterHint;
    [ObservableProperty] private string? _graceHint;

    private static string NotADuration(string? typed, string examples)
        => $"'{(typed ?? "").Trim()}' is not a duration: type it in words, such as {examples}.";

    public static readonly string[] JitterChoices = Choices.JitterLabels;
    public static readonly string[] GraceChoices = Choices.GraceLabels;

    /// <summary>
    /// The random delay in words ("30 minutes"); the file keeps ISO 8601 (PT30M). Words, "1 h 30 min" and PT30M are
    /// all read. Like EveryText, not raised on change, so the box never rewrites what is being typed.
    /// </summary>
    public string JitterText
    {
        get => DurationWords.ToWords(Jitter);
        set
        {
            if (DurationWords.TryParse(value, out var iso))
            {
                if (!string.Equals(iso, (Jitter ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) Jitter = iso;
                JitterHint = null;
            }
            else
            {
                Jitter = (value ?? "").Trim();
                JitterHint = NotADuration(value, "30 minutes, 1 hour, or none");
            }
        }
    }

    /// <summary>How late a missed time may still run, in words ("6 hours"); empty means the default, 6 hours.</summary>
    public string GraceText
    {
        get => DurationWords.ToWords(Grace);
        set
        {
            if (DurationWords.TryParse(value, out var iso))
            {
                if (!string.Equals(iso, (Grace ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) Grace = iso;
                GraceHint = null;
            }
            else
            {
                Grace = (value ?? "").Trim();
                GraceHint = NotADuration(value, "6 hours or 1 day");
            }
        }
    }

    [ObservableProperty][NotifyPropertyChangedFor(nameof(ScheduleSummary))] private string _at;
    [ObservableProperty] private string _jitter;
    [ObservableProperty] private string _blackoutText;
    [ObservableProperty] private bool _paused;

    public static readonly Choice[] FrequencyChoices = Choices.Frequency;

    /// <summary>Interval (Check every), Daily (at a time) or Weekly (on days at a time).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInterval), nameof(IsSlotted), nameof(IsWeekly), nameof(ScheduleSummary))]
    private ScheduleFrequency _frequency;

    public bool IsInterval => Frequency == ScheduleFrequency.Interval;
    public bool IsSlotted => Frequency != ScheduleFrequency.Interval;
    public bool IsWeekly => Frequency == ScheduleFrequency.Weekly;

    /// <summary>Weekly's days, one checkbox each.</summary>
    public ObservableCollection<FilterOption> DayOptions { get; } = new();

    /// <summary>How late a missed Daily or Weekly slot may still run (ISO 8601; empty = 6 hours).</summary>
    [ObservableProperty] private string _grace;

    /// <summary>The schedule as edited, in words, with the next check the state knows.</summary>
    public string ScheduleSummary
    {
        get
        {
            var spec = new ScheduleSpec { Frequency = Frequency, Every = Every, At = Blank(At), Days = DayOptions.Where(d => d.IsOn).Select(d => d.Key).ToList() };
            var next = Row.State?.NextCheckUtc is { } n ? $" · next check {n.ToLocalTime():ddd MMM d HH:mm}" : "";
            var last = Row.State?.LastRunUtc ?? Row.State?.LastCheckUtc;
            return Scheduling.ScheduleEvaluator.Describe(spec) + (last is { } l ? $" · last run {l.ToLocalTime():ddd MMM d HH:mm}" : "") + next;
        }
    }

    // ---------------- pins (state, not the policy: they apply at once) ----------------

    private PinStore Pins => new(_core.Config.Paths.StatePath);

    /// <summary>What the pins do now ("Skips 26.05", "Paused until ..."), empty without pins.</summary>
    [ObservableProperty] private string _pinText = "";
    public bool HasPin => PinText.Length > 0;

    /// <summary>The newest version the source reported, which Skip this version pins.</summary>
    public string? LatestVersionToSkip => Row.State?.LastSeenVersion;
    public bool CanSkipLatest => !string.IsNullOrWhiteSpace(LatestVersionToSkip);

    /// <summary>The date Pause until takes nothing before.</summary>
    [ObservableProperty] private DateTime? _pauseDate = DateTime.Today.AddDays(7);

    private void LoadPins()
    {
        var was = _loading;
        _loading = true;
        PinText = Pins.Verdict(Name).Describe(DateTimeOffset.UtcNow);
        OnPropertyChanged(nameof(HasPin));
        _loading = was;
    }

    private void ChangePins(Action<PinStore> change, string done)
    {
        try
        {
            change(Pins);
            LoadPins();
            Status = done;
            _owner.Load();
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            Status = $"The pin could not be saved: {ex.Message}";
        }
    }

    [RelayCommand]
    private void SkipLatestVersion()
    {
        if (LatestVersionToSkip is not { } v) return;
        ChangePins(p => p.Add(Name, v), $"{v} is skipped: runs leave it out and take the next newer version.");
    }

    [RelayCommand]
    private void IgnoreAllUpdates() => ChangePins(p => p.Add(Name, PinRules.All), "Updates are ignored until the pin is removed. Run now still runs the app.");

    [RelayCommand]
    private void PauseUntil()
    {
        if (PauseDate is not { } d) return;
        ChangePins(p => p.Add(Name, PinRules.PauseUntil(DateOnly.FromDateTime(d))), $"Paused until {d:yyyy-MM-dd}: scheduled runs leave the app alone until then.");
    }

    [RelayCommand]
    private void RemovePins() => ChangePins(p => p.Remove(Name), "Pins removed: the app takes new versions again.");

    [ObservableProperty] private bool _packagingEnabled;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTemplateBundle), nameof(ShowBuiltInTemplate))]
    private PackagingSource _packagingSource;
    /// <summary>The built-in template (templates\bundles\&lt;name&gt;) when Source is BuiltIn.</summary>
    [ObservableProperty] private string _builtInTemplate = "appease-msi";
    public bool ShowTemplateBundle => PackagingSource == PackagingSource.TemplateBundle;
    public bool ShowBuiltInTemplate => PackagingSource == PackagingSource.BuiltIn;
    [ObservableProperty] private string _templateBundle;
    [ObservableProperty] private UpgradeFrom _upgradeFrom;
    [ObservableProperty] private string _bundleRoot;
    [ObservableProperty] private string _installArgs;
    [ObservableProperty] private bool _sign;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowDetectionPath), nameof(ShowDisplayNamePattern))]
    private DetectionMode _detectionMode;
    public bool ShowDetectionPath => DetectionMode == DetectionMode.FileVersion;
    public bool ShowDisplayNamePattern => DetectionMode == DetectionMode.RegistryDisplayVersion;
    [ObservableProperty] private string _displayNamePattern;
    [ObservableProperty] private string _detectionPath;
    [ObservableProperty] private bool _placeInstaller;
    [ObservableProperty] private string _keepText;
    [ObservableProperty] private string _setupFile;
    public ObservableCollection<StepRow> Steps { get; } = new();
    [ObservableProperty][NotifyPropertyChangedFor(nameof(HasSelectedStep))] private StepRow? _selectedStep;
    public bool HasSelectedStep => SelectedStep is not null;
    public ObservableCollection<CheckRow> Checks { get; } = new();
    [ObservableProperty] private CheckRow? _selectedCheck;

    [ObservableProperty] private bool _publishEnabled;

    /// <summary>What alwaysblue.json's Features switches do to this app's Publish, or "" when they let it through.</summary>
    public string GlobalPublishNote =>
        !_core.Config.Features.Publish ? "Publishing is off for every app in alwaysblue.json (Features.Publish), so nothing is published even with this on. Settings shows the switch."
        : _core.Config.Features.DryRun ? "Dry run is on in alwaysblue.json (Features.DryRun): publishing signs in and checks everything, but uploads nothing."
        : "";
    [ObservableProperty] private IntunePublishMode _intuneMode;
    [ObservableProperty] private string _tenantsText;
    [ObservableProperty] private bool _supersede;
    [ObservableProperty] private string _sitesText;
    [ObservableProperty] private bool _distribute;
    [ObservableProperty] private string _evaluationGroup;
    [ObservableProperty] private string _intent;
    [ObservableProperty] private string _selfServiceGroup;
    /// <summary>Notify.On as one checkbox per event (see NotifyEventRow); events the file names that are not in the list survive untouched.</summary>
    public ObservableCollection<NotifyEventRow> NotifyEvents { get; } = new();
    [ObservableProperty] private string _notifyToText;
    [ObservableProperty] private string _assignToText;
    [ObservableProperty] private string _reminderDays;
    [ObservableProperty] private string _evaluationStepsText;
    [ObservableProperty] private bool _removeOnReject;

    /// <summary>Whether this app's mails can go out at all: Features.Notify and Smtp.Host in alwaysblue.json.</summary>
    public string GlobalNotifyNote =>
        !_core.Config.Features.Notify ? "Notifications are off for every app in alwaysblue.json (Features.Notify), so no mail is sent. Settings shows the switch."
        : string.IsNullOrWhiteSpace(_core.Config.Smtp.Host) ? "No mail server is set up (Smtp.Host in alwaysblue.json), so no mail is sent yet. Settings shows what is configured."
        : "";

    // -----------------------------------------------------------------------
    // Building the entry
    // -----------------------------------------------------------------------

    /// <summary>Whether the timing of a schedule changed (frequency, interval, time, days, grace, jitter).</summary>
    internal static bool ScheduleChanged(ScheduleSpec a, ScheduleSpec b)
        => a.Frequency != b.Frequency || !string.Equals(a.Every, b.Every, StringComparison.OrdinalIgnoreCase)
           || !string.Equals(a.At ?? "", b.At ?? "", StringComparison.Ordinal) || !string.Equals(a.Grace ?? "", b.Grace ?? "", StringComparison.OrdinalIgnoreCase)
           || !string.Equals(a.Jitter ?? "", b.Jitter ?? "", StringComparison.OrdinalIgnoreCase)
           || !a.Days.Select(d => d.Trim()[..Math.Min(3, d.Trim().Length)].ToLowerInvariant()).OrderBy(d => d)
               .SequenceEqual(b.Days.Select(d => d.Trim()[..Math.Min(3, d.Trim().Length)].ToLowerInvariant()).OrderBy(d => d));

    /// <summary>The edited entry: a copy of the loaded one with every shown field written back. Errors in number fields are reported, not thrown.</summary>
    public CatalogEntry BuildEntry(List<string> problems)
    {
        var e = _original.Clone();
        e.DisplayName = DisplayName.Trim(); e.Company = Company.Trim(); e.Enabled = Enabled; e.Comment = Comment;
        e.Priority = Int(Priority, "Priority", e.Priority, problems);
        e.Source.Provider = Provider; e.Source.App = App.Trim(); e.Source.AllowFragile = AllowFragile;
        e.Source.MinReleaseAgeDays = Int(MinReleaseAgeDays, "Minimum release age", e.Source.MinReleaseAgeDays, problems);
        (e.Source.Select, e.Source.Where) = FilterRow.ToFilter(SelectRows);
        e.Source.AfterDiscover = string.IsNullOrWhiteSpace(AfterDiscoverInline) && string.IsNullOrWhiteSpace(AfterDiscoverFile) ? null
            : new ScriptSpec { Inline = Blank(AfterDiscoverInline), File = Blank(AfterDiscoverFile), Comment = Blank(AfterDiscoverComment) };
        e.Version.Scheme = Scheme; e.Version.Pattern = Blank(VersionPattern); e.Version.Policy = Policy; e.Version.Max = Blank(Max); e.Version.Ignore = Split(IgnoreText);
        e.Integrity.Sha256 = Sha256; e.Integrity.KnownSha256 = Blank(KnownSha256); e.Integrity.Authenticode = Authenticode;
        e.Integrity.SignerSubjects = Split(SignerSubjectsText); e.Integrity.SignerThumbprints = Split(SignerThumbprintsText); e.Integrity.ScanWithDefender = ScanWithDefender; e.Integrity.InstallerVersion = InstallerVersion;
        e.Integrity.Checks = Checks.Select(c => c.ToCheck()).ToList();
        e.Schedule.Every = Every.Trim(); e.Schedule.At = Blank(At); e.Schedule.Jitter = Blank(Jitter); e.Schedule.Blackout = Split(BlackoutText); e.Schedule.Paused = Paused;
        e.Schedule.Frequency = Frequency; e.Schedule.Grace = Blank(Grace); e.Schedule.Days = DayOptions.Where(d => d.IsOn).Select(d => d.Key).ToList();
        // A changed schedule never fires a slot that already passed (ScheduleEvaluator's floor).
        if (ScheduleChanged(_original.Schedule, e.Schedule)) e.Schedule.ConfiguredAt = DateTimeOffset.UtcNow;
        var p = e.Packaging;
        p.Enabled = PackagingEnabled; p.Source = PackagingSource; p.TemplateBundle = Blank(TemplateBundle); p.Template = string.IsNullOrWhiteSpace(BuiltInTemplate) ? p.Template : BuiltInTemplate.Trim(); p.UpgradeFrom = UpgradeFrom;
        p.BundleRoot = Blank(BundleRoot); p.InstallArgs = InstallArgs; p.Sign = Sign;
        p.Detection.Mode = DetectionMode; p.Detection.DisplayNamePattern = Blank(DisplayNamePattern); p.Detection.Path = Blank(DetectionPath);
        p.Prepare.PlaceInstaller = PlaceInstaller; p.Prepare.Keep = Split(KeepText); p.Prepare.SetupFile = Blank(SetupFile);
        p.Prepare.Steps = Steps.Select(s => s.ToStep()).ToList();
        e.Publish.Enabled = PublishEnabled; e.Publish.Intune.Mode = IntuneMode; e.Publish.Intune.Tenants = Split(TenantsText); e.Publish.Intune.Supersede = Supersede;
        e.Publish.ConfigMgr.Sites = Split(SitesText); e.Publish.ConfigMgr.Distribute = Distribute;
        e.Assignment.EvaluationGroup = Blank(EvaluationGroup); e.Assignment.Intent = Intent; e.Assignment.SelfServiceGroup = Blank(SelfServiceGroup);
        e.Notify.On = NotifyOn(e.Notify.On); e.Notify.To = Split(NotifyToText); e.Notify.AssignTo = Split(AssignToText);
        e.Notify.ReminderDays = Int(ReminderDays, "Reminder days", e.Notify.ReminderDays, problems);
        e.Evaluation.Steps = Split(EvaluationStepsText); e.Evaluation.RemoveOnReject = RemoveOnReject;
        return e;
    }

    /// <summary>
    /// The file's Notify.On list with the checkboxes applied: its order and spelling are kept (so opening and saving
    /// changes nothing), unchecked events drop out, newly checked ones go at the end.
    /// </summary>
    private List<string> NotifyOn(List<string> original)
    {
        bool On(string ev) => NotifyEvents.FirstOrDefault(n => string.Equals(n.Name, ev, StringComparison.OrdinalIgnoreCase)) is not { IsOn: false };
        var list = original.Where(On).ToList();
        foreach (var n in NotifyEvents.Where(n => n.IsOn))
            if (!list.Contains(n.Name, StringComparer.OrdinalIgnoreCase)) list.Add(n.Name);
        return list;
    }

    // -----------------------------------------------------------------------
    // Commands
    // -----------------------------------------------------------------------

    [RelayCommand]
    private async Task SaveAsync()
    {
        var problems = new List<string>();
        var entry = BuildEntry(problems);
        var issues = CatalogStore.Validate(entry);
        Issues.Clear();
        foreach (var pr in problems) Issues.Add($"Error: {pr}");
        foreach (var i in issues) Issues.Add($"{i.Severity}: {i.FieldPath}: {i.Message}");
        if (problems.Count > 0 || issues.Any(i => i.Severity == "Error"))
        {
            Status = "Not saved: fix the errors above.";
            return;
        }
        try
        {
            await Task.Run(() => _core.CatalogStore.Save(entry));
            IsDirty = false;
            Status = $"Saved {DateTime.Now:HH:mm:ss}{(issues.Count > 0 ? $" with {issues.Count} warning(s)" : "")}.";
            AppLogger.Info($"Apps: saved {entry.Name}");
            _owner.AfterChange(entry.Name, deleted: false);
        }
        catch (Exception ex)
        {
            Status = $"Not saved: {ex.Message}";
            AppLogger.Exception($"Apps: save {entry.Name} failed", ex);
        }
    }

    [RelayCommand]
    private async Task RevertAsync()
    {
        if (IsDirty && !await FluentDialog.ConfirmAsync("Discard changes", $"Throw away your unsaved changes to {Name}?", "Discard changes", "Keep editing")) return;
        IsDirty = false;
        _owner.AfterChange(Name, deleted: false);
    }

    /// <summary>
    /// Run buttons are greyed out while a run naming this app goes or waits its turn. A run of another app does
    /// not grey them out: this app's run then waits its turn behind it (CorePipelineService's line).
    /// </summary>
    private bool CanRun => !_core.IsActive(Name);

    /// <summary>AppsViewModel calls this when a run starts, ends, joins the line or leaves it anywhere in the GUI.</summary>
    internal void NotifyRunStateChanged()
    {
        RunNowCommand.NotifyCanExecuteChanged();
        RunToPackageCommand.NotifyCanExecuteChanged();
        RunAcquireOnlyCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The status line once a run is asked for: it starts now, or waits its turn behind the run that is going.</summary>
    private string Started(string running) => _core.IsRunning ? "Waiting its turn behind the run that is going (see Runs). Then: " + running : running;

    private const string AlreadyActive = "This app is already running or waiting its turn (see Runs).";

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task RunNowAsync()
    {
        if (IsDirty)
        {
            if (!await FluentDialog.ConfirmAsync("Run now", "This app has unsaved changes. Save them and run?", "Save and run", "Cancel")) return;
            await SaveAsync();
            if (IsDirty) return;
        }
        if (PublishEnabled && _core.Config.Features.Publish
            && !await FluentDialog.ConfirmAsync("Run now",
                $"Publish is on for {Name}, so this run can publish a new version to Intune and assign it"
                + (_core.Config.Features.DryRun ? " (dry run is on in alwaysblue.json: it signs in and checks, but uploads nothing)." : ".")
                + " To build the package without publishing, use Build package (no publish) instead.",
                "Run and publish", "Cancel")) return;
        if (_core.IsActive(Name)) { Status = AlreadyActive; return; }
        // The sign-in gate: every Interactive / DeviceCode tenant this app publishes to, before the run starts.
        var options = new RunOptions { Names = new[] { Name } };
        if (PublishEnabled && _core.Config.Features.Publish && AlwaysBlue.App.TryGetService<IAuthSession>() is { } auth && Row.Entry is { } entry)
        {
            var tenants = RunSignIn.TenantsToSignIn(_core.Config, new[] { entry }, options);
            var (ok, reason) = await RunSignIn.EnsureSignedInAsync(auth, tenants);
            if (!ok) { Status = reason ?? "The run was cancelled: sign-in was cancelled."; AppLogger.Info($"Apps: Run now for {Name} not started - {reason}"); return; }
        }
        Status = Started("Running: follow it in Runs.");
        try
        {
            var run = await _core.RunAsync(options);
            var summary = run?.Apps.FirstOrDefault();
            Status = run is null ? AlreadyActive
                : summary is null ? (run.FatalError ?? "The run did not start: see Runs and Logs.")
                : RunWords.Summary(summary);
        }
        catch (Exception ex) { Status = $"Run failed: {ex.Message}"; }
    }

    /// <summary>Check for the newest version and download and verify it, then stop: no bundle, no package, nothing published.</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task RunAcquireOnlyAsync()
        => RunVariantAsync("Download latest", "Checking and downloading (no bundle, nothing published): follow it in Runs.",
            new RunOptions { Names = new[] { Name }, Force = true, StopAfter = StageNames.Acquire });

    /// <summary>Rebuild the bundle and the package from the verified download already on disk; nothing is checked or downloaded, nothing published.</summary>
    [RelayCommand(CanExecute = nameof(CanEvaluate))]
    private Task RunFromPrepareAsync()
        => RunVariantAsync("Rebuild bundle and package", $"Rebuilding the bundle and package of {CurrentVersionState?.Version} from the download on disk (nothing published): follow it in Runs.",
            new RunOptions { Names = new[] { Name }, StartAt = StageNames.Prepare, StopAfter = StageNames.Package, Version = CurrentVersionState?.Version });

    /// <summary>Publish the current version's bundle, already prepared and packaged, to Intune: the one variant that reaches a tenant, so it asks first.</summary>
    [RelayCommand(CanExecute = nameof(CanPublishVersion))]
    private async Task PublishVersionAsync()
    {
        var vs = CurrentVersionState;
        if (vs is null) return;
        if (!await FluentDialog.ConfirmAsync("Publish this version",
                $"Publish {Name} {vs.Version} to Intune from its bundle on disk and assign it to the evaluation group"
                + (_core.Config.Features.DryRun ? " (dry run is on in alwaysblue.json: it signs in and checks, but uploads nothing)" : "")
                + (vs.StageDone(StageNames.Publish) ? ". It was published before: in NewVersion mode this creates a second Intune app; in UpdateContent mode it uploads the content again." : "."),
                "Publish", "Cancel")) return;
        var options = new RunOptions { Names = new[] { Name }, StartAt = StageNames.Publish, Version = vs.Version };
        if (AlwaysBlue.App.TryGetService<IAuthSession>() is { } auth && Row.Entry is { } entry)
        {
            var tenants = RunSignIn.TenantsToSignIn(_core.Config, new[] { entry }, options);
            var (ok, reason) = await RunSignIn.EnsureSignedInAsync(auth, tenants);
            if (!ok) { Status = reason ?? "Not published: sign-in was cancelled."; return; }
        }
        await RunVariantAsync("Publish this version", $"Publishing {vs.Version}: follow it in Runs.", options);
    }

    public bool CanPublishVersion => CanEvaluate && PublishEnabled && _core.Config.Features.Publish && CurrentVersionState?.BundlePath is not null;

    private async Task RunVariantAsync(string what, string running, RunOptions options)
    {
        if (IsDirty)
        {
            if (!await FluentDialog.ConfirmAsync(what, "This app has unsaved changes. Save them and run?", "Save and run", "Cancel")) return;
            await SaveAsync();
            if (IsDirty) return;
        }
        if (_core.IsActive(Name)) { Status = AlreadyActive; return; }
        Status = Started(running);
        try
        {
            var run = await _core.RunAsync(options);
            var s = run?.Apps.FirstOrDefault();
            Status = run is null ? AlreadyActive
                : s is null ? (run.FatalError ?? "The run did not start: see Runs and Logs.")
                : RunWords.Summary(s, packageOnly: options.StopAfter is not null);
        }
        catch (Exception ex) { Status = $"Run failed: {ex.Message}"; }
    }

    /// <summary>
    /// Download, verify, prepare and package now, even when done before (the verified download is reused),
    /// and stop before Publish: a manual run that never reaches Intune.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task RunToPackageAsync()
    {
        if (IsDirty)
        {
            if (!await FluentDialog.ConfirmAsync("Build package", "This app has unsaved changes. Save them and build the package?", "Save and build", "Cancel")) return;
            await SaveAsync();
            if (IsDirty) return;
        }
        if (_core.IsActive(Name)) { Status = AlreadyActive; return; }
        Status = Started("Building the package (nothing is published): follow it in Runs.");
        try
        {
            var run = await _core.RunAsync(new RunOptions { Names = new[] { Name }, Force = true, StopAfter = StageNames.Package });
            var s = run?.Apps.FirstOrDefault();
            Status = run is null ? AlreadyActive
                : s is null ? (run.FatalError ?? "The run did not start: see Runs and Logs.")
                : RunWords.Summary(s, packageOnly: true);
        }
        catch (Exception ex) { Status = $"Run failed: {ex.Message}"; }
    }

    // ---------------- Files: where this app's current version lives ----------------

    private State.VersionState? CurrentVersionState =>
        Row.State is { } st
            ? (st.CurrentVersion is not null && st.Versions.TryGetValue(st.CurrentVersion, out var v) ? v : null)
              ?? st.Versions.Values.Where(x => x.DownloadPath is not null || x.BundlePath is not null).OrderByDescending(x => x.DiscoveredUtc).FirstOrDefault()
            : null;

    public string FilesVersion => CurrentVersionState?.Version ?? "";
    public string DownloadPath => CurrentVersionState?.DownloadPath ?? "";
    public string BundlePath => CurrentVersionState?.BundlePath ?? "";
    public string PackagePath => CurrentVersionState?.IntunewinPath ?? "";
    public bool HasFiles => CurrentVersionState is not null;
    public string DownloadsRoot => Path.Combine(_core.Config.Paths.WorkPath, "Downloads", Name);

    partial void OnRowChanged(AppRow value)
    {
        OnPropertyChanged(nameof(FilesVersion)); OnPropertyChanged(nameof(DownloadPath)); OnPropertyChanged(nameof(BundlePath));
        OnPropertyChanged(nameof(PackagePath)); OnPropertyChanged(nameof(HasFiles));
        OnPropertyChanged(nameof(EvaluationStatusText)); OnPropertyChanged(nameof(AssigneesText)); OnPropertyChanged(nameof(EvaluationNotesText));
        OnPropertyChanged(nameof(HasEvaluationNotes)); OnPropertyChanged(nameof(PublishedApps)); OnPropertyChanged(nameof(HasPublishedApps));
        OnPropertyChanged(nameof(CanEvaluate)); OnPropertyChanged(nameof(CanPublishVersion));
        EvaluateCommand.NotifyCanExecuteChanged();
        ForgetVersionCommand.NotifyCanExecuteChanged();
        RunFromPrepareCommand.NotifyCanExecuteChanged();
        PublishVersionCommand.NotifyCanExecuteChanged();
    }

    // ---------------- Published: where the current version stands in Intune and with its evaluator ----------------

    /// <summary>"Pending: since Oct 22 16:05", "Approved", or "Not started" when nobody has taken the version yet.</summary>
    public string EvaluationStatusText
    {
        get
        {
            var vs = CurrentVersionState;
            if (vs is null) return "";
            var text = Choices.EvaluationLabel(vs.EvaluationStatus);
            if (vs.AssignedAt is { } at && vs.EvaluationStatus is State.EvaluationStatus.Pending or State.EvaluationStatus.InProgress)
                text += $" since {at.ToLocalTime():MMM d HH:mm}";
            return text;
        }
    }

    /// <summary>The technicians evaluating the current version (UPNs), or "nobody yet".</summary>
    public string AssigneesText => CurrentVersionState is { AssignedTo.Count: > 0 } vs ? string.Join(", ", vs.AssignedTo) : "nobody yet";

    public string EvaluationNotesText => CurrentVersionState?.EvaluationNotes ?? "";
    public bool HasEvaluationNotes => !string.IsNullOrWhiteSpace(EvaluationNotesText);

    /// <summary>One row per Intune app the current version was published as (PublishIds, with the read-back record when there is one).</summary>
    public IReadOnlyList<PublishedAppRow> PublishedApps
    {
        get
        {
            var vs = CurrentVersionState;
            if (vs is null) return Array.Empty<PublishedAppRow>();
            var rows = new List<PublishedAppRow>();
            foreach (var (key, id) in vs.PublishIds.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                vs.Published.TryGetValue(key, out var record);
                rows.Add(PublishedAppRow.From(key, id, record));
            }
            // A read-back record without a PublishIds entry (older state files) still gets a row.
            foreach (var (key, record) in vs.Published.Where(p => !vs.PublishIds.ContainsKey(p.Key)).OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                rows.Add(PublishedAppRow.From(key, record.AppId, record));
            return rows;
        }
    }

    public bool HasPublishedApps => PublishedApps.Count > 0;

    /// <summary>The Evaluation action needs a version to record against.</summary>
    public bool CanEvaluate => CurrentVersionState is not null;

    [RelayCommand]
    private void OpenInBrowser(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Status = $"Could not open the browser: {ex.Message}"; }
    }

    /// <summary>
    /// The technician's side of a NewVersion mail: take the version, say where it stands, leave notes. Written
    /// through Evaluation.Apply (the same rules as `AlwaysBlueService evaluate`) into the state store, never into the policy file.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanEvaluate))]
    private async Task EvaluateAsync()
    {
        var vs = CurrentVersionState;
        if (vs is null) { Status = "No version to evaluate yet: run the app first."; return; }
        var vm = new EvaluationViewModel(Name, vs.Version, vs.EvaluationStatus, vs.AssignedTo, vs.EvaluationNotes);
        while (true)
        {
            // A fresh view each time: a closed dialog keeps its content as a logical child.
            var apply = await FluentDialog.ShowFormAsync($"Evaluate {Name} {vs.Version}", new EvaluationDialog { DataContext = vm }, "Apply", "Cancel", 640);
            if (!apply) return;
            if (vm.Validate() is { } problem) { vm.Error = problem; continue; }
            break;
        }
        IsBusy = true;
        try
        {
            var version = vs.Version;
            var changed = await Task.Run(() =>
            {
                var who = State.Evaluation.CurrentUserPrincipalName();
                var store = _core.ReadOnlyState;
                // Under the state lock: a run saving this app at the same moment loses nothing, and neither does this.
                string? result = null;
                State.VersionState? target = null;
                store.UpdateApp(Name, s =>
                {
                    if (s.Versions.TryGetValue(version, out target)) result = State.Evaluation.Apply(target, vm.Assignees(who), vm.Status, vm.Notes, who, DateTimeOffset.UtcNow);
                    return s;
                });
                if (result is null || target is null)
                    throw new InvalidOperationException($"The history no longer has version {version} (cleaned up, or the data folder moved).");
                AppLogger.Info($"Apps: {who} set {Name} {version} to {target.EvaluationStatus} ({result})");
                return result;
            });
            var message = $"Evaluation of {version} saved: {changed}.";
            Status = message;
            // The list reloads from the state store; the message survives the reload into the fresh editor.
            _owner.SelectByName(Name, message);
            _owner.AfterChange(Name, deleted: false);
        }
        catch (Exception ex)
        {
            Status = $"Evaluation not saved: {ex.Message}";
            AppLogger.Exception($"Apps: evaluate {Name} failed", ex);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void OpenLocation(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (File.Exists(path) || Directory.Exists(path)) FluentDialog.OpenInExplorer(path);
        else Status = $"{path} no longer exists (cleaned up, or the data folder moved).";
    }

    [RelayCommand]
    private void OpenDownloads()
    {
        var root = Directory.Exists(DownloadsRoot) ? DownloadsRoot : Path.Combine(_core.Config.Paths.WorkPath, "Downloads");
        Directory.CreateDirectory(root);
        FluentDialog.OpenInExplorer(root);
    }

    /// <summary>Who a version check asks, for the status line: Evergreen, the custom app, winget.</summary>
    internal static string AskingWhom(ProviderKind kind) => kind == ProviderKind.AlwaysBlue ? "the custom app" : SourceKinds.For(kind).DisplayName;

    [RelayCommand]
    private async Task CheckVersionsAsync()
    {
        var problems = new List<string>();
        var entry = BuildEntry(problems);
        IsBusy = true;
        Status = $"Asking {AskingWhom(entry.Source.Provider)} what {entry.Source.App} offers today...";
        try
        {
            var tooling = await _core.ToolingAsync();
            var preview = await Task.Run(() => tooling.PreviewAsync(entry.Source, entry.Version, Row.State?.CurrentVersion, CancellationToken.None));
            Status = "";
            var vm = new VersionsViewModel(preview, entry.Source.Select, Row.State?.CurrentVersion, entry.Source.Where);
            while (true)
            {
                // A fresh view each time: a closed dialog keeps its content as a logical child.
                var apply = await FluentDialog.ShowFormAsync($"Versions for {Name}", new VersionsDialog { DataContext = vm }, "Apply filter", "Close");
                if (!apply) break;
                if (vm.PickedSelect is null)
                {
                    // Apply with no row picked: say so instead of closing silently.
                    vm.Status = "Press Use on a row first: its properties become the filter. Or press Close to keep the filter as it is.";
                    continue;
                }
                SelectRows.Clear();
                foreach (var (k, v) in vm.PickedSelect) SelectRows.Add(new FilterRow(k, v));
                Status = "Filter updated from the row you picked. Save to keep it.";
                break;
            }
        }
        catch (Exception ex) { Status = $"Check versions failed: {ex.Message}"; }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void OpenFile() => AppsViewModel.OpenFile(FilePath);

    [RelayCommand]
    private void InspectBundle()
    {
        var path = Blank(TemplateBundle) ?? Row.State?.Versions.Values.Where(v => v.BundlePath is not null).OrderByDescending(v => v.DiscoveredUtc).Select(v => v.BundlePath).FirstOrDefault();
        if (path is null) { Status = "No template bundle and no prepared bundle yet."; return; }
        global::AlwaysBlue.App.GetService<BundlesViewModel>().Open(Environment.ExpandEnvironmentVariables(path));
        NavigationRequests.Open(NavigationSection.Bundles);
    }

    [RelayCommand]
    private void BrowseTemplate()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = $"Template bundle for {Name}" };
        var current = Environment.ExpandEnvironmentVariables(TemplateBundle ?? "");
        if (Directory.Exists(current)) dialog.InitialDirectory = current;
        if (dialog.ShowDialog() == true) TemplateBundle = dialog.FolderName;
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (!await FluentDialog.ConfirmAsync("Delete app policy",
                $"Delete {Name}? The file catalog\\{Name}.json is removed; its history and the bundles already built stay on disk. To stop running it but keep its settings, turn off Enabled instead.",
                "Delete", "Cancel")) return;
        try
        {
            File.Delete(FilePath);
            AppLogger.Info($"Apps: deleted {FilePath}");
            IsDirty = false;
            _owner.AfterChange(Name, deleted: true);
        }
        catch (Exception ex) { Status = $"Not deleted: {ex.Message}"; }
    }

    /// <summary>Forget the current version: its state entry and its files. Published versions are refused (the service says why).</summary>
    [RelayCommand(CanExecute = nameof(CanEvaluate))]
    private async Task ForgetVersionAsync()
    {
        var vs = CurrentVersionState;
        if (vs is null) return;
        if (_core.IsRunning) { Status = "A run is going: forget the version when it has finished (see Runs)."; return; }
        if (!await FluentDialog.ConfirmAsync("Forget version",
                $"Forget {Name} {vs.Version}? Its state entry goes, and so do its download, bundle and package in AlwaysBlue's work folder. The next run takes {vs.Version} again as a new version. The app policy stays.{KeptPreview(vs)}",
                "Forget", "Cancel")) return;
        try
        {
            var report = await Task.Run(() => Services.StateCleanup.ForgetVersion(_core.Config, _core.ReadOnlyState, Name, vs.Version, keepFiles: false, force: false, _core.Log));
            Status = ForgetResultText(vs.Version, report);
            if (report.DidAnything) _owner.AfterChange(Name, deleted: false);
        }
        catch (Exception ex) { Status = $"Not forgotten: {ex.Message}"; }
    }

    /// <summary>Forget everything about this app: its state file and its work folders. The policy stays.</summary>
    [RelayCommand]
    private async Task ForgetAppAsync()
    {
        if (_core.IsRunning) { Status = "A run is going: forget the app when it has finished (see Runs)."; return; }
        if (!await FluentDialog.ConfirmAsync("Forget this app's history",
                $"Forget everything AlwaysBlue remembers about {Name}? Every version it saw, its failures, and its downloads, bundles and packages in AlwaysBlue's work folder are removed. The app policy stays, and the next run starts from nothing. A version published to Intune stops this: use undo-publish first.{KeptPreview(Row.State?.Versions.Values.ToArray() ?? Array.Empty<State.VersionState>())}",
                "Forget", "Cancel")) return;
        try
        {
            var report = await Task.Run(() => Services.StateCleanup.ForgetApp(_core.Config, _core.ReadOnlyState, Name, keepFiles: false, force: false, _core.Log));
            Status = ForgetResultText(Name, report);
            if (report.DidAnything) _owner.AfterChange(Name, deleted: false);
        }
        catch (Exception ex) { Status = $"Not forgotten: {ex.Message}"; }
    }

    /// <summary>
    /// The confirmation's last sentence: the bundles and packages the state names outside AlwaysBlue's work folder
    /// (a bundle on a share), which a forget leaves in place. Empty when there are none.
    /// </summary>
    private string KeptPreview(params State.VersionState[] versions)
    {
        var work = _core.Config.Paths.WorkPath;
        var outside = versions.SelectMany(v => new[] { v.DownloadPath is null ? null : Path.GetDirectoryName(v.DownloadPath), v.BundlePath, v.IntunewinPath })
            .Where(p => !string.IsNullOrWhiteSpace(p) && !Services.StateCleanup.IsInside(p!, work))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return outside.Count == 0 ? "" : $"{Environment.NewLine}{Environment.NewLine}Left in place (outside AlwaysBlue's work folder): {string.Join(", ", outside)}";
    }

    /// <summary>What the status line says after a forget: what went, then the refusals and problems, then what was left in place.</summary>
    internal static string ForgetResultText(string subject, Services.ForgetReport report)
    {
        var parts = new List<string>();
        if (report.DidAnything) parts.Add($"{subject} forgotten: {report}.");
        parts.AddRange(report.Notes);
        if (report.KeptText is { } kept) parts.Add(kept + ".");
        return parts.Count == 0 ? $"{subject}: nothing to forget." : string.Join(" ", parts);
    }

    // An empty line to fill in (a property and its value); Check versions fills it from a real download instead.
    [RelayCommand] private void AddSelectRow() => SelectRows.Add(new FilterRow());
    [RelayCommand] private void RemoveSelectRow(FilterRow? row) { if (row is not null) SelectRows.Remove(row); }

    [RelayCommand]
    private void AddStep()
    {
        var step = new StepRow { Do = PrepareAction.Copy, Source = "{{Staging}}/**/*.msi", To = "{{Binaries}}" };
        Steps.Add(step);
        SelectedStep = step;
    }

    [RelayCommand]
    private void AddCheck()
    {
        var check = new CheckRow { Do = IntegrityCheckAction.TextVersion, Archive = "*.zip", In = "VERSION" };
        check.PropertyChanged += ChildChanged;
        Checks.Add(check);
        SelectedCheck = check;
    }

    /// <summary>The row's X (the filter rows' pattern); with no row given, the selected check goes.</summary>
    [RelayCommand]
    private void RemoveCheck(CheckRow? row)
    {
        row ??= SelectedCheck;
        if (row is null) return;
        var i = Checks.IndexOf(row);
        Checks.Remove(row);
        SelectedCheck = Checks.Count == 0 ? null : Checks[Math.Min(i, Checks.Count - 1)];
    }

    [RelayCommand]
    private void RemoveStep()
    {
        if (SelectedStep is null) return;
        var i = Steps.IndexOf(SelectedStep);
        Steps.Remove(SelectedStep);
        SelectedStep = Steps.Count == 0 ? null : Steps[Math.Min(i, Steps.Count - 1)];
    }

    [RelayCommand]
    private void MoveStepUp()
    {
        if (SelectedStep is null) return;
        var i = Steps.IndexOf(SelectedStep);
        if (i > 0) Steps.Move(i, i - 1);
    }

    [RelayCommand]
    private void MoveStepDown()
    {
        if (SelectedStep is null) return;
        var i = Steps.IndexOf(SelectedStep);
        if (i >= 0 && i < Steps.Count - 1) Steps.Move(i, i + 1);
    }

    // -----------------------------------------------------------------------

    private static string Lines(IEnumerable<string> values) => string.Join(Environment.NewLine, values);

    /// <summary>One value per line; blank lines dropped. (Not commas: signer subjects contain them.)</summary>
    private static List<string> Split(string text)
        => (text ?? "").Split('\n').Select(s => s.Trim().TrimEnd('\r')).Where(s => s.Length > 0).ToList();

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static int Int(string text, string label, int fallback, List<string> problems)
    {
        if (int.TryParse((text ?? "").Trim(), out var n)) return n;
        problems.Add($"{label} must be a whole number (was '{text}')");
        return fallback;
    }
}
