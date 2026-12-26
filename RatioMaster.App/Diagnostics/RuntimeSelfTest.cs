namespace RatioMaster;

using System.IO.Compression;
using System.Text;
using System.Text.Json;
using RatioMaster.Models;
using RatioMaster.Services;
using RatioMaster.ViewModels;

/// <summary>Checks published native dependencies and generated serialization without loading user data.</summary>
internal static class RuntimeSelfTest
{
    internal static int Run()
    {
        try
        {
            if (ChangelogDocument.Releases.Count == 0 || ChangelogDocument.Releases[0].Version != AppInfo.Version)
                throw new InvalidOperationException("The embedded changelog does not match this release.");
            foreach (ClientFamily family in ClientCatalog.Families)
            {
                foreach (string version in family.Versions)
                {
                    ClientProfile profile = ClientCatalog.Create(family.Name, version);
                    if (!PeerIdentityText.TryParse(PeerIdentityText.Format(profile.PeerID), out string raw) || raw != profile.PeerID)
                        throw new InvalidOperationException("Client identity cannot round-trip.");
                }
            }
            SessionData saved = new() { Tabs = [new() { CustomKey = "12345678", KeyIsGenerated = true }] };
            string json = JsonSerializer.Serialize(saved, AppJsonContext.Default.SessionData);
            if (SessionStore.Decode(json).Tabs[0].KeyIsGenerated != true)
                throw new InvalidOperationException("Session serialization failed.");
            foreach (Localization.LanguageInfo language in Localization.Language.All)
            {
                if (language == Localization.Language.English) continue;
                if (Localization.Language.Load(language.Code) is not { } table || !table.TryGetValue("ActionStart", out string? start) || start.Length == 0)
                    throw new InvalidOperationException("The embedded translation is unavailable: " + language.Code);
            }
            Engine.MessageStreamEncryption.KeyPair first = new(), second = new();
            if (!first.Secret(second.Public).AsSpan().SequenceEqual(second.Secret(first.Public)))
                throw new InvalidOperationException("Encrypted peer key agreement failed.");
            foreach (string coding in new[] { "gzip", "deflate", "br", "zstd" })
            {
                if (!Decodes(coding, truncated: false) || Decodes(coding, truncated: true))
                    throw new InvalidOperationException("Tracker responses are not decoded correctly: " + coding);
            }
            using SkiaSharp.SKBitmap bitmap = new(8, 8);
            bitmap.Erase(SkiaSharp.SKColors.Black);
            if (bitmap.GetPixel(0, 0) != SkiaSharp.SKColors.Black)
                throw new InvalidOperationException("Native graphics initialization failed.");
            const string sample = "RatioMaster";
            using HarfBuzzSharp.Buffer text = new();
            text.AddUtf8(sample);
            text.GuessSegmentProperties();
            if (text.Length != sample.Length)
                throw new InvalidOperationException("Native text initialization failed.");
            Console.WriteLine("Runtime checks passed: profiles, serialization, translations, key agreement, decompression, Skia and HarfBuzz. No user data or network used.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    /// <summary>Exercises the native decoders of the published executable; a cut stream must be an error.</summary>
    private static bool Decodes(string coding, bool truncated)
    {
        using MemoryStream compressed = new();
        using (Stream encoder = coding switch
        {
            "gzip" => new GZipStream(compressed, CompressionLevel.Fastest, leaveOpen: true),
            "deflate" => new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true),
            "br" => new BrotliStream(compressed, CompressionLevel.Fastest, leaveOpen: true),
            _ => new ZstandardStream(compressed, CompressionLevel.Fastest, leaveOpen: true),
        })
            encoder.Write("d8:intervali1800ee"u8);
        byte[] body = compressed.ToArray();
        if (truncated) Array.Resize(ref body, body.Length - 1);
        byte[] headers = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Encoding: {coding}\r\nContent-Length: {body.Length}\r\n\r\n");
        return new Engine.TrackerResponse([.. headers, .. body]).Dict?.Contains("interval") == true;
    }
}
