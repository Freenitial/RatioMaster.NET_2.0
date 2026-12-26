namespace RatioMaster.BitTorrent;

using RatioMaster.Localization;

/// <summary>What the application needs from a .torrent file, already checked by <see cref="TorrentMetainfo"/>.</summary>
internal sealed class Torrent
{
    /// <summary>The first tracker this application can use, or empty for a torrent without one.</summary>
    internal required string Announce { get; init; }
    internal required string Name { get; init; }

    /// <summary>Bytes of the whole swarm; hybrids include their v1 padding files.</summary>
    internal required long TotalLength { get; init; }

    /// <summary>Pieces of the whole swarm; in v2 every file starts on a piece boundary.</summary>
    internal required int PieceCount { get; init; }

    /// <summary>The 20 bytes trackers and peers use: SHA-1 for v1 and hybrid, the start of the SHA-256 for v2.</summary>
    internal required byte[] InfoHash { get; init; }

    /// <summary>The same in lower-case hexadecimal, to compare or display it.</summary>
    internal string InfoHashText => field ??= Convert.ToHexStringLower(InfoHash);

    /// <summary>The hashes a connecting peer may name: the swarm of a hybrid is reached through both of its versions.</summary>
    internal IReadOnlyList<byte[]> PeerInfoHashes => IsHybrid ? [InfoHash, FullInfoHash[..20]] : [InfoHash];

    /// <summary>The complete hash: SHA-256 (32 bytes) for v2 and hybrid, SHA-1 (20 bytes) for v1.</summary>
    internal required byte[] FullInfoHash { get; init; }

    /// <summary>True when the torrent has a v2 description, hybrids included.</summary>
    internal bool IsV2 { get; init; }
    internal bool IsHybrid { get; init; }

    /// <summary>BEP 27: peers learnt outside the tracker (DHT, PEX, metadata exchange) are not used.</summary>
    internal bool IsPrivate { get; init; }

    /// <summary>The exact bencoded info dictionary: the metadata a client serves to peers (BEP 9).</summary>
    internal ReadOnlyMemory<byte> InfoBytes { get; init; }

    internal static Torrent Parse(byte[] data) => TorrentMetainfo.Parse(data);

    /// <summary>Reads a whole .torrent file; the size limit is checked first, as any file can be picked.</summary>
    internal static byte[] ReadFile(string path)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > TorrentBencodeReader.MaxMetainfoBytes) throw new TorrentException(Strings.TorrentMetainfoTooLarge);
        byte[] data = new byte[stream.Length];
        stream.ReadExactly(data);
        return data;
    }
}
