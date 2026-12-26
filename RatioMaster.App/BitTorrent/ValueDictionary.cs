namespace RatioMaster.BitTorrent;

using RatioMaster.Localization;

internal sealed class ValueDictionary : IBEncodeValue
{
    private static readonly ValueString Missing = new(string.Empty);
    private readonly Dictionary<string, IBEncodeValue> dict = new(StringComparer.Ordinal);

    /// <summary>Adds an entry read from a source; a repeated key keeps its first value, as in real clients.</summary>
    internal void Add(string key, IBEncodeValue value) => dict.TryAdd(key, value);

    internal bool Contains(string key) => dict.ContainsKey(key);

    /// <summary>Preserves insertion order. Info hashes use the original source bytes, never this encoding.</summary>
    public byte[] Encode()
    {
        List<byte> bytes = [(byte)'d'];
        foreach ((string key, IBEncodeValue value) in dict)
        {
            bytes.AddRange(new ValueString(key).Encode());
            bytes.AddRange(value.Encode());
        }

        bytes.Add((byte)'e');
        return bytes.ToArray();
    }

    internal void Parse(Stream s)
    {
        for (byte b = BEncode.ReadByteChecked(s); b != (byte)'e'; b = BEncode.ReadByteChecked(s))
        {
            if (b < (byte)'0' || b > (byte)'9') throw new TorrentException(Strings.BencodeKeyExpectedString);
            ValueString key = new();
            BEncode.CountNode();
            key.Parse(s, b);
            Add(key.String, BEncode.Parse(s));
        }
    }

    internal void SetStringValue(string key, string value) => this[key] = new ValueString(value);

    /// <summary>A missing key reads as an empty string.</summary>
    internal IBEncodeValue this[string key]
    {
        get => dict.TryGetValue(key, out IBEncodeValue? value) ? value : Missing;
        set => dict[key] = value;
    }

    internal IReadOnlyCollection<string> Keys => dict.Keys;
}
