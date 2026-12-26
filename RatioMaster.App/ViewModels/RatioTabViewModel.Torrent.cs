namespace RatioMaster.ViewModels;

using System.Globalization;
using RatioMaster.BitTorrent;
using RatioMaster.Engine;
using RatioMaster.Localization;
using RatioMaster.Services;

/// <summary>The torrent of a tab, and the progress its sessions made.</summary>
public sealed partial class RatioTabViewModel
{
    private Torrent? loadedTorrent;

    // The private copy of the loaded .torrent, or its original path when no copy could be written. Saved with the session.
    private string? torrentSourcePath;

    // The torrent the counters below belong to; it outlives the torrent itself when the file is missing at startup.
    private string counterInfoHash = string.Empty;
    private long resumeUploaded;
    private long resumeDownloaded;

    // Exact bytes present when the last session stopped, and the Finished (%) text written from it. While the
    // field still shows that text, Start resumes from the exact bytes; an edited percentage starts from the edit.
    private long resumeHave = -1;
    private string finishedFromProgress = string.Empty;

    // The Finished (%) the user typed, restored when another torrent replaces one whose progress overwrote it.
    private string finishedChoice = "100";
    private bool assigningProgress;
    private bool showingTorrentPath;
    private bool duplicateWarningShown;

    // Counters of a session written before format 3 whose torrent was missing: migrated once it is loaded.
    private bool legacyCountersPending;
    private string trackerIdentity = string.Empty;

    internal bool HasTorrent => loadedTorrent is not null;

    internal string? LastDirectory { get; private set; }

    /// <summary>The hash this tab announces and the tracker it announces to: the same for two tabs only by mistake.</summary>
    internal string AnnounceIdentity => loadedTorrent is null ? string.Empty : IdentityOf(loadedTorrent, trackerIdentity);

    private long TotalLength => loadedTorrent?.TotalLength ?? 0;

    internal static string IdentityOf(Torrent torrent) => IdentityOf(torrent, TrackerUrl.Normalize(torrent.Announce));

    private static string IdentityOf(Torrent torrent, string tracker) => torrent.InfoHashText + " " + tracker;

    internal static bool IsSmallTorrent(long bytes) => bytes is >= 0 and < 8L * 1024 * 1024 * 1024;

    /// <summary>A file the user picked or dropped: loaded whatever its extension (a typed path needs ".torrent").</summary>
    internal void SetTorrentPath(string path)
    {
        if (!InputsEnabled) return;
        ShowTorrentPath(path);
        LoadTorrentFile(path);
        TorrentCache.Prune();
    }

    /// <summary>Android entry point: the picker returned content under a display name, with no path to open again.</summary>
    internal void SetTorrentContent(byte[] data, string fileName)
    {
        if (!InputsEnabled) return;
        ShowTorrentPath(fileName);
        SetTorrentSource(TorrentCache.Store(data));
        LoadTorrent(() => Torrent.Parse(data));
        TorrentCache.Prune();
    }

    /// <summary>Opens a torrent already read with others: no second read, and one pruning for all of them.</summary>
    internal void OpenTorrent(ReadTorrent read)
    {
        if (!InputsEnabled || read.Torrent is not { } torrent) return;
        ShowTorrentPath(read.Source.Path ?? read.Source.Name);
        SetTorrentSource(read.Copy ?? read.Source.Path);
        LoadTorrent(() => torrent);
    }

    /// <summary>Loads a file and keeps a private copy of it, which the tab uses from the next launch on.</summary>
    private void LoadTorrentFile(string path)
    {
        string? copy = null;
        LoadTorrent(() =>
        {
            byte[] data = Torrent.ReadFile(path);
            Torrent torrent = Torrent.Parse(data);
            copy = TorrentCache.Store(data);
            return torrent;
        });
        SetTorrentSource(copy ?? path);
    }

    internal void LoadTorrent(Func<Torrent> open)
    {
        try
        {
            Torrent torrent = open();
            string identity = Convert.ToHexString(torrent.InfoHash);
            if (!string.Equals(counterInfoHash, identity, StringComparison.OrdinalIgnoreCase)) ResetCounters();
            counterInfoHash = identity;
            HasFinished = false;
            loadedTorrent = torrent;
            if (legacyCountersPending && TotalLength > 0)
            {
                MigrateLegacyCounters();
                ShowRestoredCounters();
            }
            Tracker = torrent.Announce;
            HashHex = Convert.ToHexString(torrent.IsHybrid ? torrent.InfoHash : torrent.FullInfoHash);
            TorrentSize = Format.FileSize(TotalLength);
            SmallTorrentWarning = IsSmallTorrent(TotalLength);
            ShowStatus(() => Strings.StatusLoaded(torrent.Name));
            SetAlert(AlertLevel.None, string.Empty);
            RefreshDuplicateAlert();

            // Torrent defined → move the pulse hint onto the Stop-value box.
            if (pulseStage == PulseStage.TorrentFile) SetPulseStage(PulseStage.StopValue);
        }
        catch (Exception error)
        {
            // Nothing of the previous torrent stays on screen under the name of a file that could not be loaded.
            ClearTorrent();
            string reason = error.Message;
            ShowStatus(() => Strings.TorrentLoadFailed(reason));
            AppendLog(Strings.TorrentLoadFailed(reason));
            SetAlert(AlertLevel.Error, Strings.TorrentLoadFailed(reason));
        }
    }

    private void ClearTorrent()
    {
        HasFinished = false;
        loadedTorrent = null;
        counterInfoHash = string.Empty;
        ResetCounters();
        Tracker = string.Empty;
        HashHex = string.Empty;
        TorrentSize = string.Empty;
        SmallTorrentWarning = false;
    }

    /// <summary>Shows a path or a name without the reaction to a path typed by the user.</summary>
    private void ShowTorrentPath(string text)
    {
        try { if (Path.IsPathFullyQualified(text)) LastDirectory = Path.GetDirectoryName(text); }
        catch (Exception error) when (error is ArgumentException or PathTooLongException) { }
        showingTorrentPath = true;
        TorrentFilePath = text;
        showingTorrentPath = false;
        HasFinished = false;
    }

    partial void OnTorrentFilePathChanged(string value)
    {
        if (showingTorrentPath) return;
        HasFinished = false;
        if (value?.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) == true && File.Exists(value))
        {
            LoadTorrentFile(value);
            return;
        }

        if (string.IsNullOrWhiteSpace(value)) SetPulseStage(PulseStage.TorrentFile);
        SetTorrentSource(null);
        ClearTorrent();
        ShowStatus(() => Strings.StatusSelectTorrent);
        SetAlert(AlertLevel.None, string.Empty);
    }

    private void SetTorrentSource(string? path)
    {
        TorrentCache.Exchange(torrentSourcePath, path);
        torrentSourcePath = path;
    }

    partial void OnTrackerChanged(string value) => trackerIdentity = TrackerUrl.Normalize(value);

    /// <summary>Warns that another open tab announces the same torrent to the same tracker.</summary>
    private void RefreshDuplicateAlert()
    {
        if (loadedTorrent is null) return;
        if (FindTwin?.Invoke(this, false) is { } twin)
        {
            SetAlert(AlertLevel.Warning, Strings.DuplicateOpen(twin.TabName));
            duplicateWarningShown = true;
        }
    }

    /// <summary>Called when a tab was closed or changed: the warning ends with its cause.</summary>
    internal void WithdrawDuplicateAlert()
    {
        if (duplicateWarningShown && FindTwin?.Invoke(this, false) is null) SetAlert(AlertLevel.None, string.Empty);
    }

    // ══════════════════════ Progress ══════════════════════

    private void ResetCounters()
    {
        // Another torrent starts from the percentage the user chose, not from the progress of the previous one.
        if (finishedFromProgress.Length > 0 && FinishedText == finishedFromProgress) AssignFinished(finishedChoice);
        resumeUploaded = resumeDownloaded = lastUploaded = lastDownloaded = 0;
        resumeHave = -1;
        finishedFromProgress = string.Empty;
        legacyCountersPending = false;
        UploadedText = DownloadedText = Format.FileSize(0);
        Ratio = 0;
        ProgressPercent = -1;
        SeedersCountText = "-";
        LeechersCountText = "-";
        TotalTimeText = "00:00";
        ShowTimer(() => Strings.TimerIdle);
        NextUpdateCountdown = Format.Countdown(0);
        uploadHistory.Reset(0);
        GraphValues = uploadHistory.Snapshot();
    }

    /// <summary>Finished (%) follows the progress a session reached, so the next start resumes it.</summary>
    private void RememberProgress(long have)
    {
        resumeHave = Math.Clamp(have, 0, TotalLength);
        finishedFromProgress = ProgressFinished(resumeHave);
        AssignFinished(finishedFromProgress);
    }

    /// <summary>The percentage written for some bytes present, rounded down so it never claims a missing byte.</summary>
    private string ProgressFinished(long have)
    {
        double percent = TotalLength == 0 ? 100 : Math.Floor(Math.Clamp(have, 0, TotalLength) * 10000.0 / TotalLength) / 100;
        return percent.ToString("0.##", CultureInfo.InvariantCulture);
    }

    /// <summary>Writes Finished (%) without recording it as the user's choice.</summary>
    private void AssignFinished(string text)
    {
        assigningProgress = true;
        FinishedText = text;
        assigningProgress = false;
    }

    partial void OnFinishedTextChanged(string value)
    {
        if (!assigningProgress) finishedChoice = value;
    }

    private void ShowRestoredCounters()
    {
        UploadedText = Format.FileSize(lastUploaded);
        DownloadedText = Format.FileSize(lastDownloaded);
        long denominator = Math.Max(lastDownloaded, resumeHave);
        Ratio = denominator > 0 ? lastUploaded / (double)denominator : 0;
        ProgressPercent = resumeHave >= 0 && TotalLength > 0 ? resumeHave * 100.0 / TotalLength : -1;
    }
}
