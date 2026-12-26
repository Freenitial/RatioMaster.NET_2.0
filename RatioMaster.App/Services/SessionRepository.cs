namespace RatioMaster.Services;

using System.Globalization;
using System.Text;
using System.Text.Json;
using RatioMaster.Localization;

/// <summary>Serializes snapshots in request order and isolates fallback paths to their installation.</summary>
internal sealed class SessionRepository(string primaryPath, string? fallbackPath = null, string? legacyPath = null, string? migrationPath = null)
{
    internal const int MaxFileBytes = 16 * 1024 * 1024;
    internal const int MaxTabs = 512;
    private const string DamagedSuffix = ".damaged-";
    private const int MaxDamagedCopies = 5;

    /// <summary>Antivirus and backup programs hold a file for a moment only: worth waiting before giving up on it.</summary>
    private const int AccessAttempts = 5;
    private static readonly TimeSpan AccessDelay = TimeSpan.FromMilliseconds(100);
    private readonly object sync = new();
    private long requestedRevision;

    // Files that could not be read back: moved aside, never overwritten, by the next save.
    private readonly HashSet<string> damagedPaths = new(StringComparer.Ordinal);
    internal string PrimaryPath { get; } = primaryPath;
    internal SessionLoadWarning LoadWarning { get; private set; }
    private IEnumerable<string> Paths => new[] { PrimaryPath, fallbackPath }.OfType<string>().Distinct();

    internal void Save(SessionData data)
    {
        string json = Encode(data);
        long revision = Interlocked.Increment(ref requestedRevision);
        Write(json, revision);
    }

    internal Task SaveAsync(SessionData data)
    {
        string json = Encode(data);
        long revision = Interlocked.Increment(ref requestedRevision);
        return Task.Run(() => Write(json, revision));
    }

    private static string Encode(SessionData data)
    {
        if (data.Tabs is null || data.Tabs.Count > MaxTabs) throw new IOException(Strings.SessionTooManyTabs(MaxTabs));
        string json = JsonSerializer.Serialize(data, AppJsonContext.Default.SessionData);
        if (Encoding.UTF8.GetByteCount(json) > MaxFileBytes) throw new IOException(Strings.SessionTooLarge);
        return json;
    }

    private void Write(string json, long revision)
    {
        lock (sync)
        {
            if (revision != Volatile.Read(ref requestedRevision)) return;
            Exception? failure = null;
            foreach (string path in Paths)
            {
                string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using (FileStream file = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        byte[] bytes = Encoding.UTF8.GetBytes(json);
                        file.Write(bytes);
                        file.Flush(flushToDisk: true);
                    }
                    SetAside(path);
                    SetAside(path + ".bak");
                    WithRetries(() =>
                    {
                        // Rights or attributes that cannot be carried over do not matter: the content does.
                        if (File.Exists(path)) File.Replace(temporary, path, path + ".bak", ignoreMetadataErrors: true);
                        else File.Move(temporary, path);
                        return true;
                    });
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failure = ex; }
                finally
                {
                    try { File.Delete(temporary); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            throw new IOException(Strings.SessionSaveFailed, failure);
        }
    }

    /// <summary>Keeps a file that could not be read beside the new one: it may hold the only copy of the session.</summary>
    private void SetAside(string path)
    {
        if (!damagedPaths.Contains(path)) return;
        if (File.Exists(path))
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            string copy = path + DamagedSuffix + stamp;
            for (int suffix = 2; File.Exists(copy); suffix++) copy = path + DamagedSuffix + stamp + "-" + suffix.ToString(CultureInfo.InvariantCulture);
            WithRetries(() => { File.Move(path, copy); return true; });
            string[] copies = Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + DamagedSuffix + "*");
            foreach (string old in copies.Order(StringComparer.Ordinal).SkipLast(MaxDamagedCopies))
            {
                try { File.Delete(old); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
        damagedPaths.Remove(path);
    }

    private static T WithRetries<T>(Func<T> access)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { return access(); }
            catch (IOException error) when (attempt < AccessAttempts && error is not (FileNotFoundException or DirectoryNotFoundException or PathTooLongException))
            {
                Thread.Sleep(AccessDelay);
            }
        }
    }

    internal SessionData? Load()
    {
        lock (sync)
        {
            LoadWarning = SessionLoadWarning.None;
            string[] candidates = Paths.Append(migrationPath).OfType<string>().Distinct()
                .SelectMany(path => new[] { path, path + ".bak" })
                .OrderByDescending(LastWrite).ToArray();
            bool unreadable = false;
            foreach (string path in candidates)
            {
                try
                {
                    if (!File.Exists(path)) continue;
                    using FileStream stream = WithRetries(() =>
                        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                    if (stream.Length > MaxFileBytes) throw new JsonException("Session file exceeds the 16 MiB limit.");
                    using StreamReader reader = new(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                    SessionData data = Decode(reader.ReadToEnd());
                    damagedPaths.Remove(path);
                    if (unreadable || path.EndsWith(".bak", StringComparison.Ordinal))
                        LoadWarning = SessionLoadWarning.RestoredBackup;
                    return data;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    damagedPaths.Add(path);
                    unreadable = true;
                }
            }
            if (unreadable) LoadWarning = SessionLoadWarning.Unreadable;
            else if (legacyPath is not null && File.Exists(legacyPath))
                LoadWarning = SessionLoadWarning.SharedTemporary;
            return null;
        }
    }

    internal static SessionData Decode(string json)
    {
        if (Encoding.UTF8.GetByteCount(json) > MaxFileBytes) throw new JsonException("Session file is too large.");
        using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException("Expected a session object.");
        if (!root.TryGetProperty(nameof(SessionData.Tabs), out JsonElement tabs) || tabs.ValueKind != JsonValueKind.Array)
            throw new JsonException("Expected a session tab array.");
        if (tabs.GetArrayLength() > MaxTabs) throw new JsonException("Invalid session tab list.");
        SessionData data = root.Deserialize(AppJsonContext.Default.SessionData) ?? throw new JsonException("The session is empty.");

        // Versions before 2.1 wrote no format number: they are format 1, not the current format the property defaults to.
        if (!root.TryGetProperty(nameof(SessionData.FormatVersion), out _)) data.FormatVersion = 1;
        if (data.FormatVersion is < 1 or > SessionData.CurrentFormatVersion) throw new JsonException("This session format is not supported.");
        data.LoadedFormatVersion = data.FormatVersion;
        data.FormatVersion = SessionData.CurrentFormatVersion;
        data.Language ??= string.Empty;
        data.ClientPorts ??= [];
        foreach ((TabState tab, JsonElement saved) in data.Tabs.Zip(tabs.EnumerateArray()))
        {
            if (tab is null) throw new JsonException("A session tab is empty.");
            Normalize(tab);

            // The names of the two random speed options before 2.1.
            tab.RandomUpload = RenamedFlag(saved, nameof(TabState.RandomUpload), "RandUp") ?? tab.RandomUpload;
            tab.RandomDownload = RenamedFlag(saved, nameof(TabState.RandomDownload), "RandDown") ?? tab.RandomDownload;
        }
        return data;
    }

    /// <summary>The value saved under an earlier name, when the current name is absent.</summary>
    private static bool? RenamedFlag(JsonElement tab, string name, string earlierName) =>
        !tab.TryGetProperty(name, out _) && tab.TryGetProperty(earlierName, out JsonElement value)
            && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;

    private static void Normalize(TabState tab)
    {
        tab.TabName ??= "RM";
        tab.TorrentFilePath ??= string.Empty;
        tab.TorrentSourcePath ??= string.Empty;
        tab.LastDirectory ??= string.Empty;
        tab.TorrentHash ??= string.Empty;
        tab.Tracker ??= string.Empty;
        tab.UploadSpeed ??= "100";
        tab.DownloadSpeed ??= "0";
        tab.Interval ??= "1800";
        tab.Finished ??= "100";
        tab.StopWhen ??= "Never";
        tab.ProgressFinished ??= string.Empty;
        tab.FinishedChoice ??= string.Empty;
        tab.StopValue ??= string.Empty;
        tab.Family ??= "qBittorrent";
        tab.Version ??= "5.1.0";
        tab.CustomKey ??= string.Empty;
        tab.CustomPeerId ??= string.Empty;
        tab.CustomPort ??= string.Empty;
        tab.CustomPeers ??= string.Empty;
        tab.ProxyType ??= "None";
        tab.ProxyHost ??= string.Empty;
        tab.ProxyUser ??= string.Empty;
        tab.ProxyPass ??= string.Empty;
        tab.ProxyPort ??= string.Empty;
        tab.Uploaded = Math.Max(0, tab.Uploaded);
        tab.Downloaded = Math.Max(0, tab.Downloaded);
    }

    private static DateTime LastWrite(string path)
    {
        try { return File.GetLastWriteTimeUtc(path); }
        catch (IOException) { return DateTime.MinValue; }
        catch (UnauthorizedAccessException) { return DateTime.MinValue; }
    }
}

/// <summary>Problems found while restoring the session, rendered in the interface language once it is known.</summary>
internal enum SessionLoadWarning
{
    None,
    RestoredBackup,
    Unreadable,
    SharedTemporary,
}
