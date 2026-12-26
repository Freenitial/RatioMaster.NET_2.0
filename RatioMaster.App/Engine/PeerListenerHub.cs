namespace RatioMaster.Engine;

using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

internal enum ListenerState
{
    Starting,
    Listening,
    Failed,

    /// <summary>Another tab already serves the same info-hash on this port.</summary>
    Duplicate,
}

/// <summary>
/// One TCP listener per port shared by every session announcing that port, as a real client listens once
/// for all of its torrents. Incoming peers are routed by the info-hash they name (plaintext) or by the
/// obfuscated SKEY (MSE), and each session answers with its own identity. Failed binds are retried.
/// </summary>
internal sealed class PeerListenerHub
{
    private const int MaximumConnections = 64;
    private const int MaximumConnectionsPerTorrent = 8;
    private static readonly TimeSpan BindRetry = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long the accept thread waits for a peer before checking whether the listener stopped. Closing the socket
    /// ends the wait at once, except on macOS where closing waits for it instead.
    /// </summary>
    private static readonly TimeSpan AcceptPoll = TimeSpan.FromMilliseconds(OperatingSystem.IsMacOS() ? 100 : 500);

    /// <summary>What a peer still sends after our last word is read for this long, so that word reaches it.</summary>
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(2);
    private const int MaximumBytesAtClose = 1 << 16;
    private readonly object sync = new();
    private readonly Dictionary<int, PortListener> ports = [];
    private readonly SemaphoreSlim connectionSlots = new(MaximumConnections, MaximumConnections);

    internal static PeerListenerHub Shared { get; } = new();

    /// <summary>
    /// Binds the dual-stack listening socket of a port, once no other application holds that port on IPv4. A dual-stack
    /// bind beside another application's IPv4 listener succeeds on macOS (where .NET enables address reuse at every
    /// TCP bind, whatever the exclusive option) and, without exclusive use, on Windows: that application would then
    /// receive the IPv4 peers. A bind to the very same IPv4 address is refused on every system, so it is tried first.
    /// Exclusive use on Windows also keeps other programs from sharing the socket; elsewhere .NET's address reuse
    /// lets a restarted session bind again past the TIME_WAIT of connections it closed.
    /// </summary>
    internal static Socket BindListenSocket(int port)
    {
        bool dualStack = Socket.OSSupportsIPv6 && Socket.OSSupportsIPv4;
        if (dualStack)
        {
            using Socket ipv4 = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            if (OperatingSystem.IsWindows()) ipv4.ExclusiveAddressUse = true;
            ipv4.Bind(new IPEndPoint(IPAddress.Any, port));
        }
        Socket socket = new(dualStack ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            if (OperatingSystem.IsWindows()) socket.ExclusiveAddressUse = true;
            if (dualStack) socket.DualMode = true;
            socket.Bind(new IPEndPoint(dualStack ? IPAddress.IPv6Any : IPAddress.Any, port));
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    internal Registration Register(int port, PeerTorrent torrent, Action<ListenerState, string> onState)
    {
        Registration registration = new(this, port, torrent, onState);
        PortListener listener;
        (ListenerState state, string detail) initial;
        lock (sync)
        {
            if (!ports.TryGetValue(port, out listener!))
            {
                listener = new PortListener(this, port);
                ports.Add(port, listener);
            }
            initial = listener.Add(registration);
        }

        // Callbacks run outside every lock: they reach the session and, through it, the interface.
        if (initial.state != ListenerState.Starting) registration.Report(initial.state, initial.detail);
        listener.EnsureStarted();
        return registration;
    }

    /// <summary>True when this process already listens on the port (it can be reused for another torrent).</summary>
    internal bool Serves(int port)
    {
        lock (sync) return ports.TryGetValue(port, out PortListener? listener) && listener.IsListening;
    }

    private void Remove(Registration registration)
    {
        List<(Registration Waiting, ListenerState State, string Detail)> promoted;
        lock (sync)
        {
            if (!ports.TryGetValue(registration.Port, out PortListener? listener)) return;
            promoted = listener.Remove(registration, out int remaining);

            // Closed under the hub lock: a session registering the same port right after binds a free socket.
            if (remaining == 0)
            {
                ports.Remove(registration.Port);
                listener.Stop();
            }
        }
        foreach ((Registration waiting, ListenerState state, string detail) in promoted) waiting.Report(state, detail);
    }

    /// <summary>A session's claim on a port. Disposing it closes that session's peer connections only.</summary>
    internal sealed class Registration : IDisposable
    {
        private readonly PeerListenerHub hub;
        private readonly CancellationTokenSource lifetime = new();
        private readonly Action<ListenerState, string> onState;
        private int connections;
        private int disposed;

        internal Registration(PeerListenerHub hub, int port, PeerTorrent torrent, Action<ListenerState, string> onState)
        {
            this.hub = hub;
            Port = port;
            Torrent = torrent;
            this.onState = onState;
        }

        internal int Port { get; }
        internal PeerTorrent Torrent { get; }
        internal CancellationToken Token => lifetime.Token;

        /// <summary>Written only under the gate of the port's listener, so routing and notifications agree.</summary>
        internal ListenerState State { get; set; } = ListenerState.Starting;

        internal void Report(ListenerState state, string detail)
        {
            if (Volatile.Read(ref disposed) == 0) onState(state, detail);
        }

        internal bool TryEnterConnection() => Interlocked.Increment(ref connections) <= MaximumConnectionsPerTorrent || LeaveAndFail();
        internal void LeaveConnection() => Interlocked.Decrement(ref connections);

        private bool LeaveAndFail()
        {
            Interlocked.Decrement(ref connections);
            return false;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            lifetime.Cancel();
            hub.Remove(this);
            lifetime.Dispose();
        }
    }

    private sealed class PortListener(PeerListenerHub hub, int port)
    {
        private readonly object gate = new();
        private readonly List<Registration> registrations = [];
        private CancellationTokenSource? running;
        private Socket? socket;
        private Timer? retry;
        private string failure = string.Empty;
        private bool stopped;

        internal bool IsListening { get { lock (gate) return socket is not null; } }

        private ListenerState Current => socket is not null ? ListenerState.Listening
            : failure.Length > 0 ? ListenerState.Failed : ListenerState.Starting;

        internal (ListenerState State, string Detail) Add(Registration registration)
        {
            lock (gate)
            {
                registration.State = IsCovered(registration) ? ListenerState.Duplicate : Current;
                registrations.Add(registration);
                return (registration.State, registration.State == ListenerState.Failed ? failure : string.Empty);
            }
        }

        /// <summary>Removes a session; a tab that waited behind it as a duplicate takes over its info-hashes.</summary>
        internal List<(Registration, ListenerState, string)> Remove(Registration registration, out int remaining)
        {
            List<(Registration, ListenerState, string)> promoted = [];
            lock (gate)
            {
                registrations.Remove(registration);
                foreach (Registration waiting in registrations)
                {
                    if (waiting.State != ListenerState.Duplicate || IsCovered(waiting)) continue;
                    waiting.State = Current;
                    promoted.Add((waiting, waiting.State, waiting.State == ListenerState.Failed ? failure : string.Empty));
                }
                remaining = registrations.Count;
            }
            return promoted;
        }

        private bool IsCovered(Registration candidate) => registrations.Any(existing => existing != candidate
            && existing.State != ListenerState.Duplicate
            && existing.Torrent.InfoHashes.Any(hash => candidate.Torrent.InfoHashes.Any(other => hash.AsSpan().SequenceEqual(other))));

        private Registration? Find(ReadOnlySpan<byte> infoHash)
        {
            lock (gate)
            {
                foreach (Registration registration in registrations)
                {
                    if (registration.State == ListenerState.Duplicate) continue;
                    foreach (byte[] hash in registration.Torrent.InfoHashes)
                        if (infoHash.SequenceEqual(hash)) return registration;
                }
            }
            return null;
        }

        /// <summary>Resolves the torrent an MSE initiator named through HASH('req2', SKEY).</summary>
        private MessageStreamEncryption.Candidate? Identify(byte[] skeyHash)
        {
            lock (gate)
            {
                foreach (Registration registration in registrations)
                {
                    if (registration.State == ListenerState.Duplicate) continue;
                    PeerTorrent torrent = registration.Torrent;
                    byte[][] hashes = torrent.SkeyHashes;
                    for (int index = 0; index < hashes.Length; index++)
                        if (CryptographicOperations.FixedTimeEquals(hashes[index], skeyHash))
                            return new MessageStreamEncryption.Candidate(torrent.InfoHashes[index], torrent.Wire.PrefersRc4);
                }
            }
            return null;
        }

        /// <summary>Records a listener state on every session that is not a duplicate and returns them for notification.</summary>
        private Registration[] Assign(ListenerState state)
        {
            Registration[] affected = registrations.Where(item => item.State != ListenerState.Duplicate).ToArray();
            foreach (Registration registration in affected) registration.State = state;
            return affected;
        }

        internal void EnsureStarted()
        {
            Registration[] notify;
            ListenerState state;
            string detail = string.Empty;
            lock (gate)
            {
                if (stopped || socket is not null) return;
                try
                {
                    Socket candidate = BindListenSocket(port);
                    CancellationTokenSource accepting = new();
                    try
                    {
                        candidate.Listen(32);
                        candidate.Blocking = false;
                        new Thread(() => AcceptLoop(candidate, accepting.Token)) { IsBackground = true, Name = "Peer listener " + port }.Start();
                    }
                    catch
                    {
                        accepting.Dispose();
                        candidate.Dispose();
                        throw;
                    }
                    socket = candidate;
                    failure = string.Empty;
                    retry?.Dispose();
                    retry = null;
                    running = accepting;
                    state = ListenerState.Listening;
                }
                catch (Exception error) when (error is SocketException or ObjectDisposedException or UnauthorizedAccessException)
                {
                    failure = detail = error.Message;
                    state = ListenerState.Failed;
                    ScheduleRetry();
                }
                notify = Assign(state);
            }
            foreach (Registration registration in notify) registration.Report(state, detail);
        }

        private void ScheduleRetry() => retry ??= new Timer(_ =>
        {
            // A timer callback must never throw: that would end the process.
            try { EnsureStarted(); }
            catch (Exception) { }
        }, null, BindRetry, BindRetry);

        /// <summary>The listening socket failed for good: report it and bind again later.</summary>
        private void Lost(Socket server, string message)
        {
            Registration[] notify;
            lock (gate)
            {
                if (stopped || socket != server) return;
                socket = null;
                server.Dispose();
                running?.Cancel();
                running?.Dispose();
                running = null;
                failure = message;
                ScheduleRetry();
                notify = Assign(ListenerState.Failed);
            }
            foreach (Registration registration in notify) registration.Report(ListenerState.Failed, message);
        }

        internal void Stop()
        {
            lock (gate)
            {
                stopped = true;
                retry?.Dispose();
                retry = null;
                running?.Cancel();
                running?.Dispose();
                running = null;
                socket?.Dispose();
                socket = null;
            }
        }

        /// <summary>
        /// Accepts on a dedicated thread with synchronous calls. On macOS a connection reset while it waited in the
        /// backlog can be handed over without a peer address: .NET then fails while completing an asynchronous accept
        /// on a thread-pool thread, which ends the process. Here that error reaches this loop and is skipped like a
        /// reset. The listening socket is non-blocking and polled, so stopping never waits for another peer.
        /// </summary>
        private void AcceptLoop(Socket server, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                Socket client;
                try
                {
                    if (!server.Poll(AcceptPoll, SelectMode.SelectRead)) continue;
                    client = server.Accept();
                }
                catch (Exception) when (ct.IsCancellationRequested) { return; }

                // A connection that vanished or was reset while it waited only concerns that connection.
                catch (SocketException error) when (error.SocketErrorCode is SocketError.WouldBlock or SocketError.ConnectionReset or SocketError.ConnectionAborted) { continue; }
                catch (ArgumentException) { continue; }
                catch (Exception error)
                {
                    // A thread must never end with an exception: that would end the process.
                    try { Lost(server, error.Message); }
                    catch (Exception) { }
                    return;
                }
                if (!hub.connectionSlots.Wait(0))
                {
                    client.Dispose();
                    continue;
                }

                // Off the accept loop: the key exchange of one peer must not delay the next.
                _ = Task.Run(() => ServeAsync(client, ct));
            }
        }

        private async Task ServeAsync(Socket client, CancellationToken listenerToken)
        {
            Registration? owner = null;
            try
            {
                // Accepted from a non-blocking listener, the socket inherits that mode; streams need a blocking socket.
                client.Blocking = true;
                client.NoDelay = true;
                using NetworkStream network = new(client, ownsSocket: false);
                PeerTransport transport = new(network);
                using CancellationTokenSource handshakeDeadline = CancellationTokenSource.CreateLinkedTokenSource(listenerToken);
                handshakeDeadline.CancelAfter(HandshakeTimeout);
                CancellationToken setup = handshakeDeadline.Token;

                // Twenty bytes tell a plaintext handshake from an MSE public key, which may start with 19 too.
                byte[] start = new byte[20];
                await transport.ReadExactlyAsync(start, setup).ConfigureAwait(false);
                byte[]? usedHash = null;
                bool encrypted = false;
                if (PeerWire.IsPlaintextHandshake(start)) transport.Prepend(start);
                else
                {
                    MessageStreamEncryption.Result? negotiated = await MessageStreamEncryption.AcceptAsync(transport, start, Identify, setup).ConfigureAwait(false);
                    if (negotiated is null) return;
                    (usedHash, encrypted) = (negotiated.InfoHash, negotiated.Encrypted);
                }

                // The info-hash is enough to answer: real clients do so before the peer ID, which port checkers never send.
                byte[] request = new byte[48];
                await transport.ReadExactlyAsync(request, setup).ConfigureAwait(false);
                if (!PeerWire.IsPlaintextHandshake(request)) return;
                if (usedHash is not null && !request.AsSpan(28, 20).SequenceEqual(usedHash)) return;
                owner = Find(request.AsSpan(28, 20));
                if (owner is null || !owner.TryEnterConnection()) { owner = null; return; }

                IPEndPoint? remote = client.RemoteEndPoint as IPEndPoint;
                if (remote is { Address.IsIPv4MappedToIPv6: true }) remote = new IPEndPoint(remote.Address.MapToIPv4(), remote.Port);
                using CancellationTokenSource session = CancellationTokenSource.CreateLinkedTokenSource(listenerToken, owner.Token);
                await new PeerConversation(transport, owner.Torrent, request, remote, encrypted).RunAsync(setup, session.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
            finally
            {
                owner?.LeaveConnection();
                await CloseAsync(client, listenerToken).ConfigureAwait(false);
                hub.connectionSlots.Release();
            }
        }

        /// <summary>
        /// Ends the connection in order. Closing a socket that still holds unread bytes resets it, and a reset can
        /// destroy the answer on its way to the peer.
        /// </summary>
        private static async Task CloseAsync(Socket client, CancellationToken listenerToken)
        {
            try
            {
                client.Shutdown(SocketShutdown.Send);
                using CancellationTokenSource closing = CancellationTokenSource.CreateLinkedTokenSource(listenerToken);
                closing.CancelAfter(CloseTimeout);
                byte[] rest = new byte[4096];
                int total = 0, count;
                while (total < MaximumBytesAtClose && (count = await client.ReceiveAsync(rest, closing.Token).ConfigureAwait(false)) > 0) total += count;
            }
            catch (Exception error) when (error is SocketException or OperationCanceledException or ObjectDisposedException) { }
            finally { client.Dispose(); }
        }
    }
}
