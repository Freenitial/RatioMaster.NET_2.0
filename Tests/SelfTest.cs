#if DEBUG
namespace RatioMaster;

using System.Text;
using RatioMaster.BitTorrent;
using RatioMaster.Engine;
using RatioMaster.Models;
using RatioMaster.Services;
using RatioMaster.ViewModels;

/// <summary>
/// Debug-only end-to-end check (run: <c>RatioMaster.NET.exe --selftest</c>). Spins up a
/// local HTTP tracker, parses a generated .torrent, drives the real <see cref="RatioEngine"/>
/// and asserts the announce round-trips and the counters grow. Excluded from Release/AOT.
/// </summary>
internal static class SelfTest
{
    private static readonly Encoding Latin1 = Encoding.Latin1;

    internal static int Run()
    {
        List<string> log = [];
        void Log(string s)
        {
            lock (log)
            {
                log.Add(s);
            }

            Console.WriteLine("  [engine] " + s);
        }

        // 1. A local tracker that answers announce + scrape with valid bencode, and a single-file .torrent naming it.
        int announceRequests = 0;
        using ManualResetEventSlim manualAnnounced = new();
        byte[] infoHash = [];
        TrackerFixture fixture = new(request =>
        {
            if (!request.StartsWith("GET /announce?", StringComparison.Ordinal)) return ScrapeResponse(infoHash);
            Interlocked.Increment(ref announceRequests);
            if (!request.Contains("&event=", StringComparison.Ordinal)) manualAnnounced.Set();
            return AnnounceResponse();
        });
        string tracker = $"http://127.0.0.1:{fixture.Port}/announce";
        Torrent torrent = Torrent.Parse(BuildTorrent(tracker, "selftest.bin", 4 * 1024 * 1024));
        infoHash = torrent.InfoHash;
        Console.WriteLine($"Torrent parsed: name={torrent.Name} announce={torrent.Announce} size={torrent.TotalLength} hash={Convert.ToHexString(infoHash)}");

        // 2. Drive the real engine.
        // A fixed positive rate makes the upload progress predictable.
        TestHost host = new() { RequestScrape = true, UploadRateBytes = 100 * 1024 };
        RatioEngine engine = new(host);
        engine.Log += Log;
        EngineStats? last = null;
        string healthy = string.Empty;
        using ManualResetEventSlim progressed = new();
        engine.Stats += s =>
        {
            last = s;
            if (s.AlertLevel == AlertLevel.Ok) healthy = s.AlertMessage;
            if (s is { Uploaded: > 0, IsAnnouncing: false, IntervalRemaining: > 0 and <= 600 }) progressed.Set();
        };

        SessionConfig cfg = new()
        {
            Client = ClientCatalog.Create("qBittorrent", "5.0.3"),
            Proxy = new ProxyConfig(),
            Tracker = tracker,
            InfoHash = infoHash,
            TotalLength = torrent.TotalLength,
            FinishedPercent = 100,
            Interval = 1800,
            Port = "6881",
            Key = "abcd1234",
            PeerID = "-qB5030-selftest1234",
            NumWant = "200",
        };

        EngineStats? scheduled;
        bool manualSent;
        try
        {
            engine.Start(cfg);
            progressed.Wait(TimeSpan.FromSeconds(5));
            scheduled = last;
            engine.ManualUpdate();
            manualSent = manualAnnounced.Wait(TimeSpan.FromSeconds(5));
        }
        finally
        {
            try { engine.StopAsync().GetAwaiter().GetResult(); }
            finally { fixture.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(); }
        }

        // 3. Assertions.
        string joined = string.Join("\n", log);
        bool connected = Volatile.Read(ref announceRequests) >= 2;
        bool gotPeers = joined.Contains("peers:");
        bool intervalUpdated = joined.Contains("Updating interval: 600");
        bool countdownUpdated = scheduled is { IntervalRemaining: > 590 and <= 600 };
        const long GiB = 1024L * 1024 * 1024;
        bool sizeWarning = RatioTabViewModel.IsSmallTorrent(8 * GiB - 1)
            && !RatioTabViewModel.IsSmallTorrent(8 * GiB)
            && !RatioTabViewModel.IsSmallTorrent(10 * GiB);
        bool countdownFormat = Format.Countdown(3661) == "01:01:01"
            && Format.Countdown(59) == "00:00:59" && Format.Countdown(-1) == "00:00:00";
        bool uploadedGrew = last is { Uploaded: > 0 };
        bool noProcessError = !joined.Contains("process found") && !joined.Contains("client is running");

        // BEP 7 IPv6: the compact 18-byte record must decode to a bracketed address with a big-endian port
        // (a byte-swapped port would read 57626).
        bool gotPeers6 = joined.Contains("peers6:") && joined.Contains("[2001:db8::1]:6881");

        // Tracker health and swarm counters use separate UI fields.
        bool alerted = healthy == "Tracker OK";

        bool legacySession = LegacySessionLoads();
        bool profilesValid = ProfileSelfTest.Run();
        bool udpValid = UdpSelfTest.RunAsync().GetAwaiter().GetResult();
        bool formatsValid = TorrentFormatSelfTest.Run();
        bool statesValid = SessionStateSelfTest.RunAsync().GetAwaiter().GetResult();
        bool bencodeBounds = BencodeBounds();
        bool lifecycleValid = EngineLifecycleSelfTest.RunAsync().GetAwaiter().GetResult();
        bool persistenceValid = PersistenceSelfTest.RunAsync().GetAwaiter().GetResult();
        bool networkPermissionValid = SessionNetworkSelfTest.RunAsync().GetAwaiter().GetResult();
        bool networkValid = NetworkTransportSelfTest.Run() == 0;
        bool peerWireValid = PeerWireSelfTest.RunAsync().GetAwaiter().GetResult();
        bool localizationValid = LocalizationSelfTest.Run();

        Console.WriteLine();
        Console.WriteLine("──────── RESULTS ────────");
        Report("Tracker connected", connected);
        Report("Peers parsed (IPv4)", gotPeers);
        Report("Peers parsed (IPv6 / peers6, BEP 7)", gotPeers6);
        Report("Interval honored (600s)", intervalUpdated);
        Report("Tracker interval replaces configured countdown (1800 -> 600)", countdownUpdated);
        Report("Small torrent warning boundary (strictly below 8 GiB)", sizeWarning);
        Report("Countdown uses HH:mm:ss", countdownFormat);
        Report("Confirmed manual update sends an announce without waiting for the next tick", manualSent);
        Report($"Uploaded counter grew ({(last?.Uploaded ?? 0)} bytes, ratio {last?.Ratio})", uploadedGrew);
        Report($"Alert surfaced to UI ({healthy})", alerted);
        Report("Session counters and legacy random flags are preserved", legacySession);
        Report("Client profile encodings, builds and checksums", profilesValid);
        Report("No 'client not running' error", noProcessError);

        bool pass = connected && gotPeers && gotPeers6 && intervalUpdated && uploadedGrew && alerted
            && legacySession && profilesValid && noProcessError
            && countdownUpdated && sizeWarning && countdownFormat && manualSent
            && udpValid && formatsValid && statesValid && bencodeBounds && lifecycleValid && persistenceValid
            && networkPermissionValid && networkValid && peerWireValid && localizationValid;
        Console.WriteLine();
        Console.WriteLine(pass ? "✅ SELF-TEST PASSED" : "❌ SELF-TEST FAILED");
        return pass ? 0 : 1;
    }

    private static bool BencodeBounds()
    {
        foreach (string invalid in new[] { "1000000000:x", "5:abc", new string('l', 70) + new string('e', 70) })
        {
            try
            {
                using MemoryStream stream = new(Encoding.ASCII.GetBytes(invalid));
                BEncode.Parse(stream);
                Report("Reject malformed bencoding", false);
                return false;
            }
            catch (TorrentException) { }
        }
        Report("Reject excessive lengths, truncated strings and deep bencoding", true);
        return true;
    }

    private static void Report(string name, bool ok) => Console.WriteLine($"  [{(ok ? "PASS" : "FAIL")}] {name}");

    /// <summary>Unknown JSON settings are ignored and session counters survive deserialization.</summary>
    private static bool LegacySessionLoads()
    {
        const string Legacy = """
        {"Tabs":[{"TabName":"RM 1","TorrentFilePath":"C:\\x.torrent","UploadSpeed":"100","RandUp":true,
        "RandUpMin":"20","RandUpMax":"300","DownloadSpeed":"0","RandDown":false,"RandDownMin":"0",
        "RandDownMax":"0","RealisticMode":true,"EnableLog":true,"Uploaded":123,"Downloaded":456}]}
        """;

        try
        {
            SessionData? data = SessionStore.Decode(Legacy);
            TabState? t = data?.Tabs.FirstOrDefault();
            return t is not null
                && t.UploadSpeed == "100" && t.DownloadSpeed == "0"   // retained as-is
                && t.RealisticMode                                     // retained

                && t.Uploaded == 123 && t.Downloaded == 456            // resume counters survive
                && t.RandomUpload && !t.RandomDownload;
        }
        catch
        {
            return false; // The saved tab must remain readable.
        }
    }

    private static byte[] AnnounceResponse()
    {
        // d8:completei5e10:incompletei3e8:intervali600e12:min intervali0e5:peers6:<v4 peer>6:peers618:<v6 peer>e
        // NOTE the two easily-confused tokens: "5:peers" + "6:" is the 6-byte IPv4 'peers' value, while
        // "6:peers6" + "18:" is the 18-byte IPv6 'peers6' value (BEP 7). Keys stay bencode-sorted.
        using MemoryStream ms = new();
        void A(string s) => ms.Write(Latin1.GetBytes(s));
        A("d8:completei5e10:incompletei3e8:intervali600e12:min intervali0e5:peers6:");
        ms.Write([127, 0, 0, 1, 0x1A, 0xE1]); // 127.0.0.1:6881
        A("6:peers618:");
        ms.Write([0x20, 0x01, 0x0d, 0xb8, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x01, 0x1A, 0xE1]); // [2001:db8::1]:6881
        A("e");
        return ms.ToArray();
    }

    private static byte[] ScrapeResponse(byte[] infoHash)
    {
        // d5:filesd20:<hash>d8:completei5e10:downloadedi9e10:incompletei3eeee
        using MemoryStream ms = new();
        void A(string s) => ms.Write(Latin1.GetBytes(s));
        A("d5:filesd20:");
        ms.Write(infoHash);
        A("d8:completei5e10:downloadedi9e10:incompletei3eeee");
        return ms.ToArray();
    }

    private static byte[] BuildTorrent(string announce, string name, long length)
    {
        using MemoryStream ms = new();
        void A(string s) => ms.Write(Latin1.GetBytes(s));
        byte[] pieces = new byte[checked((int)((length + 262143) / 262144) * 20)];
        for (int i = 0; i < pieces.Length; i++)
        {
            pieces[i] = (byte)(i + 1);
        }

        A("d");
        A($"8:announce{announce.Length}:{announce}");
        A("4:infod");
        A($"6:lengthi{length}e");
        A($"4:name{name.Length}:{name}");
        A("12:piece lengthi262144e");
        A($"6:pieces{pieces.Length}:");
        ms.Write(pieces);
        A("ee");
        return ms.ToArray();
    }
}
#endif
