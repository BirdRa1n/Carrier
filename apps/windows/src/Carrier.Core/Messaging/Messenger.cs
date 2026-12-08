using Carrier.Core.Crypto;
using Carrier.Core.Link;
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
}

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
    DateTimeOffset ReceivedAt);

/// <summary>
/// End-to-end messaging over the radio (PROTOCOL.md §5): encrypts and fragments outgoing
/// messages, waits for ACKs and resends missing fragments; decrypts, reassembles and
/// acknowledges incoming ones. Events are raised on background threads.
/// </summary>
public sealed class Messenger : IDisposable
{
    public const int MaxAttempts = 4;

    /// <summary>Upper bound of the random delay a relay waits before repeating a packet (§4.3).</summary>
    private static readonly TimeSpan RelayDelay = TimeSpan.FromMilliseconds(500);

    private readonly CarrierIdentity _me;
    private readonly IMessageIdSource _ids;
    private readonly Func<uint, ConversationKey?> _keyFor;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private readonly Reassembler _reassembler = new();
    private readonly Dictionary<uint, (uint To, TaskCompletionSource<AckPayload> Ack)> _awaitingAcks = [];
    private readonly SemaphoreSlim _radio = new(1, 1);
    private TimeSpan? _ackTimeout;
    private TimeSpan? _fragmentGap;
    private TimeSpan? _repeatAckInterval;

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

    /// <summary>Processes a packet the device delivered (RX event).</summary>
    public void HandlePacket(ReceivedPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);

        RadioHeader? header = RadioHeader.TryParse(packet.Packet);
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

    private static string DescribeTxStatus(HostStatus status) => status switch
    {
        HostStatus.AirtimeLimit => "O limite de tempo de ar do dispositivo foi atingido. Tente mais tarde.",
        HostStatus.QueueFull => "A fila de transmissão do dispositivo está cheia.",
        HostStatus.RadioFailure => "O rádio do dispositivo falhou ao transmitir.",
        _ => $"O dispositivo recusou a transmissão ({status}).",
    };
}
