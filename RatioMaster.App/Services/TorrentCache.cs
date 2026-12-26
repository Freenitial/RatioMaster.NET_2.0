namespace RatioMaster.Services;

using System.Security.Cryptography;

/// <summary>
/// Private copies of the opened .torrent files. A tab comes back after its original file was moved or deleted, and
/// on Android, where a picked document has no path that could be opened again.
/// </summary>
internal static class TorrentCache
{
    private const string Extension = ".torrent";
    private const int MaximumCopies = 200;

    // How many tabs use each copy: pruning works on the whole directory and must spare those of open tabs.
    private static readonly Dictionary<string, int> InUse = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Per user, and private to the application on Android. Tests use a directory of their own.</summary>
    internal static string Location { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) is { Length: > 0 } data ? data : Path.GetTempPath(),
        "RatioMaster.NET", "torrents");

    /// <summary>
    /// Writes a copy and returns its path, or null when it could not be written: the session still runs, but its
    /// torrent has to be picked again after a restart. A copy is named after its content, so two torrents of the same
    /// file name never replace each other and the same one is stored once.
    /// </summary>
    internal static string? Store(byte[] data)
    {
        string? temporary = null;
        try
        {
            Directory.CreateDirectory(Location);
            byte[] digest = SHA256.HashData(data);
            string copy = Path.Combine(Location, Convert.ToHexString(digest) + Extension);
            if (IsIntact(copy, data.Length, digest))
            {
                Touch(copy);
                return copy;
            }
            temporary = copy + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(temporary, data);
            File.Move(temporary, copy, overwrite: true);
            return copy;
        }
        catch (Exception error) when (IsFileError(error)) { return null; }
        finally { if (temporary is not null) TryDelete(temporary); }
    }

    /// <summary>A tab replaces the copy it uses with another one; null stands for none.</summary>
    internal static void Exchange(string? released, string? used)
    {
        lock (InUse)
        {
            if (!string.IsNullOrEmpty(used)) InUse[used] = InUse.GetValueOrDefault(used) + 1;
            if (string.IsNullOrEmpty(released) || !InUse.TryGetValue(released, out int count)) return;
            if (count > 1) InUse[released] = count - 1;
            else InUse.Remove(released);
        }
    }

    /// <summary>Deletes the oldest copies beyond the limit, except those an open tab uses.</summary>
    internal static void Prune()
    {
        try
        {
            DirectoryInfo directory = new(Location);
            if (!directory.Exists) return;
            FileInfo[] copies = directory.GetFiles("*" + Extension);
            if (copies.Length <= MaximumCopies) return;
            HashSet<string> kept;
            lock (InUse) kept = new(InUse.Keys, InUse.Comparer);
            foreach (FileInfo copy in copies.OrderByDescending(copy => copy.LastWriteTimeUtc).Skip(MaximumCopies))
                if (!kept.Contains(copy.FullName)) TryDelete(copy.FullName);
        }
        catch (Exception error) when (IsFileError(error)) { }
    }

    private static bool IsIntact(string path, int length, byte[] digest)
    {
        if (!File.Exists(path)) return false;
        using FileStream existing = File.OpenRead(path);
        return existing.Length == length && SHA256.HashData(existing).AsSpan().SequenceEqual(digest);
    }

    /// <summary>The date orders the pruning: a copy used again counts as recent.</summary>
    private static void Touch(string path)
    {
        try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); }
        catch (Exception error) when (IsFileError(error)) { }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (IsFileError(error)) { }
    }

    private static bool IsFileError(Exception error) => error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}
