#if DEBUG
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace RatioMaster;

/// <summary>An HTTP tracker on the loopback interface, answering each request line with a bencoded body.</summary>
internal sealed class TrackerFixture : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource done = new();
    private readonly Func<string, byte[]> respond;
    private readonly Func<string, string> headers;
    private readonly bool keepAlive;
    private readonly string status;
    private readonly Task server;

    /// <param name="respond">The body for a request line such as "GET /announce?… HTTP/1.1".</param>
    /// <param name="headers">Header lines added to the response, each ending with CRLF.</param>
    internal TrackerFixture(Func<string, byte[]> respond, bool keepAlive = false, Func<string, string>? headers = null, string status = "200 OK")
    {
        this.respond = respond;
        this.keepAlive = keepAlive;
        this.status = status;
        this.headers = headers ?? (_ => string.Empty);
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        server = Task.Run(AcceptAsync);
    }

    internal int Port { get; }

    /// <summary>Each request line followed by its header lines.</summary>
    internal ConcurrentQueue<string> Requests { get; } = new();

    private async Task AcceptAsync()
    {
        List<Task> connections = [];
        try
        {
            while (true) connections.Add(ServeAsync(await listener.AcceptTcpClientAsync(done.Token)));
        }
        catch (OperationCanceledException) when (done.IsCancellationRequested) { }
        await Task.WhenAll(connections);
    }

    private async Task ServeAsync(TcpClient peer)
    {
        using (peer)
        {
            try
            {
                NetworkStream stream = peer.GetStream();
                using StreamReader reader = new(stream, Encoding.Latin1, leaveOpen: true);
                do
                {
                    if (await reader.ReadLineAsync(done.Token) is not { } line) return;
                    StringBuilder request = new(line);
                    while (await reader.ReadLineAsync(done.Token) is { Length: > 0 } header) request.Append('\n').Append(header);
                    Requests.Enqueue(request.ToString());
                    byte[] body = respond(line);
                    string connection = keepAlive ? string.Empty : "Connection: close\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: {body.Length}\r\n{headers(line)}{connection}\r\n"), done.Token);
                    await stream.WriteAsync(body, done.Token);
                }
                while (keepAlive);
            }
            catch (OperationCanceledException) when (done.IsCancellationRequested) { }
            catch (IOException) { }
        }
    }

    /// <summary>The listener closes last: closing it under a pending accept would be reported as an error.</summary>
    public async ValueTask DisposeAsync()
    {
        done.Cancel();
        try { await server; }
        finally
        {
            listener.Stop();
            done.Dispose();
        }
    }
}
#endif
