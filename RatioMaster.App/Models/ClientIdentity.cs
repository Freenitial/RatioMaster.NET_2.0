namespace RatioMaster.Models;

using System.Security.Cryptography;
using System.Text;

/// <summary>
/// Generates and checks the random part of peer IDs, by the rules of each client. One character stands for one byte
/// (Latin-1).
/// </summary>
internal static class ClientIdentity
{
    internal const string LibtorrentAlphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz-_.!~*()";
    internal const string Base36 = "0123456789abcdefghijklmnopqrstuvwxyz";
    private const int PeerIdLength = 20;
    private const int UTorrentCheckLength = 2;

    /// <summary>Uniformly random bytes between two bounds, both possible.</summary>
    internal static string RandomBytes(int length, byte minimum, byte maximum) => string.Create(length, (minimum, maximum), static (output, bounds) =>
    {
        foreach (ref char value in output) value = (char)RandomNumberGenerator.GetInt32(bounds.minimum, bounds.maximum + 1);
    });

    /// <summary>Transmission draws each digit from a random byte modulo 36; the last one makes their sum a multiple of 36.</summary>
    internal static string TransmissionTail()
    {
        Span<byte> random = stackalloc byte[11];
        RandomNumberGenerator.Fill(random);
        Span<char> output = stackalloc char[12];
        int total = 0;
        for (int index = 0; index < random.Length; index++)
        {
            int digit = random[index] % Base36.Length;
            total += digit;
            output[index] = Base36[digit];
        }
        output[^1] = Base36[(Base36.Length - total % Base36.Length) % Base36.Length];
        return new string(output);
    }

    internal static bool HasTransmissionChecksum(string peerId)
    {
        if (peerId.Length != PeerIdLength) return false;
        int total = 0;
        foreach (char value in peerId.AsSpan(8))
        {
            int digit = Base36.IndexOf(value);
            if (digit < 0) return false;
            total += digit;
        }
        return total % Base36.Length == 0;
    }

    /// <summary>What follows <paramref name="prefix"/> in a µTorrent peer ID: random bytes, then two check bytes.</summary>
    internal static string UTorrentTail(string prefix, byte minimum, byte maximum)
    {
        string random = RandomBytes(PeerIdLength - UTorrentCheckLength - prefix.Length, minimum, maximum);
        return random + UTorrentCheckBytes(prefix + random);
    }

    internal static bool HasUTorrentChecksum(string peerId) => peerId.Length == PeerIdLength && peerId.All(value => value <= byte.MaxValue)
        && UTorrentCheckBytes(peerId[..^UTorrentCheckLength]) == peerId[^UTorrentCheckLength..];

    /// <summary>µTorrent ends its peer ID with the first two bytes of the SHA-1 of the eighteen bytes before them.</summary>
    internal static string UTorrentCheckBytes(string firstEighteen) =>
        Encoding.Latin1.GetString(SHA1.HashData(Encoding.Latin1.GetBytes(firstEighteen)).AsSpan(0, UTorrentCheckLength));
}
