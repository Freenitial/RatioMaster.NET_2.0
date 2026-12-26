namespace RatioMaster.Engine;

using System.Globalization;
using System.IO.Compression;
using RatioMaster.BitTorrent;
using RatioMaster.Localization;

/// <summary>Decodes a framed HTTP response: its content codings, then the bencoded dictionary at its start.</summary>
internal sealed class TrackerResponse
{
    internal const int MaxBodyBytes = 8 * 1024 * 1024;

    /// <summary>8 MiB, the largest window a server may use for HTTP (RFC 9659).</summary>
    private const int MaxZstandardWindowLog = 23;

    internal string Headers { get; }
    internal ValueDictionary? Dict { get; }
    internal bool DoRedirect { get; }
    internal int StatusCode { get; }
    internal bool Oversized { get; }
    internal string RedirectionUrl { get; } = string.Empty;
    internal string Error { get; } = string.Empty;

    internal TrackerResponse(byte[] raw)
        : this(ReadMemoryResponse(raw), CancellationToken.None) { }

    internal TrackerResponse(HttpResponseReader.Message message, CancellationToken ct = default)
    {
        Headers = message.Headers;
        StatusCode = message.StatusCode;
        if (message.Fields.TryGetValue("Location", out string? location)) RedirectionUrl = EscapeBytes(location);
        DoRedirect = StatusCode is 301 or 302 or 303 or 307 or 308 && RedirectionUrl.Length > 0;
        if (DoRedirect) return;
        try
        {
            byte[] body = message.Body;
            if (body.Length > MaxBodyBytes) throw new BodyLimitException();
            if (message.Fields.TryGetValue("Content-Encoding", out string? contentEncoding) && body.Length > 0)
            {
                string[] encodings = contentEncoding.Split(',');
                if (encodings.Length > 4) throw new InvalidDataException(Strings.HttpTooManyContentEncodings);
                for (int i = encodings.Length - 1; i >= 0; i--)
                {
                    ct.ThrowIfCancellationRequested();
                    body = DecodeContent(body, encodings[i].Trim().ToLowerInvariant(), ct);
                }
            }
            ct.ThrowIfCancellationRequested();
            // A PHP tracker easily adds a newline after the dictionary; clients read the dictionary and stop there.
            using MemoryStream input = new(body, writable: false);
            ValueDictionary? dictionary = BEncode.Parse(input) as ValueDictionary;
            if (StatusCode is >= 200 and < 300 || dictionary?.Contains("failure reason") == true) Dict = dictionary;
        }
        catch (BodyLimitException)
        {
            Oversized = true;
            Error = Strings.HttpDecodedBodyTooLarge;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or TorrentException or OverflowException or FormatException)
        {
            Error = Strings.HttpInvalidResponse(ex.Message);
        }
    }

    private static HttpResponseReader.Message ReadMemoryResponse(byte[] raw)
    {
        using MemoryStream input = new(raw, writable: false);
        return HttpResponseReader.ReadAsync(input, CancellationToken.None).GetAwaiter().GetResult();
    }

    /// <summary>
    /// The project enables System.IO.Compression.UseStrictValidation: a truncated or damaged stream is an error.
    /// </summary>
    private static byte[] DecodeContent(byte[] data, string encoding, CancellationToken ct)
    {
        if (encoding is "identity" or "") return data;
        using MemoryStream input = new(data, writable: false);
        using Stream decoder = encoding switch
        {
            "gzip" or "x-gzip" => new GZipStream(input, CompressionMode.Decompress),
            "deflate" or "x-deflate" when IsZlib(data) => new ZLibStream(input, CompressionMode.Decompress),
            "deflate" or "x-deflate" => new DeflateStream(input, CompressionMode.Decompress),
            "br" => new BrotliStream(input, CompressionMode.Decompress),
            "zstd" => new ZstandardStream(input, new ZstandardDecompressionOptions { MaxWindowLog2 = MaxZstandardWindowLog }),
            _ => throw new InvalidDataException(Strings.HttpUnsupportedContentEncoding(encoding)),
        };
        using MemoryStream output = new();
        byte[] buffer = new byte[16 * 1024];
        int count;
        while ((count = decoder.Read(buffer, 0, buffer.Length)) != 0)
        {
            ct.ThrowIfCancellationRequested();
            WriteBounded(output, buffer.AsSpan(0, count));
        }
        return output.ToArray();
    }

    /// <summary>Bytes outside ASCII, which some servers leave in a redirection, are escaped as they came.</summary>
    private static string EscapeBytes(string header) =>
        string.Concat(header.Select(value => value < 128 ? value.ToString() : "%" + ((int)value).ToString("X2", CultureInfo.InvariantCulture)));

    /// <summary>"deflate" means a zlib stream, but many servers send the bare one.</summary>
    private static bool IsZlib(byte[] data) => data.Length >= 2 && (data[0] & 15) == 8 && ((data[0] << 8) + data[1]) % 31 == 0;

    private static void WriteBounded(MemoryStream output, ReadOnlySpan<byte> bytes)
    {
        if (output.Length + bytes.Length > MaxBodyBytes) throw new BodyLimitException();
        output.Write(bytes);
    }

    private sealed class BodyLimitException : IOException;
}
