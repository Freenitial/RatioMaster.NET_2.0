namespace RatioMaster.Engine;

using System.Text;
using System.Text.Unicode;
using RatioMaster.Localization;

/// <summary>The tracker answered, and refused: its own words are the message.</summary>
internal sealed class TrackerRejectedException(string message) : IOException(message.Length == 0 ? Strings.TrackerRejectedEmpty : message)
{
    internal TrackerRejectedException(ReadOnlySpan<byte> message) : this(TrackerText.Read(message)) { }
}

/// <summary>Text written by a tracker, over HTTP or UDP.</summary>
internal static class TrackerText
{
    private const int MaximumBytes = 4096;

    /// <summary>One bounded line without control characters. Most trackers send UTF-8, some a single-byte encoding.</summary>
    internal static string Read(ReadOnlySpan<byte> bytes)
    {
        Encoding source = Utf8.IsValid(bytes) ? Encoding.UTF8 : Encoding.Latin1;
        bool truncated = bytes.Length > MaximumBytes;
        string text = source.GetString(truncated ? bytes[..MaximumBytes] : bytes);
        string line = string.Create(text.Length, text, static (output, input) =>
        {
            for (int index = 0; index < output.Length; index++) output[index] = char.IsControl(input[index]) ? ' ' : input[index];
        });
        return line.Trim().TrimEnd('\uFFFD') + (truncated ? "…" : string.Empty);
    }
}
