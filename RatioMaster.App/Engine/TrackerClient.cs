namespace RatioMaster.Engine;

using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using RatioMaster.Localization;
using RatioMaster.Models;

/// <summary>Bounded HTTP tracker transport preserving escaped request targets and explicit proxy routing.</summary>
internal sealed class TrackerClient(ProxyConfig proxy, Action<string> log)
{
    private const int MaxRedirects = 5;
    private const int MaxConnectAttempts = 5;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);

    internal TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(30);

    internal async Task<TrackerResponse?> RequestAsync(string url, ClientProfile client, CancellationToken ct)
    {
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(RequestTimeout);
        try
        {
            for (int redirect = 0; ; redirect++)
            {
                if (!TrackerUrl.TryParse(url, out string scheme, out string host, out int port, out string pathAndQuery))
                    throw new IOException(Strings.HttpInvalidTrackerUrl);
                CancellationToken ioCt = deadline.Token;
                bool https = scheme == "https";
                log(Strings.LogConnecting(host, port));
                using Socket socket = await ConnectAsync(host, port, ioCt).ConfigureAwait(false);
                using NetworkStream network = new(socket, ownsSocket: false);
                using SslStream? tls = https ? new(network, leaveInnerStreamOpen: true) : null;
                Stream stream = tls ?? (Stream)network;
                if (tls is not null)
                    await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, ioCt).ConfigureAwait(false);

                string request = BuildRequest(pathAndQuery, TrackerUrl.Authority(host, port, https ? 443 : 80), client);
                log(Strings.LogSendingRequest);
                log(request);
                await stream.WriteAsync(Encoding.Latin1.GetBytes(request), ioCt).ConfigureAwait(false);
                await stream.FlushAsync(ioCt).ConfigureAwait(false);
                TrackerResponse response = new(await HttpResponseReader.ReadAsync(stream, ioCt).ConfigureAwait(false), ioCt);
                if (response.DoRedirect)
                {
                    if (redirect >= MaxRedirects) throw new IOException(Strings.HttpTooManyRedirects);
                    string destination = TrackerUrl.ResolveRedirect(url, response.RedirectionUrl);
                    if (!TrackerUrl.TryParse(destination, out string nextScheme, out _, out _, out _))
                        throw new IOException(Strings.HttpInvalidTrackerRedirectDestination);
                    if (https && nextScheme == "http")
                        throw new IOException(Strings.HttpInsecureRedirectRefused);
                    log(Strings.LogFollowingRedirect);
                    url = destination;
                    continue;
                }
                log(Strings.LogTrackerResponse);
                log(response.Headers);
                if (response.Oversized) log("*** " + Strings.HttpDecodedBodyTooLarge);
                else if (response.StatusCode >= 400) log("*** " + Strings.TrackerHttpStatus(response.StatusCode));
                else if (response.Error is { Length: > 0 }) log("*** " + response.Error);
                else if (response.Dict is null) log("*** " + Strings.HttpNotBencodedDictionary);
                return response;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException ex)
        {
            throw new IOException(Strings.HttpRequestTimedOut, ex);
        }
        catch (AuthenticationException ex)
        {
            throw new IOException(Strings.HttpTlsFailed(ex.Message), ex);
        }
        catch (Exception ex) when (ex is SocketException or IOException or ArgumentException)
        {
            throw new IOException(Strings.HttpRequestFailed(ex.Message), ex);
        }
    }

    internal static string BuildRequest(string target, string authority, ClientProfile client)
    {
        if (client.HttpProtocol is not ("HTTP/1.0" or "HTTP/1.1"))
            throw new IOException(Strings.HttpProfileUnsupportedVersion);
        string headers = client.Headers.Replace("{host}", authority).TrimEnd('\r', '\n');
        int hostCount = 0;
        foreach (string line in headers.Split("\r\n", StringSplitOptions.None))
        {
            if (!HttpResponseReader.TryParseField(line, out string name, out _)) throw new IOException(Strings.HttpInvalidResponseHeaderField);
            if (line.Any(c => c > 255)) throw new IOException(Strings.HttpHeadersNotLatin1);
            if (name.Equals("Host", StringComparison.OrdinalIgnoreCase)) hostCount++;
            if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                throw new IOException(Strings.HttpGetProfileWithBody);
        }
        if (hostCount != 1) throw new IOException(Strings.HttpProfileHostHeaderCount);
        return $"GET {EncodeTarget(target)} {client.HttpProtocol}\r\n{headers}\r\n\r\n";
    }

    /// <summary>A socket whose next bytes go to the tracker, whether directly or through the proxy.</summary>
    private async Task<Socket> ConnectAsync(string host, int port, CancellationToken ct)
    {
        bool direct = proxy.Kind == ProxyKind.None;
        string firstHost = direct ? host : proxy.Host.Trim().Trim('[', ']');
        int firstPort = direct ? port : proxy.Port;
        if (string.IsNullOrWhiteSpace(firstHost) || firstPort is < 1 or > 65535)
            throw new IOException(Strings.HttpInvalidProxyTrackerEndpoint);
        Socket socket = await ConnectFirstHopAsync(firstHost, firstPort, ct).ConfigureAwait(false);
        try
        {
            using NetworkStream stream = new(socket, ownsSocket: false);
            await ProxyTunnel.OpenAsync(stream, proxy, host, port, ct).ConfigureAwait(false);
            return socket;
        }
        catch { socket.Dispose(); throw; }
    }

    private async Task<Socket> ConnectFirstHopAsync(string host, int port, CancellationToken ct)
    {
        IPAddress[] addresses = IPAddress.TryParse(host, out IPAddress? literal)
            ? [literal] : await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
        addresses = addresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork
            || (Socket.OSSupportsIPv6 && a.AddressFamily == AddressFamily.InterNetworkV6)).Distinct().ToArray();
        if (addresses.Length == 0) throw new IOException(Strings.HttpNoSupportedAddress);
        // Every address is tried, a lone one twice; the shared request deadline bounds DNS and all attempts together.
        Exception? last = null;
        int attempts = Math.Clamp(addresses.Length, 2, MaxConnectAttempts);
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            IPAddress address = addresses[attempt % addresses.Length];
            using CancellationTokenSource connectDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connectDeadline.CancelAfter(ConnectTimeout);
            Socket socket = new(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, port), connectDeadline.Token).ConfigureAwait(false);
                return socket;
            }
            catch (Exception ex)
            {
                socket.Dispose();
                bool retry = ex is OperationCanceledException ? !ct.IsCancellationRequested
                    : ex is SocketException { SocketErrorCode: var error } && IsTransientConnectError(error);
                if (!retry) throw;
                last = ex;
            }
            if (attempt + 1 < attempts) log(Strings.LogConnectRetry(attempt + 1));
        }
        throw new IOException(Strings.HttpConnectAttemptsExhausted(attempts), last);
    }

    private static bool IsTransientConnectError(SocketError error) => error is
        SocketError.ConnectionRefused or SocketError.ConnectionReset or SocketError.ConnectionAborted
        or SocketError.TimedOut or SocketError.HostUnreachable or SocketError.NetworkUnreachable
        or SocketError.NetworkDown or SocketError.TryAgain or SocketError.AddressNotAvailable;

    /// <summary>Bytes outside ASCII are percent-encoded; everything else goes out as the torrent wrote it.</summary>
    private static string EncodeTarget(string value)
    {
        StringBuilder encoded = new();
        foreach (byte b in Encoding.UTF8.GetBytes(value))
        {
            if (b >= 128) encoded.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            else encoded.Append((char)b);
        }
        return encoded.ToString();
    }
}
