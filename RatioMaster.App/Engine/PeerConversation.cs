namespace RatioMaster.Engine;

using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using RatioMaster.Localization;
using RatioMaster.Models;

/// <summary>One accepted peer after a valid handshake: answer like the emulated client, then stay choked.</summary>
internal sealed class PeerConversation(PeerTransport transport, PeerTorrent torrent, byte[] request, IPEndPoint? remote, bool encrypted)
{
    /// <summary>Extension messages read in full: handshakes and metadata requests are small; anything larger is skipped.</summary>
    private const int MaximumExtensionBytes = 1 << 16;

    /// <summary>A peer that sends nothing, or stops reading what is sent, for this long is dropped.</summary>
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(6);
    private readonly SemaphoreSlim writing = new(1, 1);
    private readonly byte[] scratch = new byte[16384];
    private long lastSent = Environment.TickCount64;

    /// <param name="setup">Limits the end of the handshake, and also ends with the listener.</param>
    /// <param name="ct">Ends with the listener or with the session of this torrent.</param>
    internal async Task RunAsync(CancellationToken setup, CancellationToken ct)
    {
        NegotiatedWire wire = new(torrent, request);
        using CancellationTokenSource idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        idle.CancelAfter(IdleTimeout);
        await SendAsync(PeerWire.Handshake(wire.Reserved, request.AsSpan(28, 20), torrent.PeerId), idle.Token).ConfigureAwait(false);
        string address = remote?.ToString() ?? "?";
        torrent.Log?.Invoke(encrypted ? Strings.PeerHandshakeAnsweredEncrypted(address) : Strings.PeerHandshakeAnswered(address));
        await transport.ReadExactlyAsync(new byte[20], setup).ConfigureAwait(false);
        if (!torrent.Realistic) return;

        // The order libtorrent and Transmission follow: extension handshake, availability, then the DHT port.
        double progress = Math.Clamp(torrent.Progress(), 0, 1);
        int owned = PeerWire.OwnedPieces(torrent.PieceCount, progress);
        bool seeding = torrent.PieceCount > 0 ? owned == torrent.PieceCount : progress >= 1;
        if (wire.Extensions && remote is not null)
            await SendAsync(PeerWire.ExtensionMessage(0, PeerWire.ExtensionHandshake(torrent, remote.Address, seeding)), idle.Token).ConfigureAwait(false);
        if (torrent.PieceCount > 0 && Availability(wire, owned) is { } availability)
            await SendAsync(availability, idle.Token).ConfigureAwait(false);
        if (wire.Dht) await SendAsync(PeerWire.DhtPort(torrent.AdvertisedPort), idle.Token).ConfigureAwait(false);

        Task keepAlive = KeepAliveAsync(idle);
        try { await ConverseAsync(wire, seeding, idle).ConfigureAwait(false); }
        finally
        {
            idle.Cancel();
            await keepAlive.ConfigureAwait(false);
        }
    }

    /// <summary>libtorrent write_bitfield: HaveAll or HaveNone with the fast extension, nothing for no piece without it.</summary>
    private byte[]? Availability(NegotiatedWire wire, int owned)
    {
        int count = torrent.PieceCount;
        if (owned == 0) return wire.Fast ? PeerWire.Message(PeerWire.HaveNone) : null;
        if (owned == count && wire.Fast) return PeerWire.Message(PeerWire.HaveAll);
        byte[] message = PeerWire.Allocate(PeerWire.Bitfield, PeerWire.BitfieldBytes(count));
        if (owned == count) PeerWire.FillFullBitfield(message.AsSpan(5), count);
        else PeerWire.FillBitfield(message.AsSpan(5), torrent.PieceOrder, owned);
        return message;
    }

    private async Task ConverseAsync(NegotiatedWire wire, bool seeding, CancellationTokenSource idle)
    {
        CancellationToken ct = idle.Token;
        byte ownMetadataId = PeerWire.MetadataExtensionId(wire.Style);
        int peerMetadataId = 0;
        int maximum = Math.Max(1 << 18, 1 + PeerWire.BitfieldBytes(torrent.PieceCount));
        byte[] header = new byte[5];
        while (true)
        {
            await transport.ReadExactlyAsync(header.AsMemory(0, 4), ct).ConfigureAwait(false);
            idle.CancelAfter(IdleTimeout);
            int length = BinaryPrimitives.ReadInt32BigEndian(header);
            if (length == 0) continue;
            if (length < 0 || length > maximum) return;
            await transport.ReadExactlyAsync(header.AsMemory(4, 1), ct).ConfigureAwait(false);
            int remaining = length - 1;
            switch (header[4])
            {
                case PeerWire.HaveAll when seeding:
                    return; // two seeds have nothing to exchange; real clients close the connection.
                case PeerWire.Bitfield when seeding:
                    if (await IsCompleteAsync(remaining, ct).ConfigureAwait(false)) return;
                    break;
                case PeerWire.Request when wire.Fast && remaining == 12:
                {
                    byte[] reject = PeerWire.Allocate(PeerWire.RejectRequest, 12);
                    await transport.ReadExactlyAsync(reject.AsMemory(5), ct).ConfigureAwait(false);
                    await SendAsync(reject, ct).ConfigureAwait(false);
                    break;
                }
                case PeerWire.Extended when remaining >= 1:
                {
                    await transport.ReadExactlyAsync(header.AsMemory(4, 1), ct).ConfigureAwait(false);
                    int extension = header[4], size = remaining - 1;
                    bool wanted = size <= MaximumExtensionBytes
                        && (extension == 0 || extension == ownMetadataId && peerMetadataId > 0 && torrent.ServesMetadata);
                    if (!wanted)
                    {
                        await SkipAsync(size, ct).ConfigureAwait(false);
                        break;
                    }
                    byte[] body = new byte[size];
                    await transport.ReadExactlyAsync(body, ct).ConfigureAwait(false);
                    if (extension == 0) peerMetadataId = PeerWire.ReadExtensionId(body, "ut_metadata");
                    else if (PeerWire.ReadMetadataRequest(body) is int piece)
                        await SendAsync(PeerWire.MetadataAnswer(torrent, (byte)peerMetadataId, piece), ct).ConfigureAwait(false);
                    break;
                }
                default:
                    await SkipAsync(remaining, ct).ConfigureAwait(false);
                    break;
            }
        }
    }

    /// <summary>Reads a bitfield without storing it and tells whether every piece is set.</summary>
    private async Task<bool> IsCompleteAsync(int length, CancellationToken ct)
    {
        int count = torrent.PieceCount;
        int expected = PeerWire.BitfieldBytes(count);
        byte last = PeerWire.LastFullByte(count);
        bool complete = count > 0 && length == expected;
        for (int offset = 0; offset < length;)
        {
            int chunk = Math.Min(scratch.Length, length - offset);
            await transport.ReadExactlyAsync(scratch.AsMemory(0, chunk), ct).ConfigureAwait(false);
            for (int index = 0; complete && index < chunk; index++)
                complete = scratch[index] == (offset + index == expected - 1 ? last : (byte)255);
            offset += chunk;
        }
        return complete;
    }

    private async Task SkipAsync(int length, CancellationToken ct)
    {
        for (int offset = 0; offset < length;)
        {
            int chunk = Math.Min(scratch.Length, length - offset);
            await transport.ReadExactlyAsync(scratch.AsMemory(0, chunk), ct).ConfigureAwait(false);
            offset += chunk;
        }
    }

    /// <summary>Sends a keep-alive whenever nothing else went out for the client's interval; a failed write ends the conversation.</summary>
    private async Task KeepAliveAsync(CancellationTokenSource idle)
    {
        long interval = torrent.Wire.KeepAliveSeconds * 1000L;
        try
        {
            while (true)
            {
                long due = interval - (Environment.TickCount64 - Volatile.Read(ref lastSent));
                if (due > 0) await Task.Delay(TimeSpan.FromMilliseconds(due), idle.Token).ConfigureAwait(false);
                else await SendAsync(PeerWire.KeepAlive(), idle.Token).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            try { idle.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }

    private async Task SendAsync(byte[] data, CancellationToken ct)
    {
        await writing.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await transport.WriteAsync(data, ct).ConfigureAwait(false);
            await transport.FlushAsync(ct).ConfigureAwait(false);
            Volatile.Write(ref lastSent, Environment.TickCount64);
        }
        finally { writing.Release(); }
    }
}

/// <summary>The flags both sides agreed on for one connection.</summary>
internal readonly struct NegotiatedWire
{
    internal NegotiatedWire(PeerTorrent torrent, byte[] request)
    {
        PeerWireDefinition wire = torrent.Wire;
        byte[] reserved = wire.Reserved.ToArray();

        // libtorrent offers the v2 upgrade to v1 connections of hybrid torrents only.
        if (wire.HybridUpgradeBit && torrent.IsHybrid && torrent.InfoHashes.Count > 0
            && request.AsSpan(28, 20).SequenceEqual(torrent.InfoHashes[0])) reserved[7] |= 0x10;
        Reserved = reserved;
        Style = wire.Style;
        Extensions = wire.SupportsExtensions && (request[25] & 0x10) != 0;
        Fast = wire.SupportsFast && (request[27] & 0x04) != 0;
        Dht = wire.SupportsDht && (request[27] & 0x01) != 0;
    }

    internal byte[] Reserved { get; }
    internal ExtensionHandshakeStyle Style { get; }
    internal bool Extensions { get; }
    internal bool Fast { get; }

    /// <summary>Both sides run a DHT: libtorrent and Transmission then send their DHT port (BEP 5).</summary>
    internal bool Dht { get; }
}
