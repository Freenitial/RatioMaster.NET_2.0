namespace RatioMaster.Services;

internal static class BoundedStream
{
    /// <summary>
    /// Reads a stream to its end, or returns null as soon as it holds more than <paramref name="maximum"/> bytes: its
    /// length may be unknown, or announced wrongly by the other side.
    /// </summary>
    internal static async Task<byte[]?> ReadToEndAsync(this Stream stream, int maximum, CancellationToken cancellationToken = default)
    {
        using MemoryStream content = new();
        byte[] buffer = new byte[16 * 1024];
        int count;
        while ((count = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (content.Length + count > maximum) return null;
            content.Write(buffer.AsSpan(0, count));
        }
        return content.ToArray();
    }
}
