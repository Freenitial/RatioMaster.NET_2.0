namespace RatioMaster.ViewModels;

using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RatioMaster.Engine;
using RatioMaster.Localization;
using RatioMaster.Models;
using RatioMaster.Services;

/// <summary>A stop rule as listed in the Stop box: stable value, localized label.</summary>
public sealed record StopOption(StopCondition Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>A proxy protocol as listed in the Type box.</summary>
public sealed record ProxyOption(ProxyKind Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// One tab: every field its view binds to. The other parts of the class hold its torrent, its session and its saved
/// state.
/// </summary>
public sealed partial class RatioTabViewModel : ObservableObject
{
    private const int GraphPoints = 90;
    private const int DefaultIntervalSeconds = 1800;

    private bool activityCounted;
    private bool released;

    // Set while the program itself writes the client, the key or the peer ID, which is then not a choice of the user.
    private bool suppressVersionReload;
    private bool assigningIdentity;
    private bool keyIsGenerated;
    private bool peerIdIsGenerated;

    // ── Header / torrent ──
    [ObservableProperty]
    private string tabName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TabTip))]
    private string torrentFilePath = string.Empty;

    /// <summary>The tooltip of the tab; null shows none, where an empty text would show an empty box.</summary>
    public string? TabTip => string.IsNullOrEmpty(TorrentFilePath) ? null : TorrentFilePath;

    [ObservableProperty]
    private string tracker = string.Empty;

    [ObservableProperty]
    private string hashHex = string.Empty;

    [ObservableProperty]
    private string torrentSize = string.Empty;

    [ObservableProperty]
    private bool smallTorrentWarning;

    public string SizeTip => SmallTorrentWarning ? Strings.SizeTipSmall : Strings.SizeTip;

    partial void OnSmallTorrentWarningChanged(bool value) => OnPropertyChanged(nameof(SizeTip));

    [ObservableProperty]
    private bool manualUpdatePending;

    [ObservableProperty]
    private string nextUpdateCountdown = "00:00:00";

    /// <summary>Seconds the tracker's minimum interval still forbids an update.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ManualUpdateHint))]
    private int manualUpdateWait;

    public string ManualUpdateHint => ManualUpdateWait > 0 ? Strings.ManualUpdateAvailableIn(Format.Countdown(ManualUpdateWait)) : Strings.ManualUpdateTip;

    // Independent upload and download speed variation; rates are expressed in MiB/s.
    [ObservableProperty]
    private string uploadSpeed = "100";

    [ObservableProperty]
    private bool randomUpload = true;

    [ObservableProperty]
    private string downloadSpeed = "0";

    [ObservableProperty]
    private bool randomDownload = true;

    // ── Options ──
    [ObservableProperty]
    private string intervalText = "1800";

    [ObservableProperty]
    private string finishedText = "100";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedStopOption))]
    private StopCondition selectedStopWhen = StopCondition.UploadAbove;

    [ObservableProperty]
    private string stopValue = "1000";

    [ObservableProperty]
    private bool stopValueVisible = true;

    [ObservableProperty]
    private string stopUnit = Strings.UnitGiB;

    // ── Client emulation ──
    [ObservableProperty]
    private string selectedFamily = ClientCatalog.DefaultFamily;

    [ObservableProperty]
    private string selectedVersion = ClientCatalog.DefaultVersion;

    [ObservableProperty]
    private string customKey = string.Empty;

    [ObservableProperty]
    private string customPeerId = string.Empty;

    /// <summary>Empty = the port shared by every tab of this client (see <see cref="PortPlaceholder"/>).</summary>
    [ObservableProperty]
    private string customPort = string.Empty;

    /// <summary>Empty = the client's own numwant.</summary>
    [ObservableProperty]
    private string customPeers = string.Empty;

    [ObservableProperty]
    private string portPlaceholder = string.Empty;

    [ObservableProperty]
    private string peersPlaceholder = string.Empty;

    [ObservableProperty]
    private bool realisticMode = true;

    // ── Other settings ──
    [ObservableProperty]
    private bool useTcpListener = true;

    [ObservableProperty]
    private bool requestScrape = true;

    // ── Proxy ──
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedProxyOption))]
    private ProxyKind selectedProxyKind = ProxyKind.None;

    [ObservableProperty]
    private string proxyHost = string.Empty;

    [ObservableProperty]
    private string proxyUser = string.Empty;

    [ObservableProperty]
    private string proxyPass = string.Empty;

    [ObservableProperty]
    private string proxyPort = string.Empty;

    // ── Log ──
    [ObservableProperty]
    private bool enableLog = true;

    [ObservableProperty]
    private string logText = string.Empty;

    [ObservableProperty]
    private string logFilter = string.Empty;

    [ObservableProperty]
    private bool followLog = true;

    public string VisibleLogText => string.IsNullOrEmpty(LogFilter) ? LogText
        : string.Join('\n', LogText.Split('\n').Where(line => line.Contains(LogFilter, StringComparison.OrdinalIgnoreCase)));

    partial void OnLogTextChanged(string value) => OnPropertyChanged(nameof(VisibleLogText));
    partial void OnLogFilterChanged(string value) => OnPropertyChanged(nameof(VisibleLogText));

    [RelayCommand]
    private void ClearLogFilter() => LogFilter = string.Empty;

    // ── Live stats ──
    [ObservableProperty]
    private string uploadedText = "0";

    [ObservableProperty]
    private string downloadedText = "0";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RatioText))]
    private double ratio;

    public string RatioText => Format.Number(Ratio);

    /// <summary>Completion of the torrent's data, as the tracker's "left" describes it; negative while unknown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    private double progressPercent = -1;

    public string ProgressText => ProgressPercent < 0 ? "-" : Format.Percent(ProgressPercent);

    [ObservableProperty]
    private string seedersCountText = "-";

    [ObservableProperty]
    private string leechersCountText = "-";

    [ObservableProperty]
    private string totalTimeText = "00:00";

    private Func<string> timerSource = () => Strings.TimerIdle;
    private Func<string> statusSource = () => Strings.StatusIdle;

    /// <summary>The countdown, or a state such as idle or stopped that follows the interface language.</summary>
    public string TimerText
    {
        get => timerSource();
        set => ShowTimer(() => value);
    }

    /// <summary>The tab's status line; states written by the program follow a change of interface language.</summary>
    public string StatusText
    {
        get => statusSource();
        set => ShowStatus(() => value);
    }

    private void ShowTimer(Func<string> text)
    {
        timerSource = text;
        OnPropertyChanged(nameof(TimerText));
    }

    internal void ShowStatus(Func<string> text)
    {
        statusSource = text;
        OnPropertyChanged(nameof(StatusText));
    }

    /// <summary>Incremented whenever counters reach a point worth saving (accepted announce, stop).</summary>
    [ObservableProperty]
    private int countersRevision;

    // The alert line under the terminal: always the CURRENT condition (each message replaces the previous),
    // unlike the append-only log. Its level also drives this tab's dot colour in the tab strip.
    [ObservableProperty]
    private string alertMessage = string.Empty;

    [ObservableProperty]
    private AlertLevel alertLevel = AlertLevel.None;

    [ObservableProperty]
    private bool isRunning;

    [ObservableProperty]
    private bool isActive;

    // Rolling upload-rate history (bytes/s) for the live graph.
    [ObservableProperty]
    private double[] graphValues = new double[GraphPoints];

    public RatioTabViewModel(string tabName)
    {
        this.tabName = tabName;
        foreach (ClientFamily family in ClientCatalog.Families) ClientFamilies.Add(family.Name);
        LoadVersions(SelectedFamily);
        RegenerateValues();
        RefreshLocalizedOptions();
        PublishRates();
        PublishStopCondition();
        engine = CreateEngine();
    }

    public ObservableCollection<string> ClientFamilies { get; } = [];

    public ObservableCollection<string> Versions { get; } = [];

    public ObservableCollection<StopOption> StopWhenOptions { get; } = [];

    public ObservableCollection<ProxyOption> ProxyTypes { get; } = [];

    public StopOption? SelectedStopOption
    {
        get => StopWhenOptions.FirstOrDefault(option => option.Value == SelectedStopWhen);
        set { if (value is not null) SelectedStopWhen = value.Value; }
    }

    public ProxyOption? SelectedProxyOption
    {
        get => ProxyTypes.FirstOrDefault(option => option.Value == SelectedProxyKind);
        set { if (value is not null) SelectedProxyKind = value.Value; }
    }

    /// <summary>Rebuilds every list and text derived from the interface language.</summary>
    internal void RefreshLocalizedOptions()
    {
        StopCondition stop = SelectedStopWhen;
        ProxyKind proxy = SelectedProxyKind;
        StopWhenOptions.Clear();
        foreach (StopCondition condition in new[]
        {
            StopCondition.Never, StopCondition.RatioAbove, StopCondition.UploadAbove, StopCondition.DownloadAbove,
            StopCondition.AfterTime, StopCondition.SeedersBelow, StopCondition.LeechersBelow, StopCondition.SwarmRatioBelow,
        }) StopWhenOptions.Add(new StopOption(condition, Strings.StopLabel(condition)));
        ProxyTypes.Clear();
        foreach (ProxyKind kind in new[] { ProxyKind.None, ProxyKind.HttpConnect, ProxyKind.Socks4, ProxyKind.Socks4a, ProxyKind.Socks5 })
            ProxyTypes.Add(new ProxyOption(kind, Strings.ProxyLabel(kind)));
        SelectedStopWhen = stop;
        SelectedProxyKind = proxy;
        OnPropertyChanged(nameof(SelectedStopOption));
        OnPropertyChanged(nameof(SelectedProxyOption));
        StopUnit = Strings.StopUnit(SelectedStopWhen);
        OnPropertyChanged(nameof(SizeTip));
        OnPropertyChanged(nameof(PrimaryActionText));
        OnPropertyChanged(nameof(ManualUpdateHint));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(TimerText));
        OnPropertyChanged(nameof(RatioText));
        OnPropertyChanged(nameof(ProgressText));
        RefreshIdentityPlaceholders();
        if (loadedTorrent is not null) TorrentSize = Format.FileSize(TotalLength);
        UploadedText = Format.FileSize(Math.Max(lastUploaded, resumeUploaded));
        DownloadedText = Format.FileSize(Math.Max(lastDownloaded, resumeDownloaded));
    }

    // ── Onboarding pulse hints ──
    // torrent-file box  →(torrent loaded)→  stop-value box  →(user touches it/combo)→  START button.
    // Opening a new tab flags a power user and kills all pulsing for the rest of the session.
    private static bool pulsingDisabledGlobally;
    private PulseStage pulseStage = pulsingDisabledGlobally ? PulseStage.None : PulseStage.TorrentFile;

    public bool TorrentInputPulsing => !pulsingDisabledGlobally && !IsRunning && pulseStage == PulseStage.TorrentFile;

    public bool StopValuePulsing => !pulsingDisabledGlobally && !IsRunning && pulseStage == PulseStage.StopValue && StopValueVisible;

    public bool StartButtonPulsing => !pulsingDisabledGlobally && !IsRunning && pulseStage == PulseStage.StartButton;

    public bool StopUnitVisible => !string.IsNullOrEmpty(StopUnit);

    public bool InputsEnabled => !released && !IsRunning && !IsPreparing && !IsTransitioning && !IsClosing;
    public bool CanToggleSession => !released && !IsPreparing && !IsTransitioning && !IsClosing;
    public bool CanManualUpdate => IsRunning && !IsClosing && !IsTransitioning && !IsAnnouncing && !ManualUpdateSending && ManualUpdateWait == 0;
    public string PrimaryActionText => !IsRunning ? Strings.ActionStart : IsPaused ? Strings.ActionResume : Strings.ActionPause;

    public bool TabIsPaused => IsRunning && (IsPaused || UploadPausedNoLeechers);
    public bool TabIsRunning => IsRunning && !TabIsPaused;
    public bool TabIsFinished => !IsRunning && !IsPreparing && !IsTransitioning && HasFinished;
    [ObservableProperty] private bool hasFinished;
    partial void OnHasFinishedChanged(bool value) => NotifySessionState();

    [ObservableProperty] private bool isClosing;
    [ObservableProperty] private bool isPreparing;
    partial void OnIsPreparingChanged(bool value) => NotifySessionState();
    partial void OnIsClosingChanged(bool value) => NotifySessionState();
    [ObservableProperty] private bool isPaused;
    [ObservableProperty] private bool uploadPausedNoLeechers;
    [ObservableProperty] private bool isTransitioning;
    [ObservableProperty] private bool isAnnouncing;
    [ObservableProperty] private bool manualUpdateSending;

    private void NotifySessionState()
    {
        bool shouldCount = IsRunning || IsTransitioning;
        if (activityCounted != shouldCount)
        {
            activityCounted = shouldCount;
            if (shouldCount) SessionActivity.Entered(); else SessionActivity.Exited();
        }
        OnPropertyChanged(nameof(InputsEnabled));
        OnPropertyChanged(nameof(CanToggleSession));
        OnPropertyChanged(nameof(CanManualUpdate));
        OnPropertyChanged(nameof(PrimaryActionText));
        OnPropertyChanged(nameof(DotState));
        OnPropertyChanged(nameof(TabIsPaused));
        OnPropertyChanged(nameof(TabIsRunning));
        OnPropertyChanged(nameof(TabIsFinished));
        StartCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        ManualUpdateCommand.NotifyCanExecuteChanged();
        ConfirmManualUpdateCommand.NotifyCanExecuteChanged();
        SetDefaultsCommand.NotifyCanExecuteChanged();
    }
    partial void OnIsPausedChanged(bool value) => NotifySessionState();
    partial void OnUploadPausedNoLeechersChanged(bool value) => NotifySessionState();
    partial void OnIsTransitioningChanged(bool value) => NotifySessionState();
    partial void OnIsAnnouncingChanged(bool value) => NotifySessionState();
    partial void OnManualUpdateSendingChanged(bool value) => NotifySessionState();

    /// <summary>The countdown changes every second, but the buttons only when it starts and ends.</summary>
    partial void OnManualUpdateWaitChanged(int oldValue, int newValue)
    {
        if (oldValue == 0 || newValue == 0) NotifySessionState();
    }

    /// <summary>Colour of the tab's dot: a problem always outranks the run state, so a failing tab stays
    /// visible in the strip even while another tab is selected.</summary>
    public TabDotState DotState => AlertLevel switch
    {
        AlertLevel.Error => TabDotState.Error,
        AlertLevel.Warning => TabDotState.Warning,
        _ => IsRunning && (IsPaused || UploadPausedNoLeechers) ? TabDotState.Warning
            : IsRunning ? TabDotState.Running : HasFinished && !IsPreparing && !IsTransitioning ? TabDotState.Finished : TabDotState.Idle,
    };

    partial void OnAlertLevelChanged(AlertLevel value) => OnPropertyChanged(nameof(DotState));

    // ══════════════════════ Commands on the settings ══════════════════════
    [RelayCommand(CanExecute = nameof(InputsEnabled))]
    private void SetDefaults()
    {
        SelectedFamily = ClientCatalog.DefaultFamily;
        LoadVersions(SelectedFamily);
        SelectedVersion = ClientCatalog.DefaultVersion;

        UploadSpeed = "100";
        RandomUpload = true;
        DownloadSpeed = "0";
        RandomDownload = true;

        IntervalText = "1800";
        FinishedText = "100";
        resumeHave = -1;
        SelectedStopWhen = StopCondition.UploadAbove;
        StopValue = "1000";
        StopValueVisible = true;
        StopUnit = Strings.UnitGiB;

        UseTcpListener = true;
        RequestScrape = true;

        SelectedProxyKind = ProxyKind.None;
        ProxyHost = string.Empty;
        ProxyUser = string.Empty;
        ProxyPass = string.Empty;
        ProxyPort = string.Empty;

        EnableLog = true;
        RealisticMode = true;
        CustomPort = string.Empty;
        CustomPeers = string.Empty;
        RegenerateValues();

        // Resetting settings preserves this torrent's counters and every other tab's saved state.
        ClearLog();
    }

    /// <summary>New key and peer ID for the selected client. Port and peer count keep their own setting.</summary>
    [RelayCommand]
    private void RegenerateValues()
    {
        ClientProfile client = ClientCatalog.Create(SelectedFamily, SelectedVersion);
        AssignIdentity(() =>
        {
            CustomKey = client.Key;
            CustomPeerId = PeerIdentityText.Format(client.PeerID);
        });
        keyIsGenerated = peerIdIsGenerated = true;
        RefreshIdentityPlaceholders();
    }

    /// <summary>Writes the key or the peer ID without marking it as typed by the user.</summary>
    private void AssignIdentity(Action write)
    {
        assigningIdentity = true;
        try { write(); }
        finally { assigningIdentity = false; }
    }

    /// <summary>Shows the shared port and default numwant the empty fields stand for.</summary>
    private void RefreshIdentityPlaceholders()
    {
        ClientProfileDefinition definition = ClientCatalog.Definition(SelectedFamily, SelectedVersion);
        int? shared = ListeningPortBook.Peek(definition.Name, ListeningPortBook.Route(BuildProxy()));
        PortPlaceholder = shared is int port ? Strings.AutoValue(port.ToString(CultureInfo.InvariantCulture)) : Strings.AutoPort;
        PeersPlaceholder = Strings.AutoValue(definition.NumWant.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Called on the UI thread by the window model when a client's shared port is assigned.</summary>
    internal void OnPortBookChanged()
    {
        if (!released) RefreshIdentityPlaceholders();
    }

    internal void ReleaseResources()
    {
        released = true;
        startPreparation?.Cancel();
        terminalBuffer.Clear();
        SetTorrentSource(null);
        NotifySessionState();
    }

    private void LoadVersions(string family)
    {
        Versions.Clear();
        foreach (string version in ClientCatalog.Families.FirstOrDefault(item => item.Name == family)?.Versions ?? []) Versions.Add(version);
    }

    // ══════════════════════ Pulse hints ══════════════════════

    /// <summary>User clicked the Stop-value box or its combo — move the hint to START.</summary>
    public void NotifyStopInteraction()
    {
        if (!pulsingDisabledGlobally && pulseStage == PulseStage.StopValue)
        {
            SetPulseStage(PulseStage.StartButton);
        }
    }

    /// <summary>A new tab was opened → power user; kill pulsing everywhere for the session.</summary>
    internal static void DisablePulsingGlobally() => pulsingDisabledGlobally = true;

    /// <summary>Re-evaluate the pulse bindings (e.g. after the global disable flips).</summary>
    internal void RefreshPulse() => RaisePulse();

    private void SetPulseStage(PulseStage stage)
    {
        if (pulseStage == stage)
        {
            return;
        }

        pulseStage = stage;
        RaisePulse();
    }

    private void RaisePulse()
    {
        OnPropertyChanged(nameof(TorrentInputPulsing));
        OnPropertyChanged(nameof(StopValuePulsing));
        OnPropertyChanged(nameof(StartButtonPulsing));
    }

    // ══════════════════════ Change hooks ══════════════════════
    partial void OnCustomKeyChanged(string value)
    {
        if (!assigningIdentity) keyIsGenerated = false;
    }

    partial void OnCustomPeerIdChanged(string value)
    {
        if (!assigningIdentity) peerIdIsGenerated = false;
    }

    partial void OnSelectedProxyKindChanged(ProxyKind value) => RefreshIdentityPlaceholders();
    partial void OnProxyHostChanged(string value) => RefreshIdentityPlaceholders();
    partial void OnProxyPortChanged(string value) => RefreshIdentityPlaceholders();

    partial void OnIsRunningChanged(bool value)
    {
        if (value) HasFinished = false;
        else { ManualUpdatePending = false; IsPaused = UploadPausedNoLeechers = IsAnnouncing = false; }
        RaisePulse();
        NotifySessionState();
    }

    partial void OnStopUnitChanged(string value) => OnPropertyChanged(nameof(StopUnitVisible));

    partial void OnSelectedFamilyChanged(string value)
    {
        if (suppressVersionReload) return;
        suppressVersionReload = true;
        LoadVersions(value);
        SelectedVersion = Versions.Count > 0 ? Versions[0] : string.Empty;
        suppressVersionReload = false;
        CustomPeers = string.Empty;
        RegenerateValues();
    }

    partial void OnSelectedVersionChanged(string value)
    {
        if (!suppressVersionReload && !string.IsNullOrEmpty(value))
        {
            RegenerateValues();
        }
    }

    partial void OnSelectedStopWhenChanged(StopCondition value)
    {
        (StopValue, StopValueVisible) = value switch
        {
            StopCondition.RatioAbove => ("2.0", true),
            StopCondition.SwarmRatioBelow => ("1.0", true),
            StopCondition.AfterTime => ("3600", true),
            StopCondition.SeedersBelow or StopCondition.LeechersBelow => ("10", true),
            StopCondition.UploadAbove or StopCondition.DownloadAbove => ("1000", true),
            _ => (string.Empty, false),
        };
        StopUnit = Strings.StopUnit(value);

        RaisePulse(); // StopValueVisible affects StopValuePulsing
        PublishStopCondition();
    }
}

internal enum PulseStage
{
    TorrentFile,
    StopValue,
    StartButton,
    None,
}
