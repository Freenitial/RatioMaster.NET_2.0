namespace RatioMaster.Engine;

using System.Globalization;
using System.Text;
using RatioMaster.Localization;

/// <summary>
/// Reads one complete HTTP/1.x message with bounded headers and body. As tolerant as the clients' own HTTP code:
/// trackers are often small scripts behind old servers. Only what makes the body itself uncertain is an error.
/// </summary>
internal static class HttpResponseReader
{
    internal const int MaxHeaderBytes = 64 * 1024;
    internal const int MaxProxyHeaderBytes = 8 * 1024;
    private const int MaxChunkLineBytes = 8 * 1024;
    private const int MaxInformationalResponses = 16;

    internal sealed record Message(string Headers, int StatusCode, Dictionary<string, string> Fields, byte[] Body);

    internal static async Task<Message> ReadAsync(Stream stream, CancellationToken ct)
    {
        WireReader reader = new(stream, TrackerResponse.MaxBodyBytes);
        Message head = await ReadFinalHeadersAsync(reader, MaxHeaderBytes, ct).ConfigureAwait(false);
        if (head.StatusCode is 204 or 304) return head;

        bool hasLength = head.Fields.TryGetValue("Content-Length", out string? lengthText);
        bool hasTransfer = head.Fields.TryGetValue("Transfer-Encoding", out string? transfer);
        byte[] body;
        if (hasTransfer)
        {
            // Chunk framing overrides a Content-Length sent beside it (RFC 9112, section 6.3).
            if (!string.Equals(transfer, "chunked", StringComparison.OrdinalIgnoreCase))
                throw new IOException(Strings.HttpUnsupportedTransferCoding(transfer ?? string.Empty));
            body = await ReadChunksAsync(reader, ct).ConfigureAwait(false);
        }
        else if (hasLength)
        {
            long? contentLength = null;
            foreach (string part in lengthText!.Split(','))
            {
                if (!long.TryParse(part.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long value)
                    || value < 0 || (contentLength.HasValue && contentLength.Value != value))
                    throw new IOException(Strings.HttpInvalidContentLength);
                contentLength = value;
            }
            if (!contentLength.HasValue || contentLength > reader.Remaining)
                throw new IOException(Strings.HttpResponseTooLarge);
            body = new byte[(int)contentLength.Value];
            await reader.ReadExactlyAsync(body, ct).ConfigureAwait(false);
        }
        else
        {
            using MemoryStream output = new();
            byte[] buffer = new byte[16 * 1024];
            int count;
            while ((count = await reader.ReadAsync(buffer, ct).ConfigureAwait(false)) != 0)
                output.Write(buffer, 0, count);
            body = output.ToArray();
        }
        return head with { Body = body };
    }

    /// <summary>CONNECT stops exactly after the final header block, leaving tunnel bytes unread.</summary>
    internal static Task<Message> ReadConnectHeadersAsync(Stream stream, CancellationToken ct) =>
        ReadFinalHeadersAsync(new WireReader(stream, MaxProxyHeaderBytes, bufferSize: 1), MaxProxyHeaderBytes, ct);

    private static async Task<Message> ReadFinalHeadersAsync(WireReader reader, int limit, CancellationToken ct)
    {
        int initialRemaining = reader.Remaining;
        for (int count = 0; count <= MaxInformationalResponses; count++)
        {
            string statusLine = Printable(await ReadHeaderLineAsync(reader, initialRemaining, limit, ct).ConfigureAwait(false));
            int status = ParseStatusLine(statusLine);
            StringBuilder text = new(statusLine);
            Dictionary<string, string> fields = new(StringComparer.OrdinalIgnoreCase);
            while (true)
            {
                string line = Printable(await ReadHeaderLineAsync(reader, initialRemaining, limit, ct).ConfigureAwait(false));
                if (line.Length == 0) break;
                text.Append("\r\n").Append(line);

                // Like curl, a line that is no header is skipped, and the first of several redirections is followed.
                if (!TryParseField(line, out string name, out string value)) continue;
                if (!fields.TryAdd(name, value) && !name.Equals("Location", StringComparison.OrdinalIgnoreCase))
                    fields[name] += ", " + value;
            }
            if (status == 101) throw new IOException(Strings.HttpProtocolSwitchingUnsupported);
            if (status >= 200) return new(text.ToString(), status, fields, []);
        }
        throw new IOException(Strings.HttpTooManyInformationalResponses);
    }

    private static async Task<string> ReadHeaderLineAsync(WireReader reader, int initialRemaining, int limit, CancellationToken ct)
    {
        int allowed = limit - (initialRemaining - reader.Remaining);
        if (allowed < 2) throw new IOException(Strings.HttpResponseHeadersExceedSize);
        return await reader.ReadLineAsync(allowed, ct).ConfigureAwait(false);
    }

    /// <summary>Headers are shown in the terminal: control characters must not reach it.</summary>
    private static string Printable(string line) =>
        line.Any(char.IsControl) ? string.Concat(line.Select(c => char.IsControl(c) ? ' ' : c)) : line;

    internal static int ParseStatusLine(string line)
    {
        if (line.Length < 12 || !line.StartsWith("HTTP/1.", StringComparison.Ordinal) || !char.IsAsciiDigit(line[7]) || line[8] != ' '
            || (line.Length > 12 && line[12] != ' ')
            || !int.TryParse(line.AsSpan(9, 3), NumberStyles.None, CultureInfo.InvariantCulture, out int status)
            || status is < 100 or > 599)
            throw new IOException(Strings.HttpInvalidResponseStatusLine);
        return status;
    }

    internal static bool TryParseField(string line, out string name, out string value)
    {
        int colon = line.IndexOf(':');
        name = colon > 0 ? line[..colon] : string.Empty;
        value = colon > 0 ? line[(colon + 1)..].Trim(' ', '\t') : string.Empty;
        return name.Length > 0 && name.All(IsToken) && !value.Any(c => (c < 32 && c != '\t') || c == 127);
    }

    private static bool IsToken(char c) => char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c);

    private static async Task<byte[]> ReadChunksAsync(WireReader reader, CancellationToken ct)
    {
        using MemoryStream output = new();
        byte[] buffer = new byte[16 * 1024];
        while (true)
        {
            // Extensions after the size are optional and none is defined for trackers (RFC 9112, section 7.1.1).
            string size = (await reader.ReadLineAsync(MaxChunkLineBytes, ct).ConfigureAwait(false)).Split(';')[0].Trim();
            if (!ulong.TryParse(size, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong length))
                throw new IOException(Strings.HttpInvalidChunkSize);
            if (length == 0)
            {
                // The body is complete. Trailers carry nothing useful, and some servers close without ending them.
                try { while ((await reader.ReadLineAsync(MaxChunkLineBytes, ct).ConfigureAwait(false)).Length > 0) { } }
                catch (EndOfStreamException) { }
                return output.ToArray();
            }
            if (length > (ulong)reader.Remaining || length > (ulong)(TrackerResponse.MaxBodyBytes - output.Length))
                throw new IOException(Strings.HttpResponseTooLarge);
            int remaining = (int)length;
            while (remaining > 0)
            {
                int take = Math.Min(remaining, buffer.Length);
                await reader.ReadExactlyAsync(buffer.AsMemory(0, take), ct).ConfigureAwait(false);
                output.Write(buffer, 0, take);
                remaining -= take;
            }
            if ((await reader.ReadLineAsync(MaxChunkLineBytes, ct).ConfigureAwait(false)).Length > 0)
                throw new IOException(Strings.HttpChunkDataMissingCrlf);
        }
    }

    private sealed class WireReader(Stream stream, int byteLimit, int bufferSize = 16 * 1024)
    {
        private readonly byte[] buffer = new byte[bufferSize];
        private int start;
        private int end;
        internal int Remaining { get; private set; } = byteLimit;

        /// <summary>Copies what is at hand, or what the next read brings; 0 at the end of the stream.</summary>
        internal async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken ct)
        {
            if (destination.IsEmpty || !await FillAsync(ct).ConfigureAwait(false)) return 0;
            int count = Math.Min(destination.Length, end - start);
            Consume(count);
            buffer.AsMemory(start - count, count).CopyTo(destination);
            return count;
        }

        /// <summary>One byte over the limit is asked for, to tell a body that ends there from a longer one.</summary>
        private async ValueTask<bool> FillAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (start < end) return true;
            start = 0;
            end = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, Remaining + 1)), ct).ConfigureAwait(false);
            return end > 0;
        }

        private void Consume(int count)
        {
            if (count > Remaining) throw new IOException(Strings.HttpResponseExceedsReceiveLimit);
            start += count;
            Remaining -= count;
        }

        internal async ValueTask ReadExactlyAsync(Memory<byte> destination, CancellationToken ct)
        {
            int position = 0;
            while (position < destination.Length)
            {
                int count = await ReadAsync(destination[position..], ct).ConfigureAwait(false);
                if (count == 0) throw new EndOfStreamException(Strings.HttpTruncatedResponseBody);
                position += count;
            }
        }

        /// <summary>A line ends with LF; the CR before it is optional.</summary>
        internal async Task<string> ReadLineAsync(int limit, CancellationToken ct)
        {
            StringBuilder line = new();
            while (true)
            {
                if (!await FillAsync(ct).ConfigureAwait(false)) throw new EndOfStreamException(Strings.HttpTruncatedResponse);
                int length = buffer.AsSpan(start, end - start).IndexOf((byte)'\n');
                bool complete = length >= 0;
                if (!complete) length = end - start;
                if (line.Length + length >= limit) throw new IOException(Strings.HttpResponseLineExceedsSize);
                line.Append(Encoding.Latin1.GetString(buffer, start, length));
                Consume(complete ? length + 1 : length);
                if (complete) return line.ToString().TrimEnd('\r');
            }
        }
    }
}
