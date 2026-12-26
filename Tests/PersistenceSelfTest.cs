#if DEBUG
namespace RatioMaster;

using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using RatioMaster.Services;

internal static class PersistenceSelfTest
{
    internal static async Task<bool> RunAsync()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ratiomaster-storage-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        bool ok = true;
        void Check(bool condition, string name)
        {
            Console.WriteLine($"[{(condition ? "PASS" : "FAIL")}] {name}");
            ok &= condition;
        }
        try
        {
            using MemoryStream activation = new(new byte[] { 1 });
            using MemoryStream invalidActivation = new(new byte[] { 0 });
            using MemoryStream emptyActivation = new();
            Check(await SingleInstance.ReadRequestAsync(activation, CancellationToken.None) is { Count: 0 }
                && await SingleInstance.ReadRequestAsync(invalidActivation, CancellationToken.None) is null
                && await SingleInstance.ReadRequestAsync(emptyActivation, CancellationToken.None) is null,
                "instance activation accepts its signal byte and rejects empty or invalid payloads");
            string relative = Path.Combine("folder", "relative.torrent");
            using MemoryStream withFiles = new(SingleInstance.EncodeRequest(["--flag", relative]));
            Check(await SingleInstance.ReadRequestAsync(withFiles, CancellationToken.None) is [string sent] && sent == Path.GetFullPath(relative),
                "a launch hands over its files as absolute paths, without its options");
            List<string> received = [];
            SingleInstance.Deliver(["early.torrent"]);
            SingleInstance.Attach(files => received.AddRange(files));
            SingleInstance.Deliver(["later.torrent"]);
            Check(received.SequenceEqual(["early.torrent", "later.torrent"]),
                "a launch made while the window is being built is delivered once the window attaches");
            string pipeName = "ratiomaster-activation-test-" + Guid.NewGuid().ToString("N");
            using NamedPipeServerStream activationServer = new(pipeName, PipeDirection.In, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            using NamedPipeClientStream activationClient = new(".", pipeName, PipeDirection.Out,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            using CancellationTokenSource connectionDeadline = new(TimeSpan.FromSeconds(5));
            Task connection = activationServer.WaitForConnectionAsync(connectionDeadline.Token);
            await activationClient.ConnectAsync(connectionDeadline.Token);
            await connection;
            using CancellationTokenSource cancelledRead = new();
            Task<IReadOnlyList<string>?> idleRead = SingleInstance.ReadRequestAsync(activationServer, cancelledRead.Token);
            Check(!idleRead.IsCompleted, "an idle activation client waits asynchronously for its signal");
            cancelledRead.Cancel();
            bool cancelled = false;
            try { await idleRead.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled, "instance activation reads honor their deadline cancellation");
            await CheckActivationRecoveryAsync(Check);
            string imagePath = Path.Combine(directory, "RatioMaster.AppImage");
            File.WriteAllText(imagePath, "AppImage location fixture");
            string firstRoot = Directory.CreateDirectory(Path.Combine(directory, ".mount_first")).FullName;
            string secondRoot = Directory.CreateDirectory(Path.Combine(directory, ".mount_second")).FullName;
            string firstMount = Path.Combine(firstRoot, "usr", "bin");
            string secondMount = Path.Combine(secondRoot, "usr", "bin");
            Check(SessionStore.DesktopLocation(firstMount, imagePath, firstRoot) == directory
                && SessionStore.DesktopLocation(secondMount, imagePath, secondRoot) == directory,
                "AppImage storage follows the executable location across temporary mount changes");
            Check(SessionStore.DesktopLocation(firstMount, null, firstRoot) == firstMount
                && SessionStore.DesktopLocation(firstMount, Path.Combine(directory, "missing.AppImage"), firstRoot) == firstMount,
                "ordinary desktop storage ignores absent AppImage paths");
            Check(SessionStore.DesktopLocation(firstMount, imagePath, secondRoot) == firstMount
                && SessionStore.DesktopLocation(firstMount, imagePath, null) == firstMount
                && SessionStore.DesktopLocation(firstRoot + "_other", imagePath, firstRoot) == firstRoot + "_other",
                "a standalone executable ignores AppImage variables inherited from another application");
            byte[] torrentBytes = TorrentFormatSelfTest.V2FixtureBytes();
            string cacheDirectory = Path.Combine(directory, "torrent-cache");
            string usualLocation = TorrentCache.Location;
            TorrentCache.Location = cacheDirectory;
            string cached = TorrentCache.Store(torrentBytes)!;
            File.WriteAllBytes(cached, [1, 2, 3]);
            Check(TorrentCache.Store(torrentBytes) == cached
                && File.ReadAllBytes(cached).SequenceEqual(torrentBytes)
                && !Directory.EnumerateFiles(cacheDirectory, "*.tmp").Any(),
                "reselecting torrent content atomically repairs a truncated private cache copy");
            TorrentCache.Location = usualLocation;
            string path = Path.Combine(directory, "session.json");
            SessionRepository repository = new(path);
            SessionData Snapshot(long uploaded) => new()
            {
                Tabs = [new() { TorrentHash = new string('A', 40), Uploaded = uploaded, CustomKey = "ABCD", KeyIsGenerated = false },
                    new() { TorrentHash = new string('B', 40), Uploaded = 77, Tracker = "https://tracker.invalid/second" }],
            };
            repository.Save(Snapshot(1));
            repository.Save(Snapshot(2));
            Check(repository.Load() is { Tabs.Count: 2 } loaded && loaded.Tabs[0].Uploaded == 2
                && loaded.Tabs[1].Uploaded == 77 && loaded.Tabs[1].Tracker.EndsWith("/second"), "atomic snapshots preserve independent tabs and tracker overrides");
            File.WriteAllText(path, "{truncated");
            Check(repository.Load()?.Tabs[0].Uploaded == 1 && repository.LoadWarning != SessionLoadWarning.None,
                "corrupt latest snapshot restores backup and reports recovery");
            repository.Save(Snapshot(3));
            File.WriteAllText(path, "{damaged again");
            Check(repository.Load()?.Tabs[0].Uploaded == 1,
                "saving after recovery preserves the healthy backup instead of replacing it with corrupt data");
            File.WriteAllText(path + ".bak", "{damaged backup");
            File.WriteAllText(path, "{damaged once more");
            Check(repository.Load() is null && repository.LoadWarning == SessionLoadWarning.Unreadable, "an unreadable session is reported");
            repository.Save(Snapshot(4));
            repository.Save(Snapshot(5));
            string[] kept = Directory.GetFiles(directory, "session.json*.damaged-*").Select(File.ReadAllText).Order(StringComparer.Ordinal).ToArray();
            Check(kept.Contains("{damaged once more") && kept.Contains("{damaged backup") && repository.Load()?.Tabs[0].Uploaded == 5,
                "unreadable session files are set aside by the next save, never overwritten");
            for (int index = 0; index < 8; index++)
            {
                File.WriteAllText(path, "{damaged " + index);
                repository.Load();
                repository.Save(Snapshot(5));
            }
            Check(Directory.GetFiles(directory, "session.json.damaged-*").Length <= 5, "only the latest unreadable files are kept");
            using (FileStream scanner = new(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Task release = Task.Run(async () => { await Task.Delay(150); scanner.Dispose(); });
                repository.Save(Snapshot(6));
                await release;
            }
            using (FileStream scanner = new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Task release = Task.Run(async () => { await Task.Delay(150); scanner.Dispose(); });
                Check(repository.Load()?.Tabs[0].Uploaded == 6 && repository.LoadWarning == SessionLoadWarning.None, "a file held for a moment by another program is waited for");
                await release;
            }
            Task[] writes = Enumerable.Range(10, 30).Select(i => repository.SaveAsync(Snapshot(i))).ToArray();
            repository.Save(Snapshot(99));
            await Task.WhenAll(writes);
            Check(repository.Load()?.Tabs[0].Uploaded == 99, "older asynchronous saves cannot overwrite the final snapshot");
            string legacy = Path.Combine(directory, "shared.json");
            File.WriteAllText(legacy, JsonSerializer.Serialize(Snapshot(123), AppJsonContext.Default.SessionData));
            SessionRepository separate = new(Path.Combine(directory, "other", "session.json"), legacyPath: legacy);
            Check(separate.Load() is null && separate.LoadWarning == SessionLoadWarning.SharedTemporary && File.Exists(legacy),
                "unowned shared temporary session is preserved without cross-installation restore");
            string blockedPath = Path.Combine(directory, "blocked");
            File.WriteAllText(blockedPath, "not a directory");
            SessionRepository fallback = new(Path.Combine(blockedPath, "session.json"), Path.Combine(directory, "fallback", "session.json"));
            fallback.Save(Snapshot(45));
            Check(fallback.Load()?.Tabs[0].Uploaded == 45, "unwritable primary uses its dedicated fallback");
            SessionData old = SessionStore.Decode("{\"Tabs\":[{\"RandUp\":false,\"RandDown\":false,\"Uploaded\":12,\"CustomKey\":\"saved\"}]}");
            Check(!old.Tabs[0].RandomUpload && !old.Tabs[0].RandomDownload && old.Tabs[0].Uploaded == 12
                && old.Tabs[0].KeyIsGenerated is null, "legacy random flags and ambiguous custom provenance are preserved");
            Check(old.LoadedFormatVersion == 1 && SessionStore.Decode("{\"FormatVersion\":2,\"Tabs\":[]}").LoadedFormatVersion == 2,
                "a session written without a format number (2.0) is migrated as format 1, not taken for the current format");
            SessionData modern = SessionStore.Decode("{\"Tabs\":[{\"RandUp\":false,\"RandomUpload\":true,\"Family\":null,\"Downloaded\":-1}]}");
            Check(modern.Tabs[0].RandomUpload && modern.Tabs[0].Family == "qBittorrent" && modern.Tabs[0].Downloaded == 0,
                "modern fields win over legacy aliases and null/negative values normalize");
            SessionData oldStops = SessionStore.Decode("{\"Tabs\":[{\"StopWhen\":\"When uploaded >\"},{\"StopWhen\":\"When downloaded >\"}]}");
            Check(SessionSettings.ParseStopCondition(oldStops.Tabs[0].StopWhen) == RatioMaster.Engine.StopCondition.UploadAbove
                && SessionSettings.ParseStopCondition(oldStops.Tabs[1].StopWhen) == RatioMaster.Engine.StopCondition.DownloadAbove,
                "saved stop conditions keep their meaning across label revisions");
            foreach (string malformed in new[] { "null", "[]", "{\"Tabs\":null}", "{\"Tabs\":[null]}" })
            {
                bool rejected = false;
                try { SessionStore.Decode(malformed); } catch (JsonException) { rejected = true; }
                Check(rejected, "invalid session structure is rejected: " + malformed);
            }
            string raw = "-UT3600-" + Encoding.Latin1.GetString(new byte[] { 0, 1, 127, 128, 255, 4, 5, 6, 7, 8, 9, 10 });
            Check(PeerIdentityText.TryParse(PeerIdentityText.Format(raw), out string decoded) && decoded == raw,
                "binary peer identity round-trips through editable text");
            TerminalBuffer terminal = new();
            int dispatches = 0;
            for (int i = 0; i < 20000; i++) if (terminal.Enqueue($"line {i:D5} " + new string('x', 90) + "\n")) dispatches++;
            string log = terminal.Drain("");
            Check(dispatches == 1 && log.Length <= TerminalBuffer.Capacity && log.Contains("line 19999") && !log.Contains("line 00000"),
                "queued terminal traffic is bounded and schedules one UI batch");
            TransferRateHistory rates = new(4);
            rates.Reset(10000);
            Check(!rates.Sample(10500, 0.5) && rates.Sample(13000, 3) && rates.Snapshot()[^1] == 1000,
                "graph samples bytes per second over elapsed time without shifting on intermediate UI events");
            rates.Reset(0);
            int points = 0;
            for (int tick = 1; tick <= 40; tick++) if (rates.Sample(tick * 1000, tick + (tick % 2 == 0 ? -0.012 : 0.012))) points++;
            Check(points == 40, "a one-second timer that comes a few milliseconds early still gives one graph point per second: " + points);
            rates.Reset(13000, 3);
            Check(rates.Snapshot().All(value => value == 0) && rates.Sample(14000, 4) && rates.Snapshot()[^1] == 1000,
                "clearing graph history preserves its current counter baseline without a resume spike");
            Check(UpdateChecker.Parse(Encoding.UTF8.GetBytes("{\"tag_name\":\"v2.0.1\"}"), "2.1.0").ReleaseUri is null,
                "older release is never offered as an update");
            Check(UpdateChecker.Parse(Encoding.UTF8.GetBytes("{\"tag_name\":\"v2.1.0\"}"), "2.1.0.0").ReleaseUri is null,
                "equivalent version components compare equally");
            Check(UpdateChecker.Parse(Encoding.UTF8.GetBytes("{\"tag_name\":\"v2.1.1\",\"html_url\":\"https://example.invalid/file\"}"), "2.1.0").ReleaseUri?.AbsoluteUri == UpdateChecker.ReleasesUrl,
                "update links remain confined to the project releases");
        }
        catch (Exception ex) { Check(false, ex.ToString()); }
        finally { Directory.Delete(directory, recursive: true); }
        return ok;
    }

    private static async Task CheckActivationRecoveryAsync(Action<bool, string> check)
    {
        string name = "ratiomaster-listener-test-" + Guid.NewGuid().ToString("N");
        using CancellationTokenSource stop = new();
        TaskCompletionSource readyAfterEmpty = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource activated = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int endpoints = 0;
        int activations = 0;
        void OnListening()
        {
            int endpoint = Interlocked.Increment(ref endpoints);
            if (endpoint == 1)
            {
                using NamedPipeClientStream early = new(".", name, PipeDirection.Out);
                early.Connect(2000);
            }
            if (endpoint >= 3) readyAfterEmpty.TrySetResult();
        }
        Task listener = SingleInstance.ListenAsync(name, _ =>
        {
            Interlocked.Increment(ref activations);
            activated.TrySetResult();
        }, stop.Token, OnListening);
        try
        {
            using (NamedPipeClientStream empty = new(".", name, PipeDirection.Out, PipeOptions.Asynchronous))
                await empty.ConnectAsync(2000);
            await readyAfterEmpty.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using (NamedPipeClientStream valid = new(".", name, PipeDirection.Out, PipeOptions.Asynchronous))
            {
                await valid.ConnectAsync(2000);
                valid.WriteByte(1);
                await valid.FlushAsync();
                await activated.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            check(activations == 1 && !listener.IsCompleted,
                "activation listener recovers from clients closing before acceptance and before sending a signal");
        }
        finally
        {
            stop.Cancel();
            await listener.WaitAsync(TimeSpan.FromSeconds(5));
        }
        check(listener.IsCompletedSuccessfully, "activation listener cancellation releases its pipe without a retry loop");
    }
}
#endif
