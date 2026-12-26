namespace RatioMaster.ViewModels;

using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using RatioMaster.BitTorrent;
using RatioMaster.Engine;
using RatioMaster.Localization;
using RatioMaster.Models;
using RatioMaster.Services;

/// <summary>The session of a tab: checks before the start, the engine and what it reports.</summary>
public sealed partial class RatioTabViewModel : IEngineHost
{
    /// <summary>Far above any connection, and low enough for a session of years not to overflow its counters.</summary>
    private const double MaximumRateMiB = long.MaxValue / (1024.0 * 1024 * 2);

    /// <summary>
    /// Showing a line lays out the whole terminal again, tens of milliseconds once it is full: the ten or so lines of
    /// one announce are shown together.
    /// </summary>
    private static readonly TimeSpan LogDelay = TimeSpan.FromMilliseconds(200);

    private RatioEngine engine;
    private Task pendingStop = Task.CompletedTask;
    private CancellationTokenSource? startPreparation;
    private readonly TerminalBuffer terminalBuffer = new();
    private readonly TransferRateHistory uploadHistory = new(GraphPoints);
    private long lastUploaded;
    private long lastDownloaded;

    // Read by the engine at every tick, from its own thread; written when the text of their field changes.
    private long uploadRate;
    private long downloadRate;
    private StopConditionSettings stopCondition = new(StopCondition.Never, double.NaN);

    /// <summary>Set by the window model: names another tab announcing the same torrent to the same tracker.</summary>
    internal Func<RatioTabViewModel, bool, RatioTabViewModel?>? FindTwin { get; set; }

    bool IEngineHost.UseTcpListener => UseTcpListener;
    bool IEngineHost.RequestScrape => RequestScrape;
    long IEngineHost.UploadRateBytes => Volatile.Read(ref uploadRate);
    long IEngineHost.DownloadRateBytes => Volatile.Read(ref downloadRate);
    bool IEngineHost.RandomUploadEnabled => RandomUpload;
    bool IEngineHost.RandomDownloadEnabled => RandomDownload;
    StopConditionSettings IEngineHost.StopCondition => Volatile.Read(ref stopCondition);

    partial void OnUploadSpeedChanged(string value) => PublishRates();
    partial void OnDownloadSpeedChanged(string value) => PublishRates();
    partial void OnStopValueChanged(string value) => PublishStopCondition();

    /// <summary>A rate that cannot be read counts as zero while it is being typed.</summary>
    private void PublishRates()
    {
        Volatile.Write(ref uploadRate, ParseRate(UploadSpeed) ?? 0);
        Volatile.Write(ref downloadRate, ParseRate(DownloadSpeed) ?? 0);
    }

    private void PublishStopCondition() =>
        Volatile.Write(ref stopCondition, new StopConditionSettings(SelectedStopWhen, StopValue.ParseDoubleOr(double.NaN)));

    /// <summary>MiB/s as typed, with a dot or a comma, in bytes per second; null when it is not a usable rate.</summary>
    private static long? ParseRate(string text) =>
        text.ParseDoubleOr(double.NaN) is >= 0 and <= MaximumRateMiB and var rate ? (long)(rate * 1024 * 1024) : null;

    private RatioEngine CreateEngine()
    {
        RatioEngine created = new(this);
        int statsPending = 0;

        // An engine keeps reporting for a moment after another one replaced it, and after its tab was closed.
        void PostFromCurrent(Action action) => Post(() => { if (!released && ReferenceEquals(engine, created)) action(); });
        created.Log += message => { if (!released && ReferenceEquals(engine, created)) AppendLog(message); };
        created.KeyChanged += key => PostFromCurrent(() => { if (keyIsGenerated && (IsRunning || IsTransitioning)) AssignIdentity(() => CustomKey = key); });
        created.Announced += () => PostFromCurrent(() => CountersRevision++);
        created.Stopped += notice => PostFromCurrent(() => _ = OnEngineStoppedAsync(notice));
        created.Stats += _ =>
        {
            // One update waits at most: it reads the counters when it runs.
            if (Interlocked.Exchange(ref statsPending, 1) != 0) return;
            Post(() =>
            {
                Volatile.Write(ref statsPending, 0);
                if (!released && ReferenceEquals(engine, created)) ApplyStats(created.GetStats());
            });
        };
        return created;
    }

    // ══════════════════════ Start ══════════════════════

    /// <summary>Starts a stopped tab, pauses or resumes a running one.</summary>
    [RelayCommand(CanExecute = nameof(CanToggleSession))]
    private async Task Start()
    {
        if (!CanToggleSession) return;
        if (IsRunning)
        {
            if (engine.IsPaused) engine.Resume(); else engine.Pause();
            ApplyStats(engine.GetStats());
            return;
        }
        await pendingStop;
        if (!CanToggleSession) return;

        Tracker = Tracker.Trim();
        CustomPort = CustomPort.Trim();
        CustomPeers = CustomPeers.Trim();
        if (StartProblem() is { } problem)
        {
            AppendLog(problem);
            SetAlert(AlertLevel.Error, problem);
            return;
        }
        if (OperatingSystem.IsAndroidVersionAtLeast(37) && !await PrepareNetworkAsync()) return;

        SetAlert(AlertLevel.None, string.Empty);
        SetPulseStage(PulseStage.None); // the user reached Start: onboarding is over
        SessionConfig config = CreateSessionConfig();
        SeedersCountText = "-";
        LeechersCountText = "-";
        TotalTimeText = "00:00";
        ShowTimer(() => Strings.TimerUpdating);
        ShowStatus(() => Strings.StatusRunning);

        // The engine reports cumulative totals: the graph starts at the resumed one.
        lastUploaded = config.ResumeUploaded;
        uploadHistory.Reset(config.ResumeUploaded);
        GraphValues = uploadHistory.Snapshot();

        // Every session has its own engine, and with it its own callbacks.
        engine = CreateEngine();
        IsPaused = UploadPausedNoLeechers = false;
        IsRunning = true;
        try
        {
            engine.Start(config);

            // In the log: the alert line shows the state of the session from now on.
            if (config.Client.DescribeIdentityMismatch(config.PeerID) is not null) AppendLog(Strings.PeerIdMismatch(config.Client.Name));
            LogSharedPort(config);
        }
        catch (Exception error)
        {
            IsRunning = false;
            AppendLog(error.Message);
            SetAlert(AlertLevel.Error, error.Message);
            StatusText = error.Message;
        }
    }

    /// <summary>
    /// Why the tab cannot start as it is set, or null. A value that cannot be understood is refused: starting with a
    /// default in its place would announce something the user did not ask for, or never stop.
    /// </summary>
    private string? StartProblem()
    {
        if (loadedTorrent is not { } torrent || Tracker.Length == 0)
        {
            ShowStatus(() => Strings.StatusSelectTorrentFirst);
            return Strings.AlertNoTorrent;
        }
        if (!TrackerUrl.IsUsable(Tracker, out string scheme))
        {
            ShowStatus(() => Strings.StatusInvalidTracker);
            return Strings.InvalidTracker(Tracker);
        }

        // Two sessions announcing one torrent to one tracker look like two peers of the same account.
        if (FindTwin?.Invoke(this, true) is { } twin) return Strings.DuplicateRunning(twin.TabName);
        if (!ClientCatalog.TryFind(SelectedFamily, SelectedVersion, out ClientProfileDefinition client)) return Strings.ProfileUnavailable;
        if (torrent is { IsV2: true, IsHybrid: false } && !client.SupportsV2) return Strings.ProfileNoV2;
        if (SelectedProxyKind != ProxyKind.None)
        {
            if (string.IsNullOrWhiteSpace(ProxyHost) || !IsPort(ProxyPort)) return Strings.ProxyInvalid;
            if (scheme == "udp") return Strings.UdpProxyUnsupported;
        }
        if (ParseRate(UploadSpeed) is null || ParseRate(DownloadSpeed) is null) return Strings.SpeedsInvalid;
        if (CustomPort.Length > 0 && !IsPort(CustomPort)) return Strings.EnginePortRange;
        if (UnreadableField() is { } field) return Strings.FieldInvalid(field);
        if (CustomPeerId.Length > 0 && !PeerIdentityText.TryParse(CustomPeerId, out _)) return Strings.PeerIdInvalid;
        return null;
    }

    /// <summary>The label of a number that cannot be used.</summary>
    private string? UnreadableField() =>
        FinishedText.ParseDoubleOr(double.NaN) is not (>= 0 and <= 100) ? Strings.LabelFinished
        : !string.IsNullOrWhiteSpace(IntervalText) && IntervalText.ParseIntOr(0) <= 0 ? Strings.LabelInterval
        : CustomPeers.Length > 0 && CustomPeers.ParseIntOr(-1) < 0 ? Strings.LabelPeers
        : SelectedStopWhen != StopCondition.Never && StopValue.ParseDoubleOr(0) is not (> 0 and < double.PositiveInfinity) ? Strings.StopValueName
        : null;

    private static bool IsPort(string text) => text.ParseIntOr(0) is >= 1 and <= 65535;

    /// <summary>Asks Android for access to the local network when this session needs it; false when the start is given up.</summary>
    private async Task<bool> PrepareNetworkAsync()
    {
        using CancellationTokenSource preparation = new();
        startPreparation = preparation;
        IsPreparing = true;
        SessionNetworkDecision decision;
        try
        {
            ShowStatus(() => Strings.StatusCheckingNetwork);
            bool direct = SelectedProxyKind == ProxyKind.None;
            decision = await SessionNetworkAccess.PrepareAsync(direct ? new Uri(Tracker).DnsSafeHost : ProxyHost, UseTcpListener && direct, preparation.Token);
        }
        catch (OperationCanceledException) { return false; }
        finally { startPreparation = null; IsPreparing = false; }
        if (preparation.IsCancellationRequested || released || IsClosing) return false;
        switch (decision)
        {
            case SessionNetworkDecision.Cancelled:
                ShowStatus(() => Strings.StatusStartCancelled);
                return false;
            case SessionNetworkDecision.DeniedEndpoint:
                ShowStatus(() => Strings.StatusLocalPermission);
                SetAlert(AlertLevel.Error, Strings.LocalNetworkRequired);
                return false;
            case SessionNetworkDecision.DeniedListener:
                ShowLocalPeersUnavailable();
                break;
        }
        return true;
    }

    /// <summary>Freezes the settings for the engine. What was chosen automatically is written back to its field.</summary>
    private SessionConfig CreateSessionConfig()
    {
        ClientProfile client = ClientCatalog.Create(SelectedFamily, SelectedVersion);
        AssignIdentity(() =>
        {
            if (CustomKey.Length == 0) (CustomKey, keyIsGenerated) = (client.Key, true);
            if (CustomPeerId.Length == 0) (CustomPeerId, peerIdIsGenerated) = (PeerIdentityText.Format(client.PeerID), true);
        });
        client.Key = CustomKey;
        PeerIdentityText.TryParse(CustomPeerId, out string peerId);
        client.PeerID = peerId;
        ProxyConfig proxy = BuildProxy();
        int port = CustomPort.Length > 0 ? CustomPort.ParseIntOr(0) : ListeningPortBook.Resolve(client, ListeningPortBook.Route(proxy));
        RefreshIdentityPlaceholders();

        // A Finished (%) still showing the stopped progress resumes the exact bytes; an edited one starts from the edit.
        double finished = Math.Clamp(FinishedText.ParseDoubleOr(0), 0, 100);
        long? initialHave = resumeHave >= 0 && FinishedText == finishedFromProgress ? Math.Min(resumeHave, TotalLength) : null;
        if (initialHave is null)
        {
            FinishedText = finished.ToString(CultureInfo.InvariantCulture);
            resumeHave = -1;
        }

        Torrent torrent = loadedTorrent!;
        return new()
        {
            Client = client,
            Proxy = proxy,
            Tracker = Tracker,
            InfoHash = torrent.InfoHash,
            PeerInfoHashes = torrent.PeerInfoHashes,
            TotalLength = torrent.TotalLength,
            PieceCount = torrent.PieceCount,
            IsPrivate = torrent.IsPrivate,
            IsHybrid = torrent.IsHybrid,
            Metadata = torrent.InfoBytes,
            FinishedPercent = finished,
            InitialHave = initialHave,
            Interval = IntervalText.ParseIntOr(DefaultIntervalSeconds),
            Port = port.ToString(CultureInfo.InvariantCulture),
            Key = client.Key,
            KeyIsGenerated = keyIsGenerated,
            PeerID = peerId,
            NumWant = CustomPeers.ParseIntOr(client.DefNumWant).ToString(CultureInfo.InvariantCulture),
            Realistic = RealisticMode,
            ResumeUploaded = resumeUploaded,
            ResumeDownloaded = resumeDownloaded,
        };
    }

    /// <summary>A real client has one port for all its torrents, and does not share it with another client.</summary>
    private void LogSharedPort(SessionConfig config)
    {
        string route = ListeningPortBook.Route(config.Proxy), name = config.Client.Name;
        int port = config.Port.ParseIntOr(0);
        if (CustomPort.Length > 0)
        {
            if (ListeningPortBook.Peek(name, route) is int shared && shared != port) AppendLog(Strings.PortDiffersFromClient(config.Port, shared));
        }
        else if (ListeningPortBook.SharingProfiles(name, route, port) is { Count: > 0 } others)
            AppendLog(Strings.PortSharedWithClient(config.Port, string.Join(", ", others)));
    }

    private ProxyConfig BuildProxy() => new()
    {
        Kind = SelectedProxyKind,
        Host = ProxyHost,
        Port = ProxyPort.ParseIntOr(0),
        User = ProxyUser,
        Password = ProxyPass,
    };

    private static void ShowLocalPeersUnavailable() => NotificationHub.Show(Strings.LocalPeersUnavailableTitle, Strings.LocalPeersUnavailable);

    partial void OnUseTcpListenerChanged(bool value)
    {
        if (!IsRunning) return;
        engine.RefreshListener();
        if (value && SelectedProxyKind == ProxyKind.None && OperatingSystem.IsAndroidVersionAtLeast(37)) _ = PrepareListenerAccessAsync();
    }

    private async Task PrepareListenerAccessAsync()
    {
        RatioEngine source = engine;
        bool Current() => !released && IsRunning && ReferenceEquals(engine, source);
        try
        {
            SessionNetworkDecision decision = await SessionNetworkAccess.PrepareAsync("127.0.0.1", true, CancellationToken.None);
            if (Current() && UseTcpListener && decision == SessionNetworkDecision.DeniedListener) ShowLocalPeersUnavailable();
        }
        catch (Exception exception)
        {
            if (Current()) NotificationHub.Show(Strings.LocalNetworkTitle, exception.Message, error: true);
        }
    }

    // ══════════════════════ Manual update ══════════════════════

    [RelayCommand(CanExecute = nameof(CanManualUpdate))]
    private void ManualUpdate() => ManualUpdatePending = true;

    [RelayCommand]
    private void CancelManualUpdate() => ManualUpdatePending = false;

    [RelayCommand(CanExecute = nameof(CanManualUpdate))]
    private async Task ConfirmManualUpdate()
    {
        if (!ManualUpdatePending || !CanManualUpdate) return;
        ManualUpdatePending = false;
        ManualUpdateSending = true;
        RatioEngine source = engine;
        try
        {
            // A failed announce already tells its reason.
            if (!await source.ManualUpdateAsync() && IsRunning && ReferenceEquals(engine, source) && source.GetStats().AlertLevel != AlertLevel.Error)
                AppendLog(Strings.ManualUpdateRefused);
        }
        finally { ManualUpdateSending = false; }
    }

    // ══════════════════════ Stop ══════════════════════

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private Task Stop() => StopIfRunningAsync();

    internal async Task StopIfRunningAsync()
    {
        startPreparation?.Cancel();
        if (IsTransitioning || !IsRunning) { await pendingStop; return; }
        IsTransitioning = true;
        try
        {
            pendingStop = engine.StopAsync();
            CaptureFinalStats();
            IsRunning = false;
            ShowStatus(() => Strings.StatusStopped);
            ShowTimer(() => Strings.TimerStopped);
            ClearTransientAlert();
            await FinishStopAsync();
        }
        finally { IsTransitioning = false; }
    }

    /// <summary>The engine stopped, by itself or as <see cref="StopIfRunningAsync"/> asked it to.</summary>
    private async Task OnEngineStoppedAsync(StopNotice notice)
    {
        bool wasStopping = IsTransitioning;
        IsTransitioning = true;
        CaptureFinalStats();
        IsRunning = false;
        if (notice.IsManual) ShowStatus(() => Strings.StatusStopped);
        else StatusText = notice.Reason;
        ShowTimer(() => Strings.TimerStopped);
        ManualUpdateWait = 0;
        if (notice.IsError) SetAlert(AlertLevel.Error, notice.Reason);
        else ClearTransientAlert();
        if (wasStopping) return;
        try
        {
            pendingStop = engine.StopAsync();
            await FinishStopAsync();
        }
        finally { IsTransitioning = false; }
        if (!notice.IsManual) NotificationHub.Show(TabName, notice.Reason, notice.IsError);
    }

    /// <summary>Waits for the last announces: their outcome decides the final counters and alert.</summary>
    private async Task FinishStopAsync()
    {
        await pendingStop;
        CaptureFinalStats();
        if (engine.StopError.Length > 0) SetAlert(AlertLevel.Error, engine.StopError);
    }

    /// <summary>Stops the engine alone, for an exit during which the interface thread is blocked.</summary>
    internal Task StopEngineAsync()
    {
        startPreparation?.Cancel();
        return IsRunning || IsTransitioning ? engine.StopAsync() : Task.CompletedTask;
    }

    /// <summary>Takes over the final counters of an engine stopped by <see cref="StopEngineAsync"/>.</summary>
    internal void CaptureStoppedEngine()
    {
        if (IsRunning || IsTransitioning) CaptureFinalStats();
        IsRunning = false;
    }

    private void CaptureFinalStats()
    {
        EngineStats stats = engine.GetStats();
        if (keyIsGenerated && engine.CurrentKey.Length > 0) AssignIdentity(() => CustomKey = engine.CurrentKey);
        HasFinished = engine.FinishedSuccessfully;
        resumeUploaded = lastUploaded = stats.Uploaded;
        resumeDownloaded = lastDownloaded = stats.Downloaded;
        if (stats.TotalSize > 0 || TotalLength == 0) RememberProgress(stats.Have);
        UploadedText = Format.FileSize(stats.Uploaded);
        DownloadedText = Format.FileSize(stats.Downloaded);
        Ratio = stats.Ratio;
        ProgressPercent = stats.FinishedPercent;

        // A stopped session uploads nothing: the curve ends at zero instead of freezing its last rate.
        if (GraphValues is [.., not 0]) GraphValues = [.. GraphValues.AsSpan(1), 0];
        CountersRevision++;
    }

    // ══════════════════════ Reports of the engine, on the interface thread ══════════════════════

    private void ApplyStats(EngineStats stats)
    {
        // An update queued just before a stop must not write "Seeding…" over "Stopped".
        if (!IsRunning || !stats.IsActive) return;

        UploadedText = Format.FileSize(stats.Uploaded);
        DownloadedText = Format.FileSize(stats.Downloaded);
        Ratio = stats.Ratio;
        ProgressPercent = stats.FinishedPercent;
        if (stats.Seeders >= 0) SeedersCountText = stats.Seeders.ToString(CultureInfo.InvariantCulture);
        if (stats.Leechers >= 0) LeechersCountText = stats.Leechers.ToString(CultureInfo.InvariantCulture);
        TotalTimeText = Format.Time(stats.TotalRunSeconds);
        TimerText = Format.Time(stats.IntervalRemaining);
        NextUpdateCountdown = Format.Countdown(stats.IntervalRemaining);
        ManualUpdateWait = stats.ManualUpdateWait;
        SetAlert(stats.AlertLevel, stats.AlertMessage);
        IsPaused = stats.IsPaused;
        UploadPausedNoLeechers = stats.UploadPausedNoLeechers;
        IsAnnouncing = stats.IsAnnouncing;
        Func<string> status = IsPaused ? () => Strings.StatusPausedByYou : UploadPausedNoLeechers ? () => Strings.StatusPausedNoLeechers
            : IsAnnouncing ? () => Strings.StatusAnnouncing : stats.SeedMode ? () => Strings.StatusSeeding : () => Strings.StatusDownloading;
        if (statusSource != status) ShowStatus(status);

        lastUploaded = stats.Uploaded;
        lastDownloaded = stats.Downloaded;
        if (uploadHistory.Sample(stats.Uploaded, stats.SampleElapsedSeconds)) GraphValues = uploadHistory.Snapshot();
    }

    /// <summary>Replaces the tab's alert line; also used for problems the engine never sees.</summary>
    internal void SetAlert(AlertLevel level, string message)
    {
        AlertLevel = level;
        AlertMessage = message;
        duplicateWarningShown = false;
    }

    /// <summary>
    /// After a stop only an error stays: it tells why the tab stopped. "Tracker OK" or a paused upload described a
    /// session that is over.
    /// </summary>
    private void ClearTransientAlert()
    {
        if (AlertLevel != AlertLevel.Error) SetAlert(AlertLevel.None, string.Empty);
    }

    private void AppendLog(string line)
    {
        if (!EnableLog) return;
        string stamp = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        if (terminalBuffer.Enqueue($"[{stamp}] {line}\n")) Post(() => DispatcherTimer.RunOnce(ShowLog, LogDelay));
    }

    private void ShowLog()
    {
        if (!released) LogText = terminalBuffer.Drain(LogText);
    }

    [RelayCommand]
    private void ClearLog()
    {
        terminalBuffer.Clear();
        LogText = string.Empty;
        EngineStats snapshot = engine.GetStats();
        uploadHistory.Reset(snapshot.IsActive ? snapshot.Uploaded : Math.Max(lastUploaded, resumeUploaded), snapshot.SampleElapsedSeconds);
        GraphValues = uploadHistory.Snapshot();
    }

#if DEBUG
    /// <summary>Visual review only: a few representative log lines in the current language.</summary>
    internal void AppendSampleLog()
    {
        string[] lines =
        [
            Strings.LogEmulationInfo, Strings.LogEmulationName(ClientCatalog.DefaultProfileName), Strings.LogConnecting("tracker.example", 443),
            Strings.LogUpdatingInterval(1800), Strings.TrackerWarning("example"), Strings.PeerHandshakeAnsweredEncrypted("203.0.113.7:51413"),
        ];
        LogText = string.Join('\n', lines.Select(line => "[12:00:00] " + line));
        ShowStatus(() => Strings.StatusSeeding);
        SetAlert(AlertLevel.Ok, Strings.AlertTrackerOk);
    }
#endif

    private static void Post(Action action) => Dispatcher.UIThread.Post(action);
}
