namespace RatioMaster.ViewModels;

using RatioMaster.BitTorrent;
using RatioMaster.Engine;
using RatioMaster.Localization;
using RatioMaster.Models;
using RatioMaster.Services;

/// <summary>Saves a tab with the session, and restores it.</summary>
public sealed partial class RatioTabViewModel
{
    internal TabState CaptureState()
    {
        EngineStats? current = engine.IsRunning || IsTransitioning ? engine.GetStats() : null;

        // While running, the bytes present move on: save them with the matching percentage, so a session that is
        // killed (Android may end a paused app) resumes where it was instead of from its starting point.
        string finished = FinishedText, progressFinished = finishedFromProgress;
        if (current is not null && TotalLength > 0) finished = progressFinished = ProgressFinished(current.Have);
        return new()
        {
            TabName = TabName,
            TorrentFilePath = TorrentFilePath,
            TorrentSourcePath = torrentSourcePath ?? string.Empty,
            LastDirectory = LastDirectory ?? string.Empty,
            TorrentHash = counterInfoHash,
            Tracker = Tracker,
            UploadSpeed = UploadSpeed,
            RandomUpload = RandomUpload,
            DownloadSpeed = DownloadSpeed,
            RandomDownload = RandomDownload,
            Interval = IntervalText,
            Finished = finished,
            FinishedChoice = finishedChoice,
            StopWhen = SessionSettings.FormatStopCondition(SelectedStopWhen),
            StopValue = StopValue,
            Family = SelectedFamily,
            Version = SelectedVersion,
            CustomKey = keyIsGenerated && (IsRunning || IsTransitioning) && engine.CurrentKey.Length > 0 ? engine.CurrentKey : CustomKey,
            KeyIsGenerated = keyIsGenerated,
            PeerIdIsGenerated = peerIdIsGenerated,
            CustomPeerId = CustomPeerId,
            CustomPort = CustomPort,
            CustomPeers = CustomPeers,
            RealisticMode = RealisticMode,
            UseTcpListener = UseTcpListener,
            RequestScrape = RequestScrape,
            ProxyType = SessionSettings.FormatProxy(SelectedProxyKind),
            ProxyHost = ProxyHost,
            ProxyUser = ProxyUser,
            ProxyPass = ProxyPass,
            ProxyPort = ProxyPort,
            EnableLog = EnableLog,
            FinishedSuccessfully = HasFinished,

            // Active engines provide current counters; inactive tabs retain their saved resume totals.
            Uploaded = current?.Uploaded ?? Math.Max(lastUploaded, resumeUploaded),
            Downloaded = current?.Downloaded ?? Math.Max(lastDownloaded, resumeDownloaded),
            Have = current?.Have ?? resumeHave,
            ProgressFinished = progressFinished,
            LegacyCounters = legacyCountersPending,
        };
    }

    /// <summary>Restores a saved tab. <paramref name="formatVersion"/> is the version the session was written with.</summary>
    internal void ApplyState(TabState saved, int formatVersion = SessionData.CurrentFormatVersion)
    {
        TabName = saved.TabName;
        LastDirectory = saved.LastDirectory;
        string? identityWarning = RestoreClient(saved);
        UploadSpeed = saved.UploadSpeed;
        RandomUpload = saved.RandomUpload;
        DownloadSpeed = saved.DownloadSpeed;
        RandomDownload = saved.RandomDownload;
        IntervalText = saved.Interval;
        FinishedText = saved.Finished;
        finishedChoice = saved.FinishedChoice.Length > 0 ? saved.FinishedChoice : saved.Finished;
        SelectedStopWhen = SessionSettings.ParseStopCondition(saved.StopWhen);
        StopValue = saved.StopValue; // after the rule, whose change writes a default value
        RealisticMode = saved.RealisticMode;
        UseTcpListener = saved.UseTcpListener;
        RequestScrape = saved.RequestScrape;
        EnableLog = saved.EnableLog;
        RestorePort(saved, formatVersion);
        RestoreTorrent(saved);
        RestoreCounters(saved, formatVersion);
        if (identityWarning is not null) SetAlert(AlertLevel.Warning, identityWarning);
        else RefreshDuplicateAlert();
    }

    /// <summary>
    /// The saved client with its proxy, key and peer ID. A client that no longer exists gives way to its successor,
    /// with a new identity when the old one was generated; the text returned then tells the user.
    /// </summary>
    private string? RestoreClient(TabState saved)
    {
        SelectedProxyKind = SessionSettings.ParseProxy(saved.ProxyType);
        ProxyHost = saved.ProxyHost;
        ProxyUser = saved.ProxyUser;
        ProxyPass = saved.ProxyPass;
        ProxyPort = saved.ProxyPort;

        (string family, string version, ProfileResolution resolution) = ClientCatalog.Resolve(saved.Family, saved.Version);
        suppressVersionReload = true;
        SelectedFamily = family;
        LoadVersions(family);
        SelectedVersion = version;
        suppressVersionReload = false;

        // An identity saved without its origin, by an old version, counts as typed by the user.
        keyIsGenerated = saved.KeyIsGenerated == true;
        peerIdIsGenerated = saved.PeerIdIsGenerated == true;
        ClientProfile client = ClientCatalog.Create(family, version);

        // A generated peer ID can also come from an earlier build of this profile (other build number or checksum rule).
        bool outdated = resolution != ProfileResolution.Exact || (peerIdIsGenerated
            && PeerIdentityText.TryParse(saved.CustomPeerId, out string peerId) && client.DescribeIdentityMismatch(peerId) is not null);
        AssignIdentity(() =>
        {
            CustomKey = outdated && keyIsGenerated ? client.Key : saved.CustomKey;
            CustomPeerId = outdated && peerIdIsGenerated ? PeerIdentityText.Format(client.PeerID) : saved.CustomPeerId;
        });
        return resolution switch
        {
            ProfileResolution.SameFamily => Strings.ProfileRetired(saved.Family + " " + saved.Version, client.Name),
            ProfileResolution.Default => Strings.ProfileMissing,
            _ when saved is { PeerIdIsGenerated: null, Family: "uTorrent" } && (saved.CustomPeerId.StartsWith("-UT3600-", StringComparison.Ordinal)
                || saved.CustomPeerId.StartsWith("-UT3550-", StringComparison.Ordinal)) => Strings.PeerIdOldFormat,
            _ => null,
        };
    }

    private void RestorePort(TabState saved, int formatVersion)
    {
        ClientProfileDefinition client = ClientCatalog.Definition(SelectedFamily, SelectedVersion);
        string route = ListeningPortBook.Route(BuildProxy());

        // The real client keeps its port across an upgrade: the successor inherits the retired version's port.
        if (client.Family == saved.Family && client.Version != saved.Version && ListeningPortBook.Peek(saved.Family + " " + saved.Version, route) is int kept)
            ListeningPortBook.Adopt(client, route, kept);
        CustomPort = saved.CustomPort;
        CustomPeers = saved.CustomPeers;
        if (formatVersion < 3)
        {
            // These sessions filled Port and Peers automatically on every start: those values were not choices.
            if (saved.CustomPort.ParseIntOr(0) is int port and > 0) ListeningPortBook.Adopt(client, route, port);
            CustomPort = string.Empty;
            if (saved.CustomPeers.ParseIntOr(-1) == client.NumWant) CustomPeers = string.Empty;
        }
        RefreshIdentityPlaceholders();
    }

    /// <summary>
    /// The private copy comes first: it is the torrent this tab used, and the original may be gone, or on a drive that
    /// answers slowly. Sessions before 2.4 saved the original path as the source: it is read, and copied, below.
    /// </summary>
    private void RestoreTorrent(TabState saved)
    {
        if (saved.TorrentSourcePath.Length > 0 && saved.TorrentSourcePath != saved.TorrentFilePath && File.Exists(saved.TorrentSourcePath))
        {
            showingTorrentPath = true;
            TorrentFilePath = saved.TorrentFilePath;
            showingTorrentPath = false;
            LoadTorrent(() => Torrent.Parse(Torrent.ReadFile(saved.TorrentSourcePath)));
            if (loadedTorrent is not null)
            {
                SetTorrentSource(saved.TorrentSourcePath);
                return;
            }
            TorrentFilePath = string.Empty;
        }
        if (!string.IsNullOrWhiteSpace(saved.TorrentFilePath)) TorrentFilePath = saved.TorrentFilePath; // its change loads the file
    }

    /// <summary>The counters, unless the file now holds another torrent than the one they belong to.</summary>
    private void RestoreCounters(TabState saved, int formatVersion)
    {
        string identity = loadedTorrent is { } torrent ? Convert.ToHexString(torrent.InfoHash) : saved.TorrentHash;
        bool matches = saved.TorrentHash.Length == 0 || string.Equals(identity, saved.TorrentHash, StringComparison.OrdinalIgnoreCase);
        if (!matches || identity.Length == 0) ResetCounters();
        else
        {
            counterInfoHash = identity;
            resumeUploaded = lastUploaded = Math.Max(0, saved.Uploaded);
            resumeDownloaded = lastDownloaded = Math.Max(0, saved.Downloaded);
            if (formatVersion < 3 || saved.LegacyCounters)
            {
                // Without the torrent its size is unknown: keep the old counters until it can be loaded.
                if (TotalLength > 0) MigrateLegacyCounters();
                else legacyCountersPending = true;
            }
            else if (saved.Have >= 0 && TotalLength > 0 && saved.ProgressFinished == saved.Finished && saved.Finished.Length > 0)
            {
                resumeHave = Math.Min(saved.Have, TotalLength);
                finishedFromProgress = saved.ProgressFinished;
            }
            ShowRestoredCounters();
        }
        if (matches && !string.IsNullOrWhiteSpace(saved.Tracker)) Tracker = saved.Tracker;
        HasFinished = matches && loadedTorrent is not null && saved.FinishedSuccessfully;
    }

    /// <summary>Earlier versions saved the bytes present as "downloaded", including the data the torrent started with.</summary>
    private void MigrateLegacyCounters()
    {
        long present = Math.Clamp(lastDownloaded, 0, TotalLength);
        long initial = (long)(TotalLength * (decimal)Math.Clamp(FinishedText.ParseDoubleOr(0), 0, 100) / 100m);
        resumeDownloaded = lastDownloaded = Math.Max(0, present - initial);
        if (present > 0) RememberProgress(present);
        legacyCountersPending = false;
    }
}
