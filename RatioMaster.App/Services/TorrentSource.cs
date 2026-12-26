namespace RatioMaster.Services;

using RatioMaster.BitTorrent;

/// <summary>A .torrent to open: a local path on desktop, or bytes and a display name from Android's picker.</summary>
internal sealed record TorrentSource(string Name, string? Path = null, byte[]? Data = null);

/// <summary>A torrent read from its source, with the private copy that survives the original file; null when unreadable.</summary>
internal sealed record ReadTorrent(TorrentSource Source, Torrent? Torrent, string? Copy)
{
    internal static ReadTorrent From(TorrentSource source)
    {
        try
        {
            byte[] data = source.Data ?? Torrent.ReadFile(source.Path!);
            return new(source, Torrent.Parse(data), TorrentCache.Store(data));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or TorrentException or ArgumentException)
        {
            return new(source, null, null);
        }
    }
}
