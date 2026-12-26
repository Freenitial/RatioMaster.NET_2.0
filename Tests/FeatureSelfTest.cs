#if DEBUG && !ANDROID
namespace RatioMaster;

using System.Text;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using RatioMaster.Engine;
using RatioMaster.Localization;
using RatioMaster.Models;
using RatioMaster.Services;
using RatioMaster.ViewModels;
using RatioMaster.Views;

/// <summary>Tab-level features: several torrents at once, duplicates, migrations, live language switching.</summary>
internal static class FeatureSelfTest
{
    internal static void Run(Action<bool, string> check)
    {
        Batches(check);
        Duplicates(check);
        Migrations(check);
        Progress(check);
        Languages(check);
        Reopening(check);
        LostOriginals(check);
        InvalidFields(check);
        Exit(check);
        Notifications(check);
        TabStrip(check);
        LayoutSelfTest.Run(check);
        SmoothWheelSelfTest.Run(check);
    }

    private static void TabStrip(Action<bool, string> check)
    {
        using MainWindowViewModel model = new(usePersistence: false);
        MainView view = new() { DataContext = model };
        Window window = new() { Width = 600, Height = 668, Content = view };
        window.Show();
        void Pump() { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
        Pump();
        Button Strip(RatioTabViewModel tab) => Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(view.FindControl<ItemsControl>("TabStrip")!)
            .OfType<Button>().First(button => button.Classes.Contains("tab") && ReferenceEquals(button.DataContext, tab));
        bool Shown(RatioTabViewModel tab)
        {
            ScrollViewer strip = view.FindControl<ScrollViewer>("TabScroll")!;
            double left = Avalonia.VisualExtensions.TranslatePoint(Strip(tab), default, strip)!.Value.X;
            return left >= -0.5 && left + Strip(tab).Bounds.Width <= strip.Bounds.Width + 0.5;
        }
        model.Tabs[0].TabName = "RM 3";
        for (int index = 0; index < 15; index++) model.AddTabCommand.Execute(null);
        Pump();
        check(model.Tabs.Select(tab => tab.TabName).Distinct().Count() == model.Tabs.Count, "a new tab never takes the name of a restored one");
        check(Shown(model.SelectedTab!) && !Shown(model.Tabs[0]), "a new tab is scrolled into view when the strip is full");
        model.SelectTabCommand.Execute(model.Tabs[0]);
        Pump();
        check(Shown(model.Tabs[0]), "a tab selected outside the visible part of the strip is scrolled into view");
        check(ToolTip.GetTip(Strip(model.Tabs[0])) is null, "a tab without a torrent has no empty tooltip");
        void Press(Avalonia.Input.Key key, Avalonia.Input.RawInputModifiers modifiers)
        {
            Avalonia.Headless.HeadlessWindowExtensions.KeyPress(window, key, modifiers, Avalonia.Input.PhysicalKey.None, null);
            Pump();
        }
        int open = model.Tabs.Count;
        Press(Avalonia.Input.Key.T, Avalonia.Input.RawInputModifiers.Control);
        check(model.Tabs.Count == open + 1, "shortcuts work before anything has the focus");
        model.CloseTabCommand.Execute(model.SelectedTab);
        model.SelectTabCommand.Execute(model.Tabs[0]);
        Pump();
        Press(Avalonia.Input.Key.Tab, Avalonia.Input.RawInputModifiers.Control | Avalonia.Input.RawInputModifiers.Shift);
        check(ReferenceEquals(model.SelectedTab, model.Tabs[^1]) && Shown(model.SelectedTab!), "Ctrl+Shift+Tab goes back, from the first tab to the last");
        Press(Avalonia.Input.Key.Tab, Avalonia.Input.RawInputModifiers.Control);
        check(ReferenceEquals(model.SelectedTab, model.Tabs[0]) && Shown(model.SelectedTab!), "Ctrl+Tab goes to the next tab, from the last to the first");
        view.Detach();
        window.Close();
    }

    private static void LostOriginals(Action<bool, string> check)
    {
        string folder = Path.Combine(Path.GetTempPath(), "rm-lost-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, "gone.torrent");
            File.WriteAllBytes(path, Torrent("http://tracker.invalid/announce", 70));
            RatioTabViewModel opened = new("Opened");
            opened.SetTorrentPath(path);
            TabState saved = opened.CaptureState();
            check(saved.TorrentFilePath == path && saved.TorrentSourcePath != path && File.Exists(saved.TorrentSourcePath) && opened.LastDirectory == folder,
                "opening a file keeps a private copy beside the path the user knows");
            saved.Uploaded = 1234;
            File.Delete(path);
            RatioTabViewModel restored = new("Restored");
            restored.ApplyState(saved);
            check(restored.HasTorrent && restored.TorrentFilePath == path && restored.CaptureState() is { Uploaded: 1234 } again
                && again.TorrentSourcePath == saved.TorrentSourcePath && restored.AlertLevel == AlertLevel.None,
                "a tab whose .torrent was deleted comes back with its torrent and counters");

            File.WriteAllBytes(path, Torrent("http://tracker.invalid/announce", 70));
            File.WriteAllText(saved.TorrentSourcePath, "damaged copy");
            RatioTabViewModel repaired = new("Repaired");
            repaired.ApplyState(saved);
            check(repaired.HasTorrent && repaired.CaptureState().Uploaded == 1234 && repaired.AlertLevel == AlertLevel.None,
                "a damaged private copy is replaced from the original file");
            saved.TorrentSourcePath = path;
            RatioTabViewModel earlier = new("Earlier session");
            earlier.ApplyState(saved);
            check(earlier.HasTorrent && earlier.CaptureState().TorrentSourcePath is { } copied && copied != path && File.Exists(copied),
                "a session of an earlier version gets its private copy when it is restored");
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static void InvalidFields(Action<bool, string> check)
    {
        foreach ((string label, Action<RatioTabViewModel> spoil) in new (string, Action<RatioTabViewModel>)[]
        {
            (Strings.LabelFinished, tab => tab.FinishedText = "abc"), (Strings.LabelFinished, tab => tab.FinishedText = ""),
            (Strings.LabelFinished, tab => tab.FinishedText = "150"), (Strings.LabelInterval, tab => tab.IntervalText = "30 min"),
            (Strings.LabelPeers, tab => tab.CustomPeers = "many"), (Strings.StopValueName, tab => tab.StopValue = "1 TiB"),
            (Strings.StopValueName, tab => tab.StopValue = "0"), (Strings.StopValueName, tab => tab.StopValue = ""),
        })
        {
            RatioTabViewModel tab = new("Fields");
            tab.SetTorrentContent(Torrent(" http://tracker.invalid/announce ", 71), "fields.torrent");
            spoil(tab);
            tab.StartCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            check(!tab.IsRunning && tab.AlertLevel == AlertLevel.Error && tab.AlertMessage == Strings.FieldInvalid(label),
                "a session does not start with a number it cannot understand: " + label);
        }
    }

    /// <summary>A computer shutting down blocks the interface thread: sessions must stop and be saved without it.</summary>
    private static void Exit(Action<bool, string> check)
    {
        using System.Net.Sockets.TcpListener tracker = new(System.Net.IPAddress.Loopback, 0);
        tracker.Start();
        int port = ((System.Net.IPEndPoint)tracker.LocalEndpoint).Port;
        List<string> requests = [];
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    using System.Net.Sockets.TcpClient peer = await tracker.AcceptTcpClientAsync();
                    using StreamReader reader = new(peer.GetStream(), Encoding.Latin1, leaveOpen: true);
                    string line = await reader.ReadLineAsync() ?? string.Empty;
                    lock (requests) requests.Add(line);
                    while (await reader.ReadLineAsync() is { Length: > 0 }) { }
                    const string body = "d8:completei4e10:incompletei3e8:intervali1800ee";
                    await peer.GetStream().WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\n\r\n{body}"));
                }
            }
            catch (Exception error) when (error is ObjectDisposedException or System.Net.Sockets.SocketException or IOException) { }
        });
        using MainWindowViewModel window = new(usePersistence: false);
        RatioTabViewModel tab = window.Tabs[0];
        tab.SetTorrentContent(Torrent($"http://127.0.0.1:{port}/announce", 72), "exit.torrent");
        tab.UseTcpListener = false;
        tab.StartCommand.Execute(null);
        bool Seen(string text) { lock (requests) return requests.Any(line => line.Contains(text, StringComparison.Ordinal)); }
        for (int wait = 0; wait < 400 && !(Seen("event=started") && tab.SeedersCountText == "4"); wait++) { Thread.Sleep(10); Dispatcher.UIThread.RunJobs(); }
        Thread.Sleep(1200);
        System.Diagnostics.Stopwatch elapsed = System.Diagnostics.Stopwatch.StartNew();
        window.StopAllNow(TimeSpan.FromSeconds(3));
        check(Seen("event=stopped") && elapsed.Elapsed < TimeSpan.FromSeconds(3) && !tab.IsRunning && tab.CaptureState().Uploaded > 0,
            "a system shutdown stops the sessions, tells the tracker and keeps the last counters while the interface is blocked");
    }

    private static void Notifications(Action<bool, string> check)
    {
        using MainWindowViewModel model = new(usePersistence: false);
        MainView view = new() { DataContext = model };
        Window window = new() { Width = 1000, Height = 668, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        int Shown() => Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<Avalonia.Controls.Notifications.NotificationCard>().Count();
        window.WindowState = WindowState.Minimized;
        for (int index = 0; index < 5; index++) NotificationHub.Show("Title " + index, "while minimized");
        Dispatcher.UIThread.RunJobs();
        check(Shown() == 0, "a message for a minimized window waits");
        window.WindowState = WindowState.Normal;
        Dispatcher.UIThread.RunJobs();
        check(Shown() == 3, "the latest messages appear when the window is shown again: " + Shown());
        view.Detach();
        window.Close();
    }

    /// <summary>Renders the main window in each language (wide and phone width) for visual review of layout and glyphs.</summary>
    internal static void LanguageSnapshots(string directory, IEnumerable<string> codes)
    {
        Directory.CreateDirectory(directory);
        string before = Language.Preference;
        try
        {
            foreach (string code in codes)
            {
                Language.Apply(code);
                using MainWindowViewModel model = new(usePersistence: false);
                RatioTabViewModel tab = model.Tabs[0];
                tab.SetTorrentContent(Torrent("https://tracker.example/announce?passkey=0123456789", 99, size: 12L << 30, pieceLength: 8L << 30), "Example.Linux.ISO.torrent");
                tab.SeedersCountText = "257";
                tab.LeechersCountText = "6";
                tab.UploadedText = Format.FileSize(17L << 30);
                tab.Ratio = 1.42;
                tab.ProgressPercent = 100;
                tab.TotalTimeText = "03:12";
                tab.TimerText = "21:47";
                tab.GraphValues = Enumerable.Range(0, 90).Select(index => 80 + 12 * Math.Sin(index / 9.0) + 5 * Math.Sin(index / 2.3)).ToArray();
                tab.AppendSampleLog();
                tab.IsRunning = true;
                foreach ((double width, double height, string name) in new[] { (1000.0, 668.0, "wide"), (360.0, 740.0, "phone") })
                {
                    Window window = new() { Width = width, Height = height, Content = new MainView { DataContext = model } };
                    window.FlowDirection = Language.Current.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
                    window.Show();
                    Dispatcher.UIThread.RunJobs();
                    foreach (TextBlock text in Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<TextBlock>().Where(text => text.Text == model.LocalIp))
                        text.Text = "192.168.1.20";
                    for (int pass = 0; pass < 3; pass++) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
                    using Avalonia.Media.Imaging.RenderTargetBitmap frame = new(new Avalonia.PixelSize((int)width, (int)height), new Avalonia.Vector(96, 96));
                    frame.Render(window);
                    frame.Save(Path.Combine(directory, code + "-" + name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                    (window.Content as MainView)?.Detach();
                    window.Close();
                }
            }
        }
        finally { Language.ResetForTests(); }
    }

    /// <summary>A minimal v1 single-file torrent; <paramref name="seed"/> makes its info-hash unique.</summary>
    internal static byte[] Torrent(string announce, int seed, bool isPrivate = false, long size = 1048576, long pieceLength = 1048576)
    {
        using MemoryStream output = new();
        void Write(string text) => output.Write(Encoding.Latin1.GetBytes(text));
        string name = "fixture" + seed + ".bin";
        Write("d8:announce" + announce.Length + ":" + announce + "4:infod6:lengthi" + (size + seed) + "e4:name" + name.Length + ":" + name
            + "12:piece lengthi" + pieceLength + "e6:pieces40:");
        output.Write(Enumerable.Range(0, 40).Select(value => (byte)(value + seed)).ToArray());
        Write((isPrivate ? "7:privatei1e" : string.Empty) + "ee");
        return output.ToArray();
    }

    private static void Batches(Action<bool, string> check)
    {
        using MainWindowViewModel window = new(usePersistence: false);
        RatioTabViewModel first = window.Tabs[0];
        byte[] a = Torrent("http://tracker.invalid/announce", 1), b = Torrent("http://tracker.invalid/announce", 2);
        var result = window.AddTorrents([new("a.torrent", Data: a), new("b.torrent", Data: b), new("again.torrent", Data: a),
            new("broken.torrent", Data: [1, 2, 3])], first);
        Dispatcher.UIThread.RunJobs();
        check(result == new MainWindowViewModel.BatchResult(2, 1, 1, 0) && window.Tabs.Count == 2 && first.HasTorrent,
            "several torrents fill the empty tab first, then open new tabs, skipping duplicates and unreadable files");
        check(ReferenceEquals(window.SelectedTab, window.Tabs[1]) && window.Tabs.Count(tab => tab.IsActive) == 1,
            "the last added torrent is selected and only one tab is active");
        result = window.AddTorrents([new("a.torrent", Data: a)], window.Tabs[1]);
        check(result.Duplicates == 1 && window.Tabs.Count == 2, "a torrent already open for the same tracker is not opened again");

        List<TorrentSource> many = Enumerable.Range(10, MainWindowViewModel.BatchConfirmationThreshold + 1)
            .Select(seed => new TorrentSource("t" + seed + ".torrent", Data: Torrent("http://tracker.invalid/announce", seed))).ToList();
        window.RequestAddTorrents(many, null);
        check(window.HasPendingBatch && window.PendingBatchCount == many.Count && window.Tabs.Count == 2,
            "a large addition waits for confirmation");
        window.CancelBatchCommand.Execute(null);
        check(!window.HasPendingBatch && window.Tabs.Count == 2, "cancelling a large addition opens nothing");
        window.RequestAddTorrents(many, null);
        window.RequestAddTorrents([new TorrentSource("late.torrent", Data: Torrent("http://tracker.invalid/announce", 99))], null);
        check(window.PendingBatchCount == many.Count + 1, "files arriving while a large addition waits join it instead of replacing it");
        window.ConfirmBatchCommand.Execute(null);
        for (int wait = 0; wait < 200 && window.Tabs.Count == 2; wait++) { Thread.Sleep(10); Dispatcher.UIThread.RunJobs(); }
        check(window.Tabs.Count == 3 + many.Count, "confirming a large addition opens every torrent");

        string folder = Path.Combine(Path.GetTempPath(), "rm-folder-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "b.torrent"), b);
            File.WriteAllBytes(Path.Combine(folder, "A.TORRENT"), a);
            File.WriteAllText(Path.Combine(folder, "notes.txt"), "not a torrent");
            Directory.CreateDirectory(Path.Combine(folder, "nested"));
            File.WriteAllBytes(Path.Combine(folder, "nested", "c.torrent"), Torrent("http://tracker.invalid/announce", 3));
            IReadOnlyList<TorrentSource> expanded = MainWindowViewModel.ExpandPaths([folder]);
            check(expanded.Select(source => source.Name).SequenceEqual(["A.TORRENT", "b.torrent"]),
                "a folder contributes its own .torrent files in name order, without subfolders or other files");
            string previous = Environment.CurrentDirectory;
            try
            {
                // Compared with the directory as the system resolves it: macOS reports /var/folders as /private/var/folders.
                Environment.CurrentDirectory = folder;
                string expected = Path.Combine(Environment.CurrentDirectory, "b.torrent");
                check(MainWindowViewModel.ExpandPaths(["b.torrent"]) is [{ Path: { } absolute }] && absolute == expected && File.Exists(absolute),
                    "a relative command-line path is saved as an absolute path");
            }
            finally { Environment.CurrentDirectory = previous; }
            string renamed = Path.Combine(folder, "downloaded.bin");
            File.WriteAllBytes(renamed, Torrent("http://tracker.invalid/announce", 41));
            using MainWindowViewModel picker = new(usePersistence: false);
            var picked = picker.AddTorrents([new TorrentSource("downloaded.bin", renamed)], picker.Tabs[0]);
            check(picked.Added == 1 && picker.Tabs[0].HasTorrent && picker.Tabs[0].TorrentFilePath == renamed,
                "a torrent picked with the all-files filter opens whatever its extension");
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static void Duplicates(Action<bool, string> check)
    {
        using MainWindowViewModel window = new(usePersistence: false);
        RatioTabViewModel first = window.Tabs[0];
        byte[] torrent = Torrent("HTTP://Tracker.Invalid:80/announce?passkey=AbC#fragment", 7);
        first.SetTorrentContent(torrent, "one.torrent");
        window.AddTabCommand.Execute(null);
        RatioTabViewModel second = window.Tabs[1];
        second.SetTorrentContent(Torrent("http://tracker.invalid/announce?passkey=AbC", 7), "two.torrent");
        check(second.AlertLevel == AlertLevel.Warning && second.AlertMessage.Contains(first.TabName, StringComparison.Ordinal),
            "opening a torrent already open for the same tracker warns and names the other tab");
        check(TrackerUrl.Normalize("HTTP://Tracker.Invalid:80/announce?passkey=AbC#x") == "http://tracker.invalid/announce?passkey=AbC"
            && TrackerUrl.Normalize("https://t.invalid:8443/a") == "https://t.invalid:8443/a",
            "tracker identity folds scheme, host and default port but keeps the passkey");
        foreach (string partial in new[] { "udp:", "udp:/", "mailto:a", "data:,x", "c:\\file", "", " ", "http://xn--é", "http://xn--é/a" })
            check(TrackerUrl.Normalize(partial) == partial.Trim(), "an address without a host is compared as it is written: \"" + partial + "\"");
        foreach ((string address, bool usable) in new[]
        {
            ("http://t.invalid/announce", true), ("HTTPS://t.invalid:8443", true), ("udp://t.invalid:80", true), ("http://[::1]:80/a", true), ("http://é.invalid/", true),
            ("http://xn--é/announce", false), ("http://user:word@t.invalid/", false), ("http://t.invalid/a b", false), ("udp:t.invalid", false),
            ("udp://xn--é:80", false), ("wss://t.invalid/", false), ("announce", false), ("", false),
        })
            check(TrackerUrl.IsUsable(address, out _) == usable, "an address is " + (usable ? "accepted" : "refused before the start") + ": \"" + address + "\"");
        check(window.AddTorrents([new("odd.torrent", Data: Torrent("mailto:a", 8)), new("odd-too.torrent", Data: Torrent("mailto:a", 9))], null).Added == 2,
            "torrents naming a tracker of an unknown form are still opened");
        first.IsRunning = true;
        second.StartCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        check(!second.IsRunning && second.AlertLevel == AlertLevel.Error && second.AlertMessage.Contains(first.TabName, StringComparison.Ordinal),
            "a second session for a torrent another tab announces to the same tracker is refused");
        first.IsRunning = false;
        RatioTabViewModel third = new("Other tracker") { FindTwin = window.FindTwin };
        third.SetTorrentContent(Torrent("http://other.invalid/announce", 7), "three.torrent");
        check(third.AlertLevel == AlertLevel.None, "the same torrent on another tracker is not a duplicate");

        second.SetTorrentContent(torrent, "two.torrent");
        second.Tracker = "http://other.invalid/announce";
        check(second.AlertLevel == AlertLevel.None, "the warning goes away when the tracker is changed");
        second.SetTorrentContent(torrent, "two.torrent");
        window.CloseTabCommand.Execute(first);
        Dispatcher.UIThread.RunJobs();
        check(!window.Tabs.Contains(first) && second.AlertLevel == AlertLevel.None, "the warning goes away when the other tab is closed");
    }

    private static void Migrations(Action<bool, string> check)
    {
        RatioTabViewModel retired = new("Retired");
        retired.ApplyState(new TabState { Family = "BitTorrent", Version = "7.10.3 (44429)", KeyIsGenerated = true, PeerIdIsGenerated = true,
            CustomKey = "0123ABCD", CustomPeerId = "hex:2D4254376133532D8DAD0102030405060708090A" });
        check(retired.SelectedFamily == "BitTorrent" && retired.SelectedVersion == "7.11.0 (47255)"
            && retired.CustomPeerId.StartsWith("hex:2D4254376230532D97B8", StringComparison.Ordinal) && retired.AlertLevel == AlertLevel.Warning,
            "a retired version moves to the current version of the same client with a matching identity");

        RatioTabViewModel rebuilt = new("Rebuilt");
        rebuilt.ApplyState(new TabState { Family = "uTorrent", Version = "3.6.0", KeyIsGenerated = true, PeerIdIsGenerated = true,
            CustomKey = "0123ABCD", CustomPeerId = "hex:2D5554333630532DECB6010203040506070809FF" });
        check(rebuilt.CustomPeerId.StartsWith("hex:2D5554333630532D96B8", StringComparison.Ordinal) && rebuilt.AlertLevel == AlertLevel.None,
            "a generated identity of an earlier build is regenerated for the current build");

        string route = ListeningPortBook.Route(new ProxyConfig());
        RatioTabViewModel legacy = new("Legacy");
        legacy.ApplyState(new TabState { Family = "qBittorrent", Version = "4.6.5", CustomPort = "43210", CustomPeers = "200" }, formatVersion: 2);
        check(legacy.CustomPort.Length == 0 && legacy.CustomPeers.Length == 0 && ListeningPortBook.Peek("qBittorrent 4.6.5", route) == 43210,
            "ports and peer counts filled automatically by earlier versions become automatic again and keep the client's port");
        check(legacy.PortPlaceholder.Contains(ListeningPortBook.Peek("qBittorrent 4.6.5", route)!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal),
            "the empty port field shows the client's shared port");
        RatioTabViewModel custom = new("Custom");
        custom.ApplyState(new TabState { Family = "qBittorrent", Version = "4.6.5", CustomPort = "43211", CustomPeers = "30" });
        check(custom.CustomPort == "43211" && custom.CustomPeers == "30", "current sessions keep a port and peer count typed by the user");
        custom.RegenerateValuesCommand.Execute(null);
        check(custom.CustomPort == "43211" && custom.CustomPeers == "30", "Regenerate renews the identity without touching port or peer count");
    }

    private static void Progress(Action<bool, string> check)
    {
        byte[] torrent = Torrent("http://tracker.invalid/announce", 30);
        long size = 1048576 + 30;
        string hash = Convert.ToHexString(BitTorrent.Torrent.Parse(torrent).InfoHash);
        RatioTabViewModel legacy = new("Legacy progress");
        legacy.SetTorrentContent(torrent, "legacy.torrent");
        legacy.ApplyState(new TabState { TorrentHash = hash, Finished = "25", Downloaded = size, Uploaded = 10, TorrentSourcePath = string.Empty }, formatVersion: 2);
        check(legacy.CaptureState().Downloaded == size - (long)(size * 0.25m) && legacy.FinishedText == "100",
            "earlier sessions' downloaded bytes lose the initially present share and Finished follows the reached progress");

        RatioTabViewModel missing = new("Missing torrent");
        missing.ApplyState(new TabState { TorrentHash = hash, Finished = "25", Downloaded = size, Uploaded = 10 }, formatVersion: 2);
        check(missing.CaptureState() is { LegacyCounters: true } kept && kept.Downloaded == size,
            "counters of an earlier session whose torrent is missing wait, unchanged, for the torrent");
        missing.SetTorrentContent(torrent, "found.torrent");
        check(missing.CaptureState() is { LegacyCounters: false } migrated && migrated.Downloaded == size - (long)(size * 0.25m),
            "they are migrated once the torrent is loaded again");

        RatioTabViewModel resumed = new("Resumed");
        resumed.SetTorrentContent(torrent, "resumed.torrent");
        resumed.ApplyState(new TabState { TorrentHash = hash, Finished = "49.99", ProgressFinished = "49.99", Have = size / 2, Downloaded = 5 });
        check(resumed.CaptureState().Have == size / 2 && resumed.CaptureState().ProgressFinished == "49.99",
            "exact progress is restored while Finished still shows it");
        resumed.FinishedText = "10";
        check(resumed.CaptureState().ProgressFinished != resumed.CaptureState().Finished,
            "an edited Finished no longer matches the stored progress, so the next start uses the edit");

        RatioTabViewModel chosen = new("Chosen");
        chosen.SetTorrentContent(torrent, "chosen.torrent");
        chosen.ApplyState(new TabState { TorrentHash = hash, Finished = "49.99", ProgressFinished = "49.99", Have = size / 2, FinishedChoice = "10" });
        chosen.SetTorrentContent(Torrent("http://tracker.invalid/announce", 31), "next.torrent");
        check(chosen.FinishedText == "10", "another torrent starts from the percentage the user chose, not from the progress of the previous one");
    }

    private static void Reopening(Action<bool, string> check)
    {
        // A retired version hands its port to its successor, as an upgraded client keeps its settings.
        string route = ListeningPortBook.Route(new ProxyConfig());
        ListeningPortBook.Adopt(new ClientProfileDefinition { Family = "BitTorrent", Version = "7.10.3 (44429)", Headers = "", Query = "", PeerIdPrefix = "",
            PortRanges = [new PortRange(10000, 64999)] }, route, 23456);
        RatioTabViewModel upgraded = new("Upgraded");
        upgraded.ApplyState(new TabState { Family = "BitTorrent", Version = "7.10.3 (44429)" });
        check(ListeningPortBook.Peek("BitTorrent 7.11.0 (47255)", route) == 23456, "the current version inherits the port of the retired version");

        // The duplicate warning follows the tracker finally restored, not the one named in the file.
        using MainWindowViewModel window = new(usePersistence: false);
        byte[] torrent = Torrent("http://tracker.invalid/announce", 50);
        string hash = Convert.ToHexString(BitTorrent.Torrent.Parse(torrent).InfoHash);
        window.Tabs[0].SetTorrentContent(torrent, "first.torrent");
        window.AddTabCommand.Execute(null);
        RatioTabViewModel second = window.Tabs[1];
        second.SetTorrentContent(torrent, "second.torrent");
        second.ApplyState(new TabState { TorrentHash = hash, Tracker = "http://other.invalid/announce" });
        check(second.AlertLevel == AlertLevel.None, "a restored tab announcing to another tracker is not reported as a duplicate");

        // Ratio, progress and status texts follow a change of interface language.
        IReadOnlyDictionary<string, string> french = Language.Load("fr")!;
        RatioTabViewModel tab = new("Texts") { Ratio = 1.5, ProgressPercent = 12.5 };
        try
        {
            Language.Apply("fr");
            tab.RefreshLocalizedOptions();
            check(tab.RatioText == "1" + french["DecimalSeparator"] + "50" && tab.ProgressText.Contains("12" + french["DecimalSeparator"] + "5", StringComparison.Ordinal)
                && tab.StatusText == french["StatusIdle"], "ratio, progress and status are written in the interface language");
        }
        finally { Language.ResetForTests(); }
        check(tab.RatioText == "1.50" && tab.StatusText == Strings.StatusIdle, "they return to English with the language");
    }

    private static void Languages(Action<bool, string> check)
    {
        IReadOnlyDictionary<string, string>? french = Language.Load("fr");
        check(french is not null, "the French translation is embedded");
        RatioTabViewModel tab = new("Language");
        try
        {
            Language.Apply("fr");
            tab.RefreshLocalizedOptions();
            check(tab.StopWhenOptions.First(option => option.Value == StopCondition.UploadAbove).Label == french!["StopUploadAbove"]
                && tab.PrimaryActionText == french["ActionStart"] && tab.SelectedStopWhen == StopCondition.UploadAbove,
                "switching language relabels options without changing the selected rule");
            Language.Apply("ar");
            using MainWindowViewModel arabic = new(usePersistence: false);
            MainView view = new() { DataContext = arabic };
            check(view.FlowDirection == FlowDirection.RightToLeft, "Arabic lays the window out from right to left");
            RatioTabView page = new() { DataContext = tab };
            check(page.FindControl<TextBox>("LogBox")!.FlowDirection == FlowDirection.LeftToRight,
                "the terminal, hashes and identities stay left to right in a right-to-left language");
            view.Detach();
        }
        finally
        {
            Language.ResetForTests();
            tab.RefreshLocalizedOptions();
        }
        check(tab.PrimaryActionText == "START", "returning to English restores the English texts");
    }
}
#endif
