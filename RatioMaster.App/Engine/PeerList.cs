namespace RatioMaster.Engine;

using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Text;
using RatioMaster.BitTorrent;
using RatioMaster.Services;

/// <summary>Reads the peers of a tracker response, in its compact (BEP 7, BEP 23) and dictionary forms.</summary>
internal static class PeerList
{
    internal const int IPv4Bytes = 4, IPv6Bytes = 16;
    private const int PortBytes = 2;
    private const int MaximumShown = 5;

    /// <summary>The number of peers followed by the first ones, for the log.</summary>
    internal static string FormatCompact(ReadOnlySpan<byte> peers, int addressBytes)
    {
        int stride = addressBytes + PortBytes;
        int count = peers.Length / stride;
        StringBuilder result = Prefix(count);
        for (int index = 0; index < Math.Min(count, MaximumShown); index++)
        {
            ReadOnlySpan<byte> peer = peers.Slice(index * stride, stride);
            result.Append(new IPEndPoint(new IPAddress(peer[..addressBytes]), BinaryPrimitives.ReadUInt16BigEndian(peer[addressBytes..]))).Append(';');
        }
        return result.ToString();
    }

    internal static string FormatDictionary(ValueList peers)
    {
        StringBuilder result = Prefix(peers.values.OfType<ValueDictionary>().Count());
        foreach (ValueDictionary peer in peers.values.OfType<ValueDictionary>().Take(MaximumShown))
        {
            // The address may also be a name.
            string address = peer["ip"] is ValueString text ? TrackerText.Read(text.Bytes) : string.Empty;
            string port = peer["port"] is ValueNumber number ? number.String : "0";
            result.Append(IPAddress.TryParse(address, out IPAddress? ip) && ushort.TryParse(port, out ushort value)
                ? new IPEndPoint(ip, value).ToString() : address + ":" + port);
            if (peer["peer id"] is ValueString { Length: > 0 } id) result.Append("(PeerID=").Append(PeerIdentityText.Format(id.String)).Append(')');
            result.Append(';');
        }
        return result.ToString();
    }

    /// <summary>
    /// The peers of a response other than this session, which some trackers return as well: recognised by its
    /// peer ID, or in the compact form, which has none, by its port.
    /// </summary>
    internal static int CountOthers(ValueDictionary response, ushort ownPort, string ownPeerId)
    {
        int count = 0;
        bool self = false;
        foreach ((string name, int addressBytes) in new[] { ("peers", IPv4Bytes), ("peers6", IPv6Bytes) })
        {
            if (response[name] is ValueString compact)
            {
                int stride = addressBytes + PortBytes;
                for (int offset = 0; offset + stride <= compact.Bytes.Length; offset += stride)
                {
                    count++;
                    self |= BinaryPrimitives.ReadUInt16BigEndian(compact.Bytes.AsSpan(offset + addressBytes)) == ownPort;
                }
            }
            else if (response[name] is ValueList list)
            {
                foreach (ValueDictionary peer in list.values.OfType<ValueDictionary>())
                {
                    count++;
                    self |= peer.Contains("peer id") ? BEncode.String(peer["peer id"]) == ownPeerId
                        : BEncode.String(peer["port"]) == ownPort.ToString(CultureInfo.InvariantCulture);
                }
            }
        }
        return self ? count - 1 : count;
    }

    private static StringBuilder Prefix(int count) => new("(" + count.ToString(CultureInfo.InvariantCulture) + ") ");
}
