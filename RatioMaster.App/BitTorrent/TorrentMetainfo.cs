namespace RatioMaster.BitTorrent;

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Unicode;
using RatioMaster.Localization;

/// <summary>
/// BEP 3 and BEP 52 metainfo, checked where a mistake would change what is announced: the info hash, the size and the
/// number of pieces. Everything a real client tolerates is tolerated here (file names in any encoding, symbolic links,
/// repeated paths, odd tracker lists). Sizes fit signed engine counters and piece indexes fit Int32.
/// References: https://www.bittorrent.org/beps/bep_0003.html and https://www.bittorrent.org/beps/bep_0052.html.
/// </summary>
internal static class TorrentMetainfo
{
    private const int MaxTotalPathBytes = 64 * 1024 * 1024;
    private const int MaxNameLength = 255;

    private sealed record FileEntry(string Path, ulong Length, bool Padding, byte[]? Root = null);

    /// <summary>One of the two descriptions a torrent may give of its content; a hybrid gives both.</summary>
    private readonly record struct Content(ulong Length, int Pieces, List<FileEntry> Files);

    internal static Torrent Parse(byte[] data)
    {
        ValueDictionary root = TorrentBencodeReader.Read(data, out ReadOnlyMemory<byte> infoBytes);
        ValueDictionary info = Required<ValueDictionary>(root, "info");
        ulong pieceLength = Nonnegative(info, "piece length");
        if (pieceLength == 0) throw new TorrentException(Strings.TorrentPieceLengthPositive);
        ulong version = info.Contains("meta version") ? Nonnegative(info, "meta version") : 1;
        if (version > 2) throw new TorrentException(Strings.TorrentUnsupportedMetainfoVersion);
        bool isV2 = version == 2;
        if (!isV2 && info.Contains("file tree")) throw new TorrentException(Strings.TorrentV2StructuresRequireMetaVersion);
        bool hasV1 = !isV2 || info.Contains("pieces") || info.Contains("length") || info.Contains("files");
        Content v1 = hasV1 ? ReadV1(info, pieceLength, keepFiles: isV2) : default;
        Content v2 = isV2 ? ReadV2(root, info, pieceLength, keepPaths: hasV1) : default;
        if (isV2 && hasV1)
        {
            ValidateHybrid(v1.Files, v2.Files, pieceLength);
            if (v1.Pieces != v2.Pieces) throw new TorrentException(Strings.TorrentHybridPieceCountMismatch);
        }

        byte[] sha1 = SHA1.HashData(infoBytes.Span), sha256 = SHA256.HashData(infoBytes.Span);
        Content swarm = hasV1 ? v1 : v2;
        return new Torrent
        {
            TotalLength = (long)swarm.Length,
            PieceCount = swarm.Pieces,
            InfoHash = hasV1 ? sha1 : sha256[..20],
            FullInfoHash = isV2 ? sha256 : sha1,
            IsV2 = isV2,
            IsHybrid = isV2 && hasV1,
            Name = ReadName(info, sha1),
            Announce = ReadAnnounce(root),
            IsPrivate = info["private"] is ValueNumber flag && flag.String.AsSpan().ContainsAnyInRange('1', '9'),
            InfoBytes = infoBytes,
        };
    }

    private static Content ReadV1(ValueDictionary info, ulong pieceLength, bool keepFiles)
    {
        List<FileEntry> files = [];
        ulong length = ReadV1Files(info, keepFiles ? files : null);
        ulong count = PiecesFor(length, pieceLength);
        ValueString hashes = Required<ValueString>(info, "pieces");
        if (hashes.Length % 20 != 0 || (ulong)(hashes.Length / 20) != count) throw new TorrentException(Strings.TorrentV1PiecesLength);
        return new(length, PieceIndexCount(count), files);
    }

    private static Content ReadV2(ValueDictionary root, ValueDictionary info, ulong pieceLength, bool keepPaths)
    {
        if (pieceLength < 16384 || !ulong.IsPow2(pieceLength)) throw new TorrentException(Strings.TorrentV2PieceLengthPowerTwo);
        List<FileEntry> files = [];
        int pathBytes = 0;
        ReadV2Tree(Required<ValueDictionary>(info, "file tree"), string.Empty, 0, files, keepPaths, ref pathBytes);
        if (files.Count == 0) throw new TorrentException(Strings.TorrentFileTreeContainLeastFile);

        ulong length = 0, count = 0;
        Dictionary<string, int> layers = new(StringComparer.Ordinal);
        foreach (FileEntry file in files)
        {
            length = AddLength(length, file.Length);
            int pieces = PieceIndexCount(PiecesFor(file.Length, pieceLength));
            count += (ulong)pieces;
            PieceIndexCount(count);

            // Files with the same content share one layer; a file of a single piece has none.
            if (file.Length <= pieceLength) continue;
            string layer = Encoding.Latin1.GetString(file.Root!);
            if (layers.TryGetValue(layer, out int prior) && prior != pieces) throw new TorrentException(Strings.TorrentFilesSharingPiecesRootRequire);
            layers[layer] = pieces;
        }

        ValidateLayers(root, layers, pieceLength);
        return new(length, PieceIndexCount(count), files);
    }

    /// <summary>Returns the total size; the entries are only collected to compare a hybrid with its v2 file tree.</summary>
    private static ulong ReadV1Files(ValueDictionary info, List<FileEntry>? entries)
    {
        if (!info.Contains("files"))
        {
            if (!info.Contains("length")) throw new TorrentException(Strings.TorrentV1InfoContainExactlyLength);
            ulong length = Nonnegative(info, "length");
            entries?.Add(new FileEntry(Required<ValueString>(info, "name").String, length, false));
            return length;
        }

        ValueList files = Required<ValueList>(info, "files");
        if (files.values.Count == 0) throw new TorrentException(Strings.TorrentV1FilesListContainPayload);
        ulong total = 0;
        int pathBytes = 0;
        foreach (IBEncodeValue value in files)
        {
            if (value is not ValueDictionary file) throw new TorrentException(Strings.TorrentV1FilesEntryDictionary);
            ulong length = FileLength(file);
            total = AddLength(total, length);
            if (entries is null) continue;
            string path = ReadPath(Required<ValueList>(file, "path"));
            AccountPath(path, ref pathBytes);
            entries.Add(new FileEntry(path, length, HasAttribute(file, 'p')));
        }

        return total;
    }

    /// <summary>A symbolic link occupies no bytes in the pieces, whatever length it declares (BEP 47).</summary>
    private static ulong FileLength(ValueDictionary file) =>
        HasAttribute(file, 'l') ? 0 : Nonnegative(file, "length");

    private static bool HasAttribute(ValueDictionary file, char attribute) =>
        file["attr"] is ValueString attributes && attributes.String.Contains(attribute);

    private static void ReadV2Tree(ValueDictionary tree, string path, int depth,
        List<FileEntry> files, bool keepPaths, ref int pathBytes)
    {
        if (depth > TorrentBencodeReader.MaxDepth || tree.Keys.Count == 0)
        {
            throw new TorrentException(Strings.TorrentInvalidExcessivelyNestedFileTree);
        }

        if (tree.Contains(string.Empty))
        {
            if (depth == 0 || tree.Keys.Count != 1) throw new TorrentException(Strings.TorrentFileTreeLeafNeedsFilename);

            ValueDictionary properties = Required<ValueDictionary>(tree, string.Empty);
            if (HasAttribute(properties, 'p')) throw new TorrentException(Strings.TorrentV2PaddingFile);

            ulong length = FileLength(properties);
            byte[]? piecesRoot = null;
            if (length != 0)
            {
                piecesRoot = Required<ValueString>(properties, "pieces root").Bytes;
                if (piecesRoot.Length != 32) throw new TorrentException(Strings.TorrentV2PiecesRootLength);
            }

            AccountPath(path, ref pathBytes);
            files.Add(new FileEntry(path, length, false, piecesRoot));
            return;
        }

        foreach (string key in tree.Keys.Order(StringComparer.Ordinal))
        {
            string childPath = !keepPaths ? string.Empty : depth == 0 ? key : path + "/" + key;
            ReadV2Tree(Required<ValueDictionary>(tree, key), childPath, depth + 1, files, keepPaths, ref pathBytes);
        }
    }

    /// <summary>Only files with content have to agree: empty files and links may be described differently.</summary>
    private static void ValidateHybrid(List<FileEntry> v1, List<FileEntry> v2, ulong pieceLength)
    {
        List<FileEntry> expected = v2.FindAll(file => file.Length != 0);
        ulong offset = 0;
        int index = 0;
        foreach (FileEntry file in v1)
        {
            if (file.Length == 0) continue;
            if (file.Padding)
            {
                ulong remainder = offset % pieceLength;
                if (remainder == 0 || file.Length != pieceLength - remainder)
                {
                    throw new TorrentException(Strings.TorrentHybridPaddingFillExactlyRemainder);
                }
            }
            else
            {
                if (index == expected.Count || file.Path != expected[index].Path || file.Length != expected[index].Length)
                {
                    throw new TorrentException(Strings.TorrentHybridFilePathsLengthsOrder);
                }

                if (offset % pieceLength != 0) throw new TorrentException(Strings.TorrentNonemptyHybridFileBeginPiece);

                index++;
            }

            offset = AddLength(offset, file.Length);
        }

        if (index != expected.Count) throw new TorrentException(Strings.TorrentHybridV1DescriptionMissingV2);
    }

    private static void ValidateLayers(ValueDictionary root, Dictionary<string, int> expected, ulong pieceLength)
    {
        // Like a magnet link, a torrent without its piece layers still joins the swarm; present, they must be right.
        if (!root.Contains("piece layers")) return;

        ValueDictionary layers = Required<ValueDictionary>(root, "piece layers");
        if (layers.Keys.Count != expected.Count) throw new TorrentException(Strings.TorrentPieceLayersMatchExactlyFiles);

        foreach (string key in layers.Keys)
        {
            if (key.Length != 32 || !expected.TryGetValue(key, out int pieces))
            {
                throw new TorrentException(Strings.TorrentPieceLayerHasUnreferencedInvalid);
            }

            byte[] hashes = Required<ValueString>(layers, key).Bytes;
            if (hashes.Length % 32 != 0 || hashes.Length / 32 != pieces) throw new TorrentException(Strings.TorrentPieceLayerLength);

            if (!TorrentMerkle.ComputeRoot(hashes, pieceLength).AsSpan()
                .SequenceEqual(Encoding.Latin1.GetBytes(key)))
            {
                throw new TorrentException(Strings.TorrentPieceLayerRootMismatch);
            }
        }
    }

    private static string ReadPath(ValueList components)
    {
        if (components.values.Count == 0) throw new TorrentException(Strings.TorrentFilePathsContainLeastComponent);

        StringBuilder path = new();
        foreach (IBEncodeValue component in components)
        {
            if (component is not ValueString text) throw new TorrentException(Strings.TorrentFilePathComponentsStrings);

            if (path.Length != 0)
            {
                path.Append('/');
            }

            path.Append(text.String);
        }

        return path.ToString();
    }

    /// <summary>The displayed name: a torrent without one is still valid and shows its hash instead.</summary>
    private static string ReadName(ValueDictionary info, byte[] sha1)
    {
        string name = Text(info, "name.utf-8");
        if (name.Length == 0) name = Text(info, "name");
        if (name.Length > MaxNameLength) name = name[..(char.IsHighSurrogate(name[MaxNameLength - 1]) ? MaxNameLength - 1 : MaxNameLength)] + "…";
        return name.Length > 0 ? name : Convert.ToHexStringLower(sha1);
    }

    /// <summary>A text field on one line: UTF-8, or one character per byte when the torrent uses another encoding.</summary>
    private static string Text(ValueDictionary dictionary, string key) =>
        Text(dictionary[key]);

    private static string Text(IBEncodeValue value)
    {
        if (value is not ValueString text) return string.Empty;
        string decoded = Utf8.IsValid(text.Bytes) ? Encoding.UTF8.GetString(text.Bytes) : text.String;
        return string.Concat(decoded.Where(character => !char.IsControl(character))).Trim();
    }

    private static void AccountPath(string path, ref int used)
    {
        if (path.Length > MaxTotalPathBytes - used) throw new TorrentException(Strings.TorrentPathsTooLarge);

        used += path.Length;
    }

    /// <summary>The first tracker this application can contact, else the first one named (WebTorrent's wss, i2p…).</summary>
    private static string ReadAnnounce(ValueDictionary root)
    {
        string fallback = string.Empty;
        foreach (string url in TrackerUrls(root))
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.Scheme is "http" or "https" or "udp") return url;
            if (fallback.Length == 0) fallback = url;
        }

        return fallback;
    }

    /// <summary>The announce URL then the announce-list tiers (BEP 12), including lists written without tiers.</summary>
    private static IEnumerable<string> TrackerUrls(ValueDictionary root)
    {
        List<IBEncodeValue> values = [root["announce"]];
        if (root["announce-list"] is ValueList tiers)
        {
            foreach (IBEncodeValue tier in tiers) values.AddRange(tier is ValueList urls ? urls.values : [tier]);
        }

        return values.Select(Text).Where(url => url.Length > 0);
    }

    private static T Required<T>(ValueDictionary dictionary, string key) where T : class, IBEncodeValue
    {
        if (!dictionary.Contains(key) || dictionary[key] is not T value) throw new TorrentException(Strings.TorrentMissingField(key));

        return value;
    }

    private static ulong Nonnegative(ValueDictionary dictionary, string key)
    {
        string text = Required<ValueNumber>(dictionary, key).String;
        if (!long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long value))
        {
            throw new TorrentException(Strings.TorrentIntegerOutOfRange);
        }

        if (value < 0) throw new TorrentException(Strings.TorrentNegativeField(key));

        return (ulong)value;
    }

    private static ulong AddLength(ulong total, ulong length)
    {
        if (length > (ulong)long.MaxValue - total) throw new TorrentException(Strings.TorrentLengthTooLarge);

        return total + length;
    }

    private static ulong PiecesFor(ulong length, ulong pieceLength) =>
        length / pieceLength + (length % pieceLength == 0 ? 0UL : 1UL);

    private static int PieceIndexCount(ulong count)
    {
        if (count > int.MaxValue - 7) throw new TorrentException(Strings.TorrentPieceCountExceedsSupportedWire);

        return (int)count;
    }
}
