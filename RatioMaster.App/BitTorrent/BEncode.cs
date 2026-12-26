namespace RatioMaster.BitTorrent;

using System.Collections;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using RatioMaster.Localization;

/// <summary>A bencoded value (dictionary, list, string or integer).</summary>
internal interface IBEncodeValue
{
    byte[] Encode();
}

/// <summary>Data that is not valid bencode, or not a torrent; the message is shown to the user.</summary>
internal sealed class TorrentException(string message) : Exception(message);

internal sealed class ValueList : IBEncodeValue, IEnumerable
{
    internal readonly Collection<IBEncodeValue> values = [];

    public IEnumerator GetEnumerator() => values.GetEnumerator();

    internal void Parse(Stream s)
    {
        byte current = BEncode.ReadByteChecked(s);
        while ((char)current != 'e')
        {
            values.Add(BEncode.Parse(s, current));
            current = BEncode.ReadByteChecked(s);
        }
    }

    internal void Add(IBEncodeValue value) => values.Add(value);

    internal IBEncodeValue this[int index]
    {
        get => values[index];
        set => values[index] = value;
    }

    public byte[] Encode()
    {
        List<byte> bytes = [(byte)'l'];
        foreach (IBEncodeValue member in values) bytes.AddRange(member.Encode());
        bytes.Add((byte)'e');
        return bytes.ToArray();
    }
}

/// <summary>
/// A byte string. Its text form is only built when asked for: most of them are hashes, sizes or names that are
/// never displayed. Latin-1 maps each byte to one character, so binary payloads survive the round trip.
/// </summary>
internal sealed class ValueString : IBEncodeValue
{
    private string? text;
    private byte[] data = [];

    internal ValueString()
    {
    }

    internal ValueString(string value)
    {
        text = value;
        data = Encoding.Latin1.GetBytes(value);
    }

    internal ValueString(byte[] bytes) => data = bytes;

    internal int Length => data.Length;

    internal byte[] Bytes => data;

    internal string String => text ??= Encoding.Latin1.GetString(data);

    public byte[] Encode()
    {
        byte[] prefix = Encoding.ASCII.GetBytes(data.Length.ToString(CultureInfo.InvariantCulture) + ":");
        byte[] result = new byte[prefix.Length + data.Length];
        Buffer.BlockCopy(prefix, 0, result, 0, prefix.Length);
        Buffer.BlockCopy(data, 0, result, prefix.Length, data.Length);
        return result;
    }

    internal void Parse(Stream s, byte firstByte)
    {
        if (firstByte < (byte)'0' || firstByte > (byte)'9') throw new TorrentException(Strings.BencodeInvalidStringLength);
        int length = firstByte - '0';
        byte current;
        while ((current = BEncode.ReadByteChecked(s)) != (byte)':')
        {
            if (current < (byte)'0' || current > (byte)'9'
                || length > (BEncode.MaxStringBytes - (current - '0')) / 10)
                throw new TorrentException(Strings.BencodeInvalidExcessiveStringLength);
            length = checked(length * 10 + current - '0');
        }
        if (length > BEncode.MaxStringBytes || (s.CanSeek && length > s.Length - s.Position))
            throw new TorrentException(Strings.BencodeTruncatedExcessiveBencodedString);
        data = new byte[length];
        text = null;
        ReadExact(s, data, length);
    }

    private static void ReadExact(Stream s, byte[] buffer, int length)
    {
        int read = 0;
        while (read < length)
        {
            int n = s.Read(buffer, read, length - read);
            if (n <= 0) throw new TorrentException(Strings.TorrentTruncatedBencodedString);

            read += n;
        }
    }
}

/// <summary>An integer, kept as written: a value nobody reads may be out of range without spoiling the rest.</summary>
internal sealed class ValueNumber : IBEncodeValue
{
    internal ValueNumber()
    {
    }

    internal ValueNumber(long number) => String = number.ToString(CultureInfo.InvariantCulture);

    internal string String { get; init; } = "0";

    /// <summary>The value, or the nearest one that fits: it often comes from a peer, which may send anything.</summary>
    internal long Integer => long.TryParse(String, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long number)
        ? number : String.StartsWith('-') ? long.MinValue : long.MaxValue;

    public byte[] Encode() => Encoding.ASCII.GetBytes("i" + String + "e");
}

internal static class BEncode
{
    internal const int MaxStringBytes = 8 * 1024 * 1024;
    internal const int MaxNodes = 262144;
    private const int MaxIntegerCharacters = 32;
    [ThreadStatic] private static int nesting;
    [ThreadStatic] private static int nodes;

    // EOF is distinct from every byte value and must terminate an incomplete bencoded value.
    internal static byte ReadByteChecked(Stream s)
    {
        int b = s.ReadByte();
        if (b < 0) throw new TorrentException(Strings.BencodeTruncated);

        return (byte)b;
    }

    internal static IBEncodeValue Parse(Stream d) => Parse(d, ReadByteChecked(d));

    internal static string? String(IBEncodeValue v) => v switch
    {
        ValueString s => s.String,
        ValueNumber n => n.String,
        _ => null,
    };

    internal static IBEncodeValue Parse(Stream d, byte firstByte)
    {
        if (nesting == 0) nodes = 0;
        if (++nesting > 64) { nesting--; throw new TorrentException(Strings.BencodeDataNestedTooDeeply); }
        try
        {
            CountNode();
            switch (firstByte)
            {
                case (byte)'d':
                    ValueDictionary dictionary = new();
                    dictionary.Parse(d);
                    return dictionary;
                case (byte)'l':
                    ValueList list = new();
                    list.Parse(d);
                    return list;
                case (byte)'i':
                    return ReadNumber(d);
                default:
                    ValueString text = new();
                    text.Parse(d, firstByte);
                    return text;
            }
        }
        finally { nesting--; }
    }

    private static ValueNumber ReadNumber(Stream s)
    {
        StringBuilder digits = new();
        for (char current = (char)ReadByteChecked(s); current != 'e'; current = (char)ReadByteChecked(s))
        {
            if (digits.Length >= MaxIntegerCharacters || (!char.IsAsciiDigit(current) && (current != '-' || digits.Length != 0)))
                throw new TorrentException(Strings.BencodeInvalidBencodedInteger);
            digits.Append(current);
        }

        string text = digits.ToString();
        return text is "" or "-" ? throw new TorrentException(Strings.BencodeInvalidBencodedInteger) : new ValueNumber { String = text };
    }

    internal static void CountNode()
    {
        if (++nodes > MaxNodes) throw new TorrentException(Strings.BencodeDataExceedsNodeLimit);
    }
}
