using Carrier.Core.Crypto;
using Carrier.Core.Link;
using Carrier.Core.Messaging.Erasure;
using Carrier.Core.Protocol;

namespace Carrier.Core.Messaging;

/// <summary>Hands out <c>msg_id</c> values. Implementations persist the counter before returning (PROTOCOL.md §5.4).</summary>
public interface IMessageIdSource
{
    uint Allocate();
}

public enum DeliveryState
{
    Sending,
    AwaitingAck,
    Delivered,

    /// <summary>Transmitted, but no ACK arrived after every attempt.</summary>
    NotConfirmed,

    /// <summary>Could not be transmitted at all (no device, radio refused it).</summary>
    Failed,
}

/// <summary>A message being sent; <see cref="Messenger.DeliveryChanged"/> reports its progress.</summary>
public sealed class OutgoingMessage(uint to, uint messageId, MessageContent content, int fragmentCount, DateTimeOffset createdAt)
{
    public uint To { get; } = to;

    public uint MessageId { get; } = messageId;

    public MessageContent Content { get; } = content;

    public int FragmentCount { get; } = fragmentCount;

    public DateTimeOffset CreatedAt { get; } = createdAt;

    public DeliveryState State { get; internal set; } = DeliveryState.Sending;

    /// <summary>Attempt number, starting at 1.</summary>
    public int Attempt { get; internal set; }

    /// <summary>Why the message failed, in Portuguese for the UI.</summary>
    public string? FailureReason { get; internal set; }

    /// <summary>Fragments transmitted so far in the current attempt.</summary>
    public int FragmentsSent { get; internal set; }

    /// <summary>Fragments the current attempt transmits: all of them at first, then only the missing ones.</summary>
    public int FragmentsToSend { get; internal set; }

    /// <summary>Sent as a layered STREAM (PROTOCOL.md §5.7); <see cref="Content"/> is the top layer.</summary>
    public bool IsStream { get; init; }
}

/// <summary>One layer of a STREAM photo: its §5.5 content and the share of repair symbols to add.</summary>
public sealed record StreamLayer(MessageContent Content, double Repair);

/// <summary>Progress of a fragmented message that is still arriving.</summary>
public sealed record IncomingProgress(uint From, uint MessageId, int Received, int Count);

/// <summary>A decrypted, reassembled message from a contact.</summary>
public sealed record IncomingMessage(
    uint From,
    uint MessageId,
    MessageContent Content,
    int Hops,
    short Rssi,
    double Snr,
    DateTimeOffset ReceivedAt,
    int Layer = 0,
    int LayerCount = 1)
{
    /// <summary>A lower STREAM layer (a preview); a later message with the same id replaces it.</summary>
    public bool IsPreview => Layer < LayerCount - 1;
}

/// <summary>
/// End-to-end messaging over the radio (PROTOCOL.md §5): encrypts and fragments outgoing
/// messages, waits for ACKs and resends missing fragments; decrypts, reassembles and
/// acknowledges incoming ones. Events are raised on background threads.
/// </summary>
public sealed class Messenger : IDisposable
{
    public const int MaxAttempts = 4;

    /// <summary>
    /// Packets per STREAM burst (§5.7). The radio is half-duplex: between bursts the sender stops
    /// for <see cref="ListenWindow"/> so the other side can talk (a reply, an ACK).
    /// </summary>
    public const int StreamBurstSize = 16;

    /// <summary>Upper bound of the random delay a relay waits before repeating a packet (§4.3).</summary>
    private static readonly TimeSpan RelayDelay = TimeSpan.FromMilliseconds(500);

    private readonly CarrierIdentity _me;
    private readonly IMessageIdSource _ids;
    private readonly Func<uint, ConversationKey?> _keyFor;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private readonly Reassembler _reassembler = new();
    private readonly Dictionary<uint, (uint To, TaskCompletionSource<AckPayload> Ack)> _awaitingAcks = [];
    private readonly Dictionary<(uint Source, uint StreamId), IncomingStream> _streams = [];
    private readonly SemaphoreSlim _radio = new(1, 1);
    private TimeSpan? _ackTimeout;
    private TimeSpan? _fragmentGap;
    private TimeSpan? _repeatAckInterval;
    private TimeSpan? _packetAirtime;
    private TimeSpan? _listenWindow;
    private DateTimeOffset _channelBusyUntil;
    private DateTimeOffset _lastHeardAt;

    public Messenger(CarrierIdentity me, IMessageIdSource ids, Func<uint, ConversationKey?> keyFor, TimeProvider? time = null)
    {
        _me = me ?? throw new ArgumentNullException(nameof(me));
        _ids = ids ?? throw new ArgumentNullException(nameof(ids));
        _keyFor = keyFor ?? throw new ArgumentNullException(nameof(keyFor));
        _time = time ?? TimeProvider.System;
    }

    public event EventHandler<IncomingMessage>? MessageReceived;

    public event EventHandler<OutgoingMessage>? DeliveryChanged;

    /// <summary>A new fragment of a message that is not complete yet arrived.</summary>
    public event EventHandler<IncomingProgress>? FragmentReceived;

    /// <summary>The connected device, or <c>null</c> when there is none.</summary>
    public IRadioTransmitter? Transmitter { get; set; }

    /// <summary>Radio settings of the connected device, used to estimate timeouts.</summary>
    public RadioConfig Radio { get; set; } = RadioConfig.Default;

    public byte Ttl { get; set; } = RadioHeader.DefaultTtl;

    /// <summary>How long to wait for an ACK after the last fragment went on air. Derived from the radio settings unless set.</summary>
    public TimeSpan AckTimeout
    {
        get => _ackTimeout ?? ((LoRaAirtime.Estimate(Radio, PacketBudget.MaxPacketLength) + RelayDelay) * (Ttl + 1) * 2) + TimeSpan.FromSeconds(2);
        set => _ackTimeout = value;
    }

    /// <summary>Silence after which a receiver reports the fragments it is still missing. Derived from the radio settings unless set.</summary>
    public TimeSpan FragmentGap
    {
        get => _fragmentGap ?? (LoRaAirtime.Estimate(Radio, PacketBudget.MaxPacketLength) * 2) + TimeSpan.FromSeconds(2);
        set => _fragmentGap = value;
    }

    /// <summary>
    /// Minimum spacing between repeated ACKs for a message that is already complete. The device
    /// hands every copy addressed to us to the app (PROTOCOL.md §4.3, rule 2), so a resend that
    /// arrives over several paths would otherwise be confirmed once per copy (§5.6).
    /// </summary>
    public TimeSpan RepeatAckInterval
    {
        get => _repeatAckInterval ?? LoRaAirtime.Estimate(Radio, PacketBudget.MaxPacketLength) + TimeSpan.FromSeconds(1);
        set => _repeatAckInterval = value;
    }

    /// <summary>Airtime of a full 255-byte packet. Derived from the radio settings unless set.</summary>
    public TimeSpan PacketAirtime
    {
        get => _packetAirtime ?? LoRaAirtime.Estimate(Radio, PacketBudget.MaxPacketLength);
        set => _packetAirtime = value;
    }

    /// <summary>
    /// Pause after each STREAM burst, long enough for the other side to send one packet and for
    /// us to acknowledge it (§5.7). Derived from the radio settings unless set.
    /// </summary>
    public TimeSpan ListenWindow
    {
        get => _listenWindow ?? (PacketAirtime * 2) + TimeSpan.FromSeconds(1);
        set => _listenWindow = value;
    }

    /// <summary>Longest a transmission waits for a burst it is hearing to end before going anyway.</summary>
    private TimeSpan MaxDeferral => (PacketAirtime * StreamBurstSize) + ListenWindow;

    public OutgoingMessage SendText(uint to, string text) => Send(to, MessageContent.FromText(text));

    /// <summary>Encrypts <paramref name="content"/> for <paramref name="to"/> and starts delivering it.</summary>
    public OutgoingMessage Send(uint to, MessageContent content)
    {
        ArgumentNullException.ThrowIfNull(content);

        ConversationKey key = _keyFor(to) ?? throw new InvalidOperationException($"No conversation key for {to:X8}.");
        byte[] plaintext = content.Encode();
        int count = PacketBudget.PacketsFor(plaintext.Length);
        if (count > PacketBudget.MaxFragments)
        {
            throw new ArgumentException($"The message needs {count} packets; the limit is {PacketBudget.MaxFragments}.", nameof(content));
        }

        // The counter is persisted by the source before it is returned, so a crash never reuses a nonce.
        uint messageId = _ids.Allocate();
        byte[][] packets = BuildDataPackets(to, messageId, plaintext, count, key);

        var message = new OutgoingMessage(to, messageId, content, count, _time.GetUtcNow());
        _ = DeliverAsync(message, packets);
        return message;
    }

    /// <summary>
    /// Sends a photo as a layered STREAM (PROTOCOL.md §5.7): each layer is split into symbols of a
    /// Cauchy Reed-Solomon code, sent in bursts without per-packet ACKs; the receiver asks once
    /// for the number of symbols it still needs.
    /// </summary>
    public OutgoingMessage SendStream(uint to, IReadOnlyList<StreamLayer> layers)
    {
        ArgumentNullException.ThrowIfNull(layers);
        if (layers.Count is 0 or > StreamSymbol.MaxLayers)
        {
            throw new ArgumentException($"A stream has 1 to {StreamSymbol.MaxLayers} layers.", nameof(layers));
        }

        ConversationKey key = _keyFor(to) ?? throw new InvalidOperationException($"No conversation key for {to:X8}.");
        var prepared = new OutgoingLayer[layers.Count];
        for (int i = 0; i < layers.Count; i++)
        {
            byte[] data = layers[i].Content.Encode();
            if (data.Length > CauchyCode.MaxLayerLength)
            {
                throw new ArgumentException($"Layer {i} has {data.Length} bytes; the limit is {CauchyCode.MaxLayerLength}.", nameof(layers));
            }

            byte[][] source = CauchyCode.SourceSymbols(data);
            int repair = Math.Clamp((int)Math.Ceiling(source.Length * layers[i].Repair), 0, CauchyCode.MaxSymbols - source.Length);
            prepared[i] = new OutgoingLayer(data.Length, source, source.Length + repair);
        }

        uint streamId = _ids.Allocate();
        int firstBurst = prepared.Sum(l => l.InitialCount);
        var message = new OutgoingMessage(to, streamId, layers[^1].Content, firstBurst, _time.GetUtcNow()) { IsStream = true };
        _ = DeliverStreamAsync(message, prepared, key);
        return message;
    }

    /// <summary>Processes a packet the device delivered (RX event).</summary>
    public void HandlePacket(ReceivedPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);

        RadioHeader? header = RadioHeader.TryParse(packet.Packet);
        if (header is not null)
        {
            NoteChannelActivity(header);
        }

        if (header is null
            || header.Version != 0
            || header.Destination != _me.Address
            || !header.Flags.HasFlag(RadioPacketOptions.Encrypted)
            || _keyFor(header.Source) is not { } key
            || !PacketCipher.TryOpen(packet.Packet, key, out _, out byte[]? plaintext))
        {
            return;
        }

        switch ((RadioPacketType)header.Type)
        {
            case RadioPacketType.Data:
                OnData(header, plaintext!, packet);
                break;
            case RadioPacketType.Ack:
                OnAck(header, plaintext!);
                break;
            case RadioPacketType.Stream:
                OnStream(header, plaintext!, packet);
                break;
        }
    }

    /// <summary>
    /// Remembers when the channel was last heard and, for a fragment, when its burst should end.
    /// The sender of a burst cannot hear while it transmits, so anything we send before the
    /// burst's last packet is lost (§5.7, "Sharing the channel").
    /// </summary>
    private void NoteChannelActivity(RadioHeader header)
    {
        lock (_gate)
        {
            DateTimeOffset now = _time.GetUtcNow();
            _lastHeardAt = now;
            if (header.Flags.HasFlag(RadioPacketOptions.Fragment) && header.FragmentCount > 0)
            {
                int remaining = header.FragmentCount - 1 - header.FragmentIndex;
                _channelBusyUntil = remaining > 0 ? now + (PacketAirtime * remaining) + RelayDelay : now;
            }
        }
    }

    /// <summary>Waits until a burst we are hearing has ended, or at most <see cref="MaxDeferral"/>.</summary>
    private async Task WaitForClearChannelAsync()
    {
        DateTimeOffset deadline = _time.GetUtcNow() + MaxDeferral;
        while (true)
        {
            DateTimeOffset now = _time.GetUtcNow();
            TimeSpan wait;
            lock (_gate)
            {
                wait = _channelBusyUntil - now;
            }

            if (wait <= TimeSpan.Zero || now >= deadline)
            {
                return;
            }

            await Task.Delay(wait < deadline - now ? wait : deadline - now, _time).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The pause between two STREAM bursts: <see cref="ListenWindow"/>, extended while the other
    /// side is still talking, up to twice the window.
    /// </summary>
    private async Task ListenAsync()
    {
        DateTimeOffset limit = _time.GetUtcNow() + (ListenWindow * 2);
        await Task.Delay(ListenWindow, _time).ConfigureAwait(false);
        TimeSpan quiet = (PacketAirtime / 2) + TimeSpan.FromMilliseconds(300);
        while (true)
        {
            DateTimeOffset now = _time.GetUtcNow();
            DateTimeOffset heard;
            lock (_gate)
            {
                heard = _lastHeardAt;
            }

            if (now - heard >= quiet || now >= limit)
            {
                return;
            }

            await Task.Delay(quiet, _time).ConfigureAwait(false);
        }
    }

    private byte[][] BuildDataPackets(uint to, uint messageId, byte[] plaintext, int count, ConversationKey key)
    {
        if (count == 1)
        {
            RadioHeader single = RadioHeader.Create(
                RadioPacketType.Data,
                RadioPacketOptions.AckRequested | RadioPacketOptions.Encrypted,
                _me.Address,
                to,
                messageId,
                ttl: Ttl);
            return [PacketCipher.Seal(single, plaintext, key)];
        }

        var packets = new byte[count][];
        for (int i = 0; i < count; i++)
        {
            int offset = i * PacketBudget.FragmentPayload;
            int length = Math.Min(PacketBudget.FragmentPayload, plaintext.Length - offset);
            RadioHeader header = RadioHeader.Create(
                RadioPacketType.Data,
                RadioPacketOptions.AckRequested | RadioPacketOptions.Fragment | RadioPacketOptions.Encrypted,
                _me.Address,
                to,
                messageId,
                (byte)i,
                (byte)count,
                Ttl);
            packets[i] = PacketCipher.Seal(header, plaintext.AsSpan(offset, length), key);
        }

        return packets;
    }

    private async Task DeliverAsync(OutgoingMessage message, byte[][] packets)
    {
        bool[] acknowledged = new bool[packets.Length];

        try
        {
            for (int attempt = 1; attempt <= MaxAttempts; attempt++)
            {
                if (Transmitter is not { } transmitter)
                {
                    Update(message, DeliveryState.Failed, "Nenhum dispositivo conectado.");
                    return;
                }

                // Register before transmitting so a fast ACK is not missed.
                var ack = new TaskCompletionSource<AckPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (_gate)
                {
                    _awaitingAcks[message.MessageId] = (message.To, ack);
                }

                message.Attempt = attempt;
                message.FragmentsSent = 0;
                message.FragmentsToSend = acknowledged.Count(a => !a);
                Update(message, DeliveryState.Sending);

                for (int i = 0; i < packets.Length; i++)
                {
                    if (acknowledged[i])
                    {
                        continue;
                    }

                    TxResult result = await TransmitAsync(transmitter, packets[i]).ConfigureAwait(false);
                    if (result.Status != HostStatus.Ok)
                    {
                        Update(message, DeliveryState.Failed, DescribeTxStatus(result.Status));
                        return;
                    }

                    message.FragmentsSent++;
                    if (message.FragmentsSent < message.FragmentsToSend)
                    {
                        Update(message, DeliveryState.Sending);
                    }
                }

                Update(message, DeliveryState.AwaitingAck);

                AckPayload? payload;
                try
                {
                    payload = await ack.Task.WaitAsync(AckTimeout, _time).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    continue;
                }

                if (payload.Complete)
                {
                    Update(message, DeliveryState.Delivered);
                    return;
                }

                for (int i = 0; i < acknowledged.Length; i++)
                {
                    acknowledged[i] |= payload.HasFragment(i);
                }
            }

            Update(message, DeliveryState.NotConfirmed);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or HostLinkException or InvalidOperationException)
        {
            Update(message, DeliveryState.Failed, "A conexão com o dispositivo caiu durante o envio.");
        }
        finally
        {
            lock (_gate)
            {
                _awaitingAcks.Remove(message.MessageId);
            }
        }
    }

    private async Task DeliverStreamAsync(OutgoingMessage message, OutgoingLayer[] layers, ConversationKey key)
    {
        const int MaxRounds = 32;
        List<(int Layer, int Esi)> symbols = [];
        for (int layer = 0; layer < layers.Length; layer++)
        {
            for (int esi = 0; esi < layers[layer].InitialCount; esi++)
            {
                symbols.Add((layer, esi));
            }

            layers[layer].NextEsi = layers[layer].InitialCount;
        }

        int silent = 0;
        bool first = true;
        try
        {
            for (int round = 1; round <= MaxRounds; round++)
            {
                if (Transmitter is not { } transmitter)
                {
                    Update(message, DeliveryState.Failed, "Nenhum dispositivo conectado.");
                    return;
                }

                var ack = new TaskCompletionSource<AckPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (_gate)
                {
                    _awaitingAcks[message.MessageId] = (message.To, ack);
                }

                message.Attempt = round;
                message.FragmentsSent = 0;
                message.FragmentsToSend = symbols.Count;
                Update(message, DeliveryState.Sending);

                (int Layer, int Esi)[][] bursts = symbols.Chunk(StreamBurstSize).ToArray();
                for (int b = 0; b < bursts.Length; b++)
                {
                    (int Layer, int Esi)[] burst = bursts[b];
                    if (b > 0)
                    {
                        // Let the other side talk between bursts (§5.7).
                        await ListenAsync().ConfigureAwait(false);
                        if (ack.Task.IsCompletedSuccessfully)
                        {
                            if (ack.Task.Result.Complete)
                            {
                                Update(message, DeliveryState.Delivered);
                                return;
                            }

                            // A request made before this round ended is stale: wait for a fresh one.
                            ack = new TaskCompletionSource<AckPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
                            lock (_gate)
                            {
                                _awaitingAcks[message.MessageId] = (message.To, ack);
                            }
                        }
                    }

                    // The first burst carries the stream id; every later burst gets a fresh msg_id (§5.7).
                    uint burstId = first ? message.MessageId : _ids.Allocate();
                    first = false;
                    for (int i = 0; i < burst.Length; i++)
                    {
                        (int layer, int esi) = burst[i];
                        OutgoingLayer l = layers[layer];
                        var symbol = new StreamSymbol(message.MessageId, layer, layers.Length, esi, l.Length, CauchyCode.Symbol(l.Source, esi));
                        RadioHeader header = RadioHeader.Create(
                            RadioPacketType.Stream,
                            RadioPacketOptions.Fragment | RadioPacketOptions.Encrypted,
                            _me.Address,
                            message.To,
                            burstId,
                            (byte)i,
                            (byte)burst.Length,
                            Ttl);
                        TxResult result = await TransmitAsync(transmitter, PacketCipher.Seal(header, symbol.Encode(), key)).ConfigureAwait(false);
                        if (result.Status != HostStatus.Ok)
                        {
                            Update(message, DeliveryState.Failed, DescribeTxStatus(result.Status));
                            return;
                        }

                        message.FragmentsSent++;
                        if (message.FragmentsSent < message.FragmentsToSend)
                        {
                            Update(message, DeliveryState.Sending);
                        }
                    }
                }

                Update(message, DeliveryState.AwaitingAck);

                AckPayload? payload = null;
                try
                {
                    payload = await ack.Task.WaitAsync(AckTimeout, _time).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                }

                if (payload is { Complete: true })
                {
                    Update(message, DeliveryState.Delivered);
                    return;
                }

                symbols = [];
                if (payload is { Status: AckPayload.StatusStreamNeed })
                {
                    silent = 0;
                    for (int layer = 0; layer < layers.Length && layer < payload.Need.Length; layer++)
                    {
                        int need = Math.Min(payload.Need[layer], layers[layer].Source.Length);
                        if (need > 0)
                        {
                            symbols.AddRange(layers[layer].Fresh(need + 2).Select(esi => (layer, esi)));
                        }
                    }
                }
                else if (++silent >= MaxAttempts)
                {
                    break;
                }

                if (symbols.Count == 0)
                {
                    // No answer: a couple of repair symbols of the top layer prompt one (§5.7).
                    int top = layers.Length - 1;
                    symbols.AddRange(layers[top].Fresh(2).Select(esi => (top, esi)));
                }
            }

            Update(message, DeliveryState.NotConfirmed);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or HostLinkException or InvalidOperationException)
        {
            Update(message, DeliveryState.Failed, "A conexão com o dispositivo caiu durante o envio.");
        }
        finally
        {
            lock (_gate)
            {
                _awaitingAcks.Remove(message.MessageId);
            }
        }
    }

    private void OnStream(RadioHeader header, byte[] plaintext, ReceivedPacket packet)
    {
        if (StreamSymbol.TryDecode(plaintext) is not { } symbol)
        {
            return;
        }

        IncomingStream stream;
        byte[]? decoded = null;
        int decodedLayer = -1;
        bool added = false;
        bool complete = false;
        bool repeatAck = false;
        int version;
        int activity;
        int received = 0;
        int total = 0;
        lock (_gate)
        {
            DateTimeOffset now = _time.GetUtcNow();
            foreach (var stale in _streams.Where(s => now - s.Value.LastSeen > IncomingStream.Lifetime).Select(s => s.Key).ToList())
            {
                _streams.Remove(stale);
            }

            var keyOf = (header.Source, symbol.StreamId);
            if (!_streams.TryGetValue(keyOf, out stream!))
            {
                stream = new IncomingStream(header.Source, symbol.StreamId, symbol.LayerCount);
                _streams[keyOf] = stream;
            }

            stream.LastSeen = now;
            if (stream.LayerCount != symbol.LayerCount)
            {
                return;
            }

            stream.Activity++;
            activity = stream.Activity;
            if (stream.Done)
            {
                repeatAck = true;
            }
            else
            {
                CauchyDecoder decoder = stream.Decoders[symbol.Layer] ??= new CauchyDecoder(symbol.LayerLength);
                if (decoder.LayerLength != symbol.LayerLength)
                {
                    return;
                }

                added = decoder.Add(symbol.Esi, symbol.Symbol);
                if (added)
                {
                    stream.Version++;
                }

                if (decoder.CanDecode && symbol.Layer > stream.Shown)
                {
                    decoded = decoder.Decode();
                    decodedLayer = symbol.Layer;
                    stream.Shown = symbol.Layer;
                }

                if (stream.Shown == stream.LayerCount - 1)
                {
                    stream.Done = true;
                    complete = true;
                }

                foreach (CauchyDecoder? d in stream.Decoders)
                {
                    if (d is not null)
                    {
                        received += Math.Min(d.Count, d.K);
                        total += d.K;
                    }
                }
            }

            version = stream.Version;
        }

        if (decoded is not null && MessageContent.TryDecode(decoded) is { } content)
        {
            MessageReceived?.Invoke(this, new IncomingMessage(
                header.Source, symbol.StreamId, content, header.Hops, packet.Rssi, packet.Snr, packet.ReceivedAt, decodedLayer, symbol.LayerCount));
        }

        if (complete || repeatAck)
        {
            // The sender is usually still transmitting the rest of its burst and cannot hear
            // while it does: confirm after the burst's last packet or once the channel is quiet.
            bool lastOfBurst = header.FragmentIndex == header.FragmentCount - 1;
            _ = ConfirmStreamWhenQuietAsync(stream, activity, lastOfBurst ? TimeSpan.Zero : FragmentGap);
        }
        else if (added)
        {
            FragmentReceived?.Invoke(this, new IncomingProgress(header.Source, symbol.StreamId, received, total));
            _ = RequestStreamSymbolsAsync(stream, version);
        }
    }

    private async Task ConfirmStreamWhenQuietAsync(IncomingStream stream, int activity, TimeSpan delay)
    {
        if (delay > TimeSpan.Zero)
        {
            await Task.Delay(delay, _time).ConfigureAwait(false);
        }

        lock (_gate)
        {
            DateTimeOffset now = _time.GetUtcNow();
            bool newerPacket = delay > TimeSpan.Zero && stream.Activity != activity;
            if (newerPacket || (stream.LastAckAt is { } last && now - last < RepeatAckInterval))
            {
                return;
            }

            stream.LastAckAt = now;
        }

        await SendAckAsync(stream.Source, AckPayload.ForComplete(stream.StreamId)).ConfigureAwait(false);
    }

    private async Task RequestStreamSymbolsAsync(IncomingStream stream, int version)
    {
        await Task.Delay(FragmentGap, _time).ConfigureAwait(false);

        byte[] need = new byte[stream.LayerCount];
        lock (_gate)
        {
            if (stream.Done || stream.Version != version)
            {
                return;
            }

            for (int layer = 0; layer < need.Length; layer++)
            {
                // Layers below the one shown are no longer needed; one never seen needs everything.
                need[layer] = layer <= stream.Shown ? (byte)0
                    : stream.Decoders[layer] is { } d ? (byte)Math.Min(255, d.Needed)
                    : (byte)255;
            }
        }

        await SendAckAsync(stream.Source, AckPayload.ForStreamNeed(stream.StreamId, need)).ConfigureAwait(false);
    }

    private void OnData(RadioHeader header, byte[] plaintext, ReceivedPacket packet)
    {
        FragmentOutcome outcome;
        Reassembler.Entry entry;
        int version;
        int received = 0;
        bool newFragment = false;
        bool ackRequested = header.Flags.HasFlag(RadioPacketOptions.AckRequested);
        bool repeatAck = false;
        lock (_gate)
        {
            DateTimeOffset now = _time.GetUtcNow();
            int before = _reassembler.VersionOf(header.Source, header.MessageId);
            outcome = _reassembler.Add(header.Source, header.MessageId, header.FragmentIndex, header.FragmentCount, plaintext, now, out entry);
            version = entry.Version;
            newFragment = outcome == FragmentOutcome.Partial && version != before;
            received = entry.ReceivedCount;

            if (ackRequested && outcome == FragmentOutcome.Completed)
            {
                entry.LastAckAt = now;
            }
            else if (ackRequested && outcome == FragmentOutcome.Duplicate
                && (entry.LastAckAt is not { } last || now - last >= RepeatAckInterval))
            {
                entry.LastAckAt = now;
                repeatAck = true;
            }
        }

        switch (outcome)
        {
            case FragmentOutcome.Completed:
                if (MessageContent.TryDecode(entry.Content) is { } content)
                {
                    MessageReceived?.Invoke(this, new IncomingMessage(
                        header.Source, header.MessageId, content, header.Hops, packet.Rssi, packet.Snr, packet.ReceivedAt));
                }

                if (ackRequested)
                {
                    _ = SendAckAsync(header.Source, AckPayload.ForComplete(header.MessageId));
                }

                break;

            case FragmentOutcome.Duplicate when repeatAck:
                // Our earlier ACK was probably lost; confirm again.
                _ = SendAckAsync(header.Source, AckPayload.ForComplete(header.MessageId));
                break;

            case FragmentOutcome.Partial:
                if (newFragment)
                {
                    FragmentReceived?.Invoke(this, new IncomingProgress(header.Source, header.MessageId, received, entry.Count));
                }

                if (ackRequested)
                {
                    _ = ReportMissingFragmentsAsync(entry, version);
                }

                break;
        }
    }

    private async Task ReportMissingFragmentsAsync(Reassembler.Entry entry, int version)
    {
        await Task.Delay(FragmentGap, _time).ConfigureAwait(false);

        byte[] bitmap;
        lock (_gate)
        {
            if (entry.IsComplete || entry.Version != version)
            {
                return;
            }

            bitmap = AckPayload.Bitmap(entry.ReceivedMap());
        }

        await SendAckAsync(entry.Source, AckPayload.ForPartial(entry.MessageId, bitmap)).ConfigureAwait(false);
    }

    private void OnAck(RadioHeader header, byte[] plaintext)
    {
        if (AckPayload.TryDecode(plaintext) is not { } ack)
        {
            return;
        }

        lock (_gate)
        {
            if (_awaitingAcks.TryGetValue(ack.AckedMessageId, out var waiting) && waiting.To == header.Source)
            {
                waiting.Ack.TrySetResult(ack);
            }
        }
    }

    private async Task SendAckAsync(uint to, AckPayload ack)
    {
        if (Transmitter is not { } transmitter || _keyFor(to) is not { } key)
        {
            return;
        }

        try
        {
            RadioHeader header = RadioHeader.Create(RadioPacketType.Ack, RadioPacketOptions.Encrypted, _me.Address, to, _ids.Allocate(), ttl: Ttl);
            await TransmitAsync(transmitter, PacketCipher.Seal(header, ack.Encode(), key)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or HostLinkException or InvalidOperationException)
        {
            // The sender will time out and retry.
        }
    }

    private async Task<TxResult> TransmitAsync(IRadioTransmitter transmitter, byte[] packet)
    {
        // Talking over a burst we are hearing only collides with it; wait for its end.
        await WaitForClearChannelAsync().ConfigureAwait(false);
        await _radio.WaitAsync().ConfigureAwait(false);
        try
        {
            return await transmitter.TransmitAsync(packet).ConfigureAwait(false);
        }
        finally
        {
            _radio.Release();
        }
    }

    private void Update(OutgoingMessage message, DeliveryState state, string? reason = null)
    {
        message.State = state;
        message.FailureReason = reason;
        DeliveryChanged?.Invoke(this, message);
    }

    public void Dispose() => _radio.Dispose();

    private sealed class OutgoingLayer(int length, byte[][] source, int initialCount)
    {
        public int Length { get; } = length;

        public byte[][] Source { get; } = source;

        /// <summary>Source plus repair symbols of the first burst.</summary>
        public int InitialCount { get; } = initialCount;

        public int NextEsi { get; set; }

        /// <summary>Symbol ids not sent yet; once all 256 were used they start again from 0 (§5.7).</summary>
        public int[] Fresh(int count)
        {
            var esis = new int[count];
            for (int i = 0; i < count; i++)
            {
                esis[i] = NextEsi;
                NextEsi = (NextEsi + 1) % CauchyCode.MaxSymbols;
            }

            return esis;
        }
    }

    private sealed class IncomingStream(uint source, uint streamId, int layerCount)
    {
        public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

        public uint Source { get; } = source;

        public uint StreamId { get; } = streamId;

        public int LayerCount { get; } = layerCount;

        public CauchyDecoder?[] Decoders { get; } = new CauchyDecoder?[layerCount];

        /// <summary>Highest layer delivered to the app, or −1.</summary>
        public int Shown { get; set; } = -1;

        public bool Done { get; set; }

        public int Version { get; set; }

        /// <summary>Packets of this stream seen so far, duplicates included; tells when the channel went quiet.</summary>
        public int Activity { get; set; }

        public DateTimeOffset LastSeen { get; set; }

        public DateTimeOffset? LastAckAt { get; set; }
    }

    private static string DescribeTxStatus(HostStatus status) => status switch
    {
        HostStatus.AirtimeLimit => "O limite de tempo de ar do dispositivo foi atingido. Tente mais tarde.",
        HostStatus.QueueFull => "A fila de transmissão do dispositivo está cheia.",
        HostStatus.RadioFailure => "O rádio do dispositivo falhou ao transmitir.",
        _ => $"O dispositivo recusou a transmissão ({status}).",
    };
}
