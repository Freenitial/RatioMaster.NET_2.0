namespace RatioMaster.Engine;

using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using RatioMaster.Localization;

/// <summary>
/// Opens a tunnel to a tracker through the configured proxy. Host names are resolved by the proxy whenever its
/// protocol allows it, so that no DNS request leaves by another route.
/// </summary>
internal static class ProxyTunnel
{
    private const byte Socks4Version = 4, Socks5Version = 5, Connect = 1;
    private const byte Socks4Granted = 0x5A;
    private const byte NoAuthentication = 0, PasswordAuthentication = 2;
    private const byte AddressIPv4 = 1, AddressDomain = 3, AddressIPv6 = 4;
    private const int MaximumFieldBytes = 255;

    /// <summary>Leaves <paramref name="stream"/> at the first byte exchanged with the tracker itself.</summary>
    internal static Task OpenAsync(Stream stream, ProxyConfig proxy, string host, int port, CancellationToken ct) => proxy.Kind switch
    {
        ProxyKind.None => Task.CompletedTask,
        ProxyKind.HttpConnect => HttpConnectAsync(stream, proxy, host, port, ct),
        ProxyKind.Socks4 => Socks4Async(stream, proxy, host, port, remoteNames: false, ct),
        ProxyKind.Socks4a => Socks4Async(stream, proxy, host, port, remoteNames: true, ct),
        ProxyKind.Socks5 => Socks5Async(stream, proxy, host, port, ct),
        _ => throw new IOException(Strings.HttpUnknownProxyType),
    };

    private static async Task HttpConnectAsync(Stream stream, ProxyConfig proxy, string host, int port, CancellationToken ct)
    {
        string authority = TrackerUrl.Authority(host, port);
        string authorization = string.Empty;
        if (proxy.User.Length > 0)
        {
            if (proxy.User.Contains(':')) throw new IOException(Strings.HttpProxyUsernameHasColon);
            authorization = "Proxy-Authorization: Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(proxy.User + ":" + proxy.Password)) + "\r\n";
        }
        string request = $"CONNECT {authority} HTTP/1.1\r\nHost: {authority}\r\n{authorization}\r\n";
        if (request.Length > HttpResponseReader.MaxProxyHeaderBytes)
            throw new IOException(Strings.HttpProxyCredentialsExceedRequest);
        await stream.WriteAsync(Encoding.Latin1.GetBytes(request), ct).ConfigureAwait(false);
        HttpResponseReader.Message response = await HttpResponseReader.ReadConnectHeadersAsync(stream, ct).ConfigureAwait(false);
        if (response.StatusCode is < 200 or >= 300)
            throw new IOException(Strings.HttpProxyTunnelRefused(response.StatusCode));
    }

    /// <summary>SOCKS4 takes IPv4 addresses only; its 4a extension also takes a name, announced by the address 0.0.0.1.</summary>
    private static async Task Socks4Async(Stream stream, ProxyConfig proxy, string host, int port, bool remoteNames, CancellationToken ct)
    {
        byte[] name = [];
        if (!IPAddress.TryParse(host, out IPAddress? address))
        {
            if (remoteNames) (address, name) = (new IPAddress([0, 0, 0, 1]), [.. NameBytes(host), 0]);
            else address = (await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, ct).ConfigureAwait(false)).FirstOrDefault();
        }
        if (address?.AddressFamily != AddressFamily.InterNetwork) throw new IOException(Strings.HttpSocks4RequiresIpv4);
        byte[] user = Encoding.UTF8.GetBytes(proxy.User);
        if (user.Length > MaximumFieldBytes || user.Contains((byte)0)) throw new IOException(Strings.HttpInvalidSocks4UserId);
        byte[] request = [Socks4Version, Connect, (byte)(port >> 8), (byte)port, .. address.GetAddressBytes(), .. user, 0, .. name];
        await stream.WriteAsync(request, ct).ConfigureAwait(false);
        byte[] response = await ReadAsync(stream, 8, ct).ConfigureAwait(false);
        if (response[0] != 0 || response[1] != Socks4Granted)
            throw new IOException(Strings.HttpSocks4Refused(response[0], Hex(response[1])));
    }

    private static async Task Socks5Async(Stream stream, ProxyConfig proxy, string host, int port, CancellationToken ct)
    {
        await AuthenticateSocks5Async(stream, proxy, ct).ConfigureAwait(false);
        byte[] destination;
        if (IPAddress.TryParse(host, out IPAddress? address))
        {
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            destination = [address.AddressFamily == AddressFamily.InterNetwork ? AddressIPv4 : AddressIPv6, .. address.GetAddressBytes()];
        }
        else
        {
            byte[] name = NameBytes(host);
            destination = [AddressDomain, (byte)name.Length, .. name];
        }
        byte[] request = [Socks5Version, Connect, 0, .. destination, (byte)(port >> 8), (byte)port];
        await stream.WriteAsync(request, ct).ConfigureAwait(false);

        // The answer ends with the address the proxy connects from, which nothing needs but which must be read.
        byte[] head = await ReadAsync(stream, 4, ct).ConfigureAwait(false);
        if (head[0] != Socks5Version || head[2] != 0) throw new IOException(Strings.HttpInvalidSocks5ConnectResponse);
        if (head[1] != 0) throw new IOException(Strings.HttpSocks5Refused(Hex(head[1])));
        int length = head[3] switch
        {
            AddressIPv4 => 4,
            AddressIPv6 => 16,
            AddressDomain => (await ReadAsync(stream, 1, ct).ConfigureAwait(false))[0],
            _ => throw new IOException(Strings.HttpSocks5ProxyReturnedUnknownAddress),
        };
        if (length == 0) throw new IOException(Strings.HttpSocks5ProxyReturnedEmptyBound);
        await ReadAsync(stream, length + 2, ct).ConfigureAwait(false);
    }

    /// <summary>Offers a password only when there is one (RFC 1928, RFC 1929).</summary>
    private static async Task AuthenticateSocks5Async(Stream stream, ProxyConfig proxy, CancellationToken ct)
    {
        bool credentials = proxy.User.Length > 0;
        byte[] user = Encoding.UTF8.GetBytes(proxy.User), password = Encoding.UTF8.GetBytes(proxy.Password);
        if (credentials && (user.Length > MaximumFieldBytes || password.Length is < 1 or > MaximumFieldBytes))
            throw new IOException(Strings.HttpSocks5CredentialsLength);
        byte[] methods = credentials ? [Socks5Version, 2, NoAuthentication, PasswordAuthentication] : [Socks5Version, 1, NoAuthentication];
        await stream.WriteAsync(methods, ct).ConfigureAwait(false);
        byte[] method = await ReadAsync(stream, 2, ct).ConfigureAwait(false);
        if (method[0] != Socks5Version || (method[1] != NoAuthentication && !(credentials && method[1] == PasswordAuthentication)))
            throw new IOException(Strings.HttpSocks5ProxySelectedInvalidUnoffered);
        if (method[1] == NoAuthentication) return;
        byte[] login = [1, (byte)user.Length, .. user, (byte)password.Length, .. password];
        await stream.WriteAsync(login, ct).ConfigureAwait(false);
        byte[] result = await ReadAsync(stream, 2, ct).ConfigureAwait(false);
        if (result[0] != 1 || result[1] != 0) throw new IOException(Strings.HttpSocks5AuthenticationFailedReturnedInvalid);
    }

    private static async Task<byte[]> ReadAsync(Stream stream, int length, CancellationToken ct)
    {
        byte[] data = new byte[length];
        await stream.ReadExactlyAsync(data, ct).ConfigureAwait(false);
        return data;
    }

    private static byte[] NameBytes(string host)
    {
        string ascii = new IdnMapping().GetAscii(host);
        if (ascii.Length is < 1 or > MaximumFieldBytes || ascii.Any(c => c is <= ' ' or > '~'))
            throw new IOException(Strings.HttpSocksHostnameLength);
        return Encoding.ASCII.GetBytes(ascii);
    }

    private static string Hex(byte value) => value.ToString("X2", CultureInfo.InvariantCulture);
}
