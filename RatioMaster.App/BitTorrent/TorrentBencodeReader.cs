namespace RatioMaster.BitTorrent;

using System.Text;
using RatioMaster.Localization;

/// <summary>
/// Bounded metainfo decoding with the exact source offsets the info hashes need. As lenient as libtorrent about what
/// old or careless tools write (unsorted or repeated keys, leading zeros, bytes after the end): such torrents work
/// in every client, and the info hash is computed from the original bytes whatever their order.
/// </summary>
internal sealed class TorrentBencodeReader
{
    internal const int MaxMetainfoBytes = 64 * 1024 * 1024;

    // libtorrent load_torrent_limits: max_decode_depth and max_decode_tokens, enough for hundreds of thousands of files.
    internal const int MaxDepth = 100;
    internal const int MaxNodes = 3000000;

    private readonly byte[] source;
    private int position;
    private int nodes;
    private int infoStart = -1;
    private int infoLength;

    private TorrentBencodeReader(byte[] source) => this.source = source;

    /// <summary>Decodes a .torrent file; <paramref name="info"/> receives its info dictionary exactly as written.</summary>
    internal static ValueDictionary Read(byte[] source, out ReadOnlyMemory<byte> info)
    {
        if (source.Length > MaxMetainfoBytes) throw new TorrentException(Strings.TorrentMetainfoTooLarge);
        TorrentBencodeReader reader = new(source);
        if (reader.ReadValue(0) is not ValueDictionary root || reader.infoStart < 0 || root["info"] is not ValueDictionary)
        {
            throw new TorrentException(Strings.TorrentInfoDictionaryMissingInvalid);
        }

        // A copy: a session keeps the info dictionary, not the piece layers and the rest of the file.
        info = source.AsMemory(reader.infoStart, reader.infoLength).ToArray();
        return root;
    }

    private IBEncodeValue ReadValue(int depth)
    {
        CountNode();
        if (depth > MaxDepth) throw new TorrentException(Strings.TorrentBencodingNestingExceedsDepthLimit);

        byte token = Peek();
        switch (token)
        {
            case (byte)'d':
                return ReadDictionary(depth);
            case (byte)'l':
                position++;
                ValueList list = new();
                while (Peek() != (byte)'e')
                {
                    list.Add(ReadValue(depth + 1));
                }

                position++;
                return list;
            case (byte)'i':
                return ReadInteger();
            default:
                (int start, int length) = ReadStringRange();
                return new ValueString(source.AsSpan(start, length).ToArray());
        }
    }

    private ValueDictionary ReadDictionary(int depth)
    {
        position++;
        ValueDictionary dictionary = new();
        while (Peek() != (byte)'e')
        {
            CountNode();
            (int start, int length) = ReadStringRange();
            string key = KeyText(source.AsSpan(start, length));
            int valueStart = position;
            IBEncodeValue value = ReadValue(depth + 1);
            if (depth == 0 && infoStart < 0 && key == "info")
            {
                infoStart = valueStart;
                infoLength = position - valueStart;
            }

            dictionary.Add(key, value);
        }

        position++;
        return dictionary;
    }

    /// <summary>The keys repeated for every file of a torrent share one string.</summary>
    private static string KeyText(ReadOnlySpan<byte> key) =>
        key.SequenceEqual("length"u8) ? "length"
        : key.SequenceEqual("path"u8) ? "path"
        : key.SequenceEqual("path.utf-8"u8) ? "path.utf-8"
        : key.SequenceEqual("attr"u8) ? "attr"
        : key.SequenceEqual("pieces root"u8) ? "pieces root"
        : Encoding.Latin1.GetString(key);

    private ValueNumber ReadInteger()
    {
        int start = ++position;
        if (Peek() == (byte)'-') position++;
        int digits = position;
        while (Peek() != (byte)'e')
        {
            if (!char.IsAsciiDigit((char)source[position])) throw new TorrentException(Strings.TorrentInvalidOversizedBencodedInteger);
            position++;
        }

        if (position == digits) throw new TorrentException(Strings.TorrentInvalidOversizedBencodedInteger);
        return new ValueNumber { String = Encoding.ASCII.GetString(source, start, position++ - start) };
    }

    private (int Start, int Length) ReadStringRange()
    {
        int digits = 0;
        int length = 0;
        while (Peek() != (byte)':')
        {
            byte digit = source[position++];
            if (digit < (byte)'0' || digit > (byte)'9' || ++digits > 8) throw new TorrentException(Strings.TorrentInvalidBencodedStringLength);

            length = length * 10 + digit - (byte)'0';
            if (length > MaxMetainfoBytes) throw new TorrentException(Strings.TorrentBencodedStringExceedsMetainfoSize);
        }

        if (digits == 0) throw new TorrentException(Strings.TorrentInvalidBencodedStringLength);

        position++;
        if (length > source.Length - position) throw new TorrentException(Strings.TorrentTruncatedBencodedString);

        int start = position;
        position += length;
        return (start, length);
    }

    private byte Peek()
    {
        if (position == source.Length) throw new TorrentException(Strings.TorrentUnexpectedEndBencodedData);

        return source[position];
    }

    private void CountNode()
    {
        if (++nodes > MaxNodes) throw new TorrentException(Strings.TorrentBencodingExceedsNodeLimit);
    }
}
