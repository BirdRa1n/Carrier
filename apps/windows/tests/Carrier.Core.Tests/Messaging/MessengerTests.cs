using System.Text.Json;
using Carrier.Core.Crypto;
using Carrier.Core.Link;
using Carrier.Core.Messaging;
using Carrier.Core.Protocol;
using Carrier.Core.Tests.Crypto;

namespace Carrier.Core.Tests.Messaging;

public sealed class MessengerTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private readonly CarrierIdentity _alice = Vectors.Person("alice");
    private readonly CarrierIdentity _bob = Vectors.Person("bob");
    private readonly ConversationKey _aliceKey;
    private readonly ConversationKey _bobKey;
    private readonly Messenger _aliceMessenger;
    private readonly Messenger _bobMessenger;
    private readonly Air _air = new();

    public MessengerTests()
    {
        _aliceKey = ConversationKey.DeriveDirect(_alice, _bob.Public);
        _bobKey = ConversationKey.DeriveDirect(_bob, _alice.Public);

        _aliceMessenger = new Messenger(_alice, new Counter(), a => a == _bob.Address ? _aliceKey : null)
        {
            AckTimeout = TimeSpan.FromSeconds(1),
            FragmentGap = TimeSpan.FromMilliseconds(200),
            RepeatAckInterval = TimeSpan.FromMilliseconds(300),
            PacketAirtime = TimeSpan.FromMilliseconds(10),
            ListenWindow = TimeSpan.FromMilliseconds(30),
        };
        _bobMessenger = new Messenger(_bob, new Counter(), a => a == _alice.Address ? _bobKey : null)
        {
            AckTimeout = TimeSpan.FromSeconds(1),
            FragmentGap = TimeSpan.FromMilliseconds(200),
            RepeatAckInterval = TimeSpan.FromMilliseconds(300),
            PacketAirtime = TimeSpan.FromMilliseconds(10),
            ListenWindow = TimeSpan.FromMilliseconds(30),
        };

        _aliceMessenger.Transmitter = _air.Endpoint(_aliceMessenger, _bobMessenger);
        _bobMessenger.Transmitter = _air.Endpoint(_bobMessenger, _aliceMessenger);
    }

    [Fact]
    public async Task Text_message_is_delivered_and_acknowledged()
    {
        Task<IncomingMessage> received = NextMessage(_bobMessenger);
        Task<OutgoingMessage> settled = Settled(_aliceMessenger);

        _aliceMessenger.SendText(_bob.Address, "OlÃ¡, Bob!");

        IncomingMessage incoming = await received.WaitAsync(Wait);
        Assert.Equal(_alice.Address, incoming.From);
        Assert.Equal("OlÃ¡, Bob!", incoming.Content.Text);
        Assert.Equal(DeliveryState.Delivered, (await settled.WaitAsync(Wait)).State);
    }

    [Fact]
    public async Task Long_message_is_fragmented_as_in_the_vector()
    {
        JsonElement vector = Vectors.Cases("fragmentation.json").Single();
        byte[] plaintext = vector.GetProperty("input").Hex("plaintext");
        var fragments = vector.GetProperty("expected").GetProperty("fragments").EnumerateArray()
            .Select(f => Convert.FromHexString(f.GetString()!)).ToList();

        Task<IncomingMessage> received = NextMessage(_bobMessenger);
        _aliceMessenger.Send(_bob.Address, MessageContent.TryDecode(plaintext)!);

        IncomingMessage incoming = await received.WaitAsync(Wait);
        Assert.Equal(plaintext, incoming.Content.Encode());

        List<byte[]> data = _air.Sent.Where(p => p[0] == (byte)RadioPacketType.Data).ToList();
        Assert.Equal(fragments.Count, data.Count);
        for (int i = 0; i < data.Count; i++)
        {
            Assert.True(PacketCipher.TryOpen(data[i], _bobKey, out RadioHeader? header, out byte[]? chunk));
            Assert.Equal(i, header!.FragmentIndex);
            Assert.Equal(fragments[i], chunk);
        }
    }

    [Fact]
    public async Task Image_is_fragmented_as_in_the_vector_and_reports_progress()
    {
        JsonElement vector = Vectors.Case("content.json", "JPEG image 160x120");
        byte[] plaintext = vector.GetProperty("expected").Hex("plaintext");
        var fragments = vector.GetProperty("expected").GetProperty("fragments").EnumerateArray()
            .Select(f => Convert.FromHexString(f.GetString()!)).ToList();

        var sent = new List<(int Sent, int ToSend)>();
        _aliceMessenger.DeliveryChanged += (_, m) =>
        {
            if (m.State == DeliveryState.Sending)
            {
                lock (sent)
                {
                    sent.Add((m.FragmentsSent, m.FragmentsToSend));
                }
            }
        };
        var arriving = new List<IncomingProgress>();
        _bobMessenger.FragmentReceived += (_, p) =>
        {
            lock (arriving)
            {
                arriving.Add(p);
            }
        };

        Task<IncomingMessage> received = NextMessage(_bobMessenger);
        Task<OutgoingMessage> settled = Settled(_aliceMessenger);
        _aliceMessenger.Send(_bob.Address, MessageContent.TryDecode(plaintext)!);

        ImageContent image = (await received.WaitAsync(Wait)).Content.Image!;
        Assert.Equal(160, image.Width);
        Assert.Equal(DeliveryState.Delivered, (await settled.WaitAsync(Wait)).State);

        List<byte[]> data = _air.Sent.Where(p => p[0] == (byte)RadioPacketType.Data).ToList();
        Assert.Equal(fragments.Count, data.Count);
        for (int i = 0; i < data.Count; i++)
        {
            Assert.True(PacketCipher.TryOpen(data[i], _bobKey, out _, out byte[]? chunk));
            Assert.Equal(fragments[i], chunk);
        }

        // Sender: once before the first fragment, then after each one but the last.
        Assert.Equal([(0, 4), (1, 4), (2, 4), (3, 4)], sent);

        // Receiver: one report per new fragment until the message completes.
        Assert.Equal([1, 2, 3], arriving.OrderBy(p => p.Received).Select(p => p.Received));
        Assert.All(arriving, p => Assert.Equal(4, p.Count));
    }

    [Fact]
    public async Task Missing_fragment_is_reported_and_resent()
    {
        int dropped = 0;
        _air.Drop = packet => RadioHeader.TryParse(packet) is { Type: (byte)RadioPacketType.Data, FragmentIndex: 1 }
            && Interlocked.Exchange(ref dropped, 1) == 0;

        Task<IncomingMessage> received = NextMessage(_bobMessenger);
        Task<OutgoingMessage> settled = Settled(_aliceMessenger);
        _aliceMessenger.SendText(_bob.Address, new string('x', 600));

        Assert.Equal(new string('x', 600), (await received.WaitAsync(Wait)).Content.Text);
        Assert.Equal(DeliveryState.Delivered, (await settled.WaitAsync(Wait)).State);

        // Fragment 1 went out twice; the others only once.
        var dataIndexes = _air.Sent
            .Select(p => RadioHeader.TryParse(p)!)
            .Where(h => h.Type == (byte)RadioPacketType.Data)
            .Select(h => (int)h.FragmentIndex)
            .ToList();
        Assert.Equal(2, dataIndexes.Count(i => i == 1));
        Assert.Equal(1, dataIndexes.Count(i => i == 0));

        // Bob's first ACK was partial (status 1) with fragments 0 and 2 marked.
        byte[] firstAck = _air.Sent.First(p => p[0] == (byte)RadioPacketType.Ack);
        Assert.True(PacketCipher.TryOpen(firstAck, _aliceKey, out _, out byte[]? ack));
        AckPayload partial = AckPayload.TryDecode(ack)!;
        Assert.False(partial.Complete);
        Assert.True(partial.HasFragment(0));
        Assert.False(partial.HasFragment(1));
        Assert.True(partial.HasFragment(2));
    }

    [Fact]
    public async Task Lost_ack_is_repeated_when_the_message_is_resent()
    {
        int dropped = 0;
        _air.Drop = packet => packet[0] == (byte)RadioPacketType.Ack && Interlocked.Exchange(ref dropped, 1) == 0;
        int shown = 0;
        _bobMessenger.MessageReceived += (_, _) => Interlocked.Increment(ref shown);
        Task<OutgoingMessage> settled = Settled(_aliceMessenger);

        _aliceMessenger.SendText(_bob.Address, "chegou?");

        OutgoingMessage message = await settled.WaitAsync(Wait);
        Assert.Equal(DeliveryState.Delivered, message.State);
        Assert.Equal(2, message.Attempt);
        Assert.Equal(1, Volatile.Read(ref shown));
    }

    [Fact]
    public async Task Copies_of_a_complete_message_are_confirmed_at_most_once_per_interval()
    {
        Task<OutgoingMessage> settled = Settled(_aliceMessenger);
        _aliceMessenger.SendText(_bob.Address, "oi");
        Assert.Equal(DeliveryState.Delivered, (await settled.WaitAsync(Wait)).State);

        byte[] data = _air.Sent.Single(p => p[0] == (byte)RadioPacketType.Data);
        int AckCount() => _air.Sent.Count(p => p[0] == (byte)RadioPacketType.Ack);
        Assert.Equal(1, AckCount());

        // Three copies arriving over different paths right after the first ACK: no new ACK yet.
        for (int i = 0; i < 3; i++)
        {
            _bobMessenger.HandlePacket(new ReceivedPacket(DateTimeOffset.UtcNow, -90, 0, data));
        }

        await Task.Delay(100);
        Assert.Equal(1, AckCount());

        // After the interval, a resend is confirmed again, once.
        await Task.Delay(_bobMessenger.RepeatAckInterval + TimeSpan.FromMilliseconds(100));
        for (int i = 0; i < 3; i++)
        {
            _bobMessenger.HandlePacket(new ReceivedPacket(DateTimeOffset.UtcNow, -90, 0, data));
        }

        await Task.Delay(200);
        Assert.Equal(2, AckCount());
    }

    [Fact]
    public async Task Unanswered_message_ends_not_confirmed()
    {
        _air.Drop = _ => true;
        Task<OutgoingMessage> settled = Settled(_aliceMessenger);

        _aliceMessenger.SendText(_bob.Address, "alÃ´?");

        OutgoingMessage message = await settled.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(DeliveryState.NotConfirmed, message.State);
        Assert.Equal(Messenger.MaxAttempts, message.Attempt);
    }

    [Fact]
    public async Task Without_a_device_the_message_fails()
    {
        _aliceMessenger.Transmitter = null;
        Task<OutgoingMessage> settled = Settled(_aliceMessenger);

        _aliceMessenger.SendText(_bob.Address, "oi");

        OutgoingMessage message = await settled.WaitAsync(Wait);
        Assert.Equal(DeliveryState.Failed, message.State);
        Assert.NotNull(message.FailureReason);
    }

    [Fact]
    public void Packets_from_strangers_are_ignored()
    {
        using CarrierIdentity eve = CarrierIdentity.Generate();
        using var eveKey = ConversationKey.DeriveDirect(eve, _bob.Public);
        bool received = false;
        _bobMessenger.MessageReceived += (_, _) => received = true;

        RadioHeader header = RadioHeader.Create(RadioPacketType.Data, RadioPacketOptions.Encrypted, eve.Address, _bob.Address, 1);
        _bobMessenger.HandlePacket(new ReceivedPacket(DateTimeOffset.UtcNow, -40, 10, PacketCipher.Seal(header, [1, 65], eveKey)));

        Assert.False(received);
    }

    [Fact]
    public async Task Stream_photo_arrives_as_preview_then_full_and_is_confirmed()
    {
        (StreamLayer preview, StreamLayer full) = StreamLayers();
        var received = new List<IncomingMessage>();
        Task<IncomingMessage> fullReceived = NextFull(_bobMessenger, received);
        Task<OutgoingMessage> settled = Settled(_aliceMessenger);

        OutgoingMessage message = _aliceMessenger.SendStream(_bob.Address, [preview, full]);

        IncomingMessage incoming = await fullReceived.WaitAsync(Wait);
        Assert.True(message.IsStream);
        Assert.Equal(message.MessageId, incoming.MessageId);
        Assert.Equal(full.Content.Encode(), incoming.Content.Encode());
        Assert.Equal(DeliveryState.Delivered, (await settled.WaitAsync(Wait)).State);
        lock (received)
        {
            Assert.All(received.Where(m => m.IsPreview), m => Assert.Equal(preview.Content.Encode(), m.Content.Encode()));
        }

        List<byte[]> stream = _air.Sent.Where(p => p[0] == (byte)RadioPacketType.Stream).ToList();
        Assert.All(stream, p => Assert.Equal(PacketBudget.MaxPacketLength, p.Length));
    }

    [Theory]
    [InlineData(0.10)]
    [InlineData(0.30)]
    public async Task Stream_photo_completes_despite_random_loss(double loss)
    {
        (StreamLayer preview, StreamLayer full) = StreamLayers();
        var random = new Random(7);
        _air.Drop = p =>
        {
            lock (random)
            {
                return random.NextDouble() < loss;
            }
        };
        Task<IncomingMessage> fullReceived = NextFull(_bobMessenger, []);
        Task<OutgoingMessage> settled = Settled(_aliceMessenger);

        _aliceMessenger.SendStream(_bob.Address, [preview, full]);

        Assert.Equal(full.Content.Encode(), (await fullReceived.WaitAsync(Wait)).Content.Encode());
        Assert.Equal(DeliveryState.Delivered, (await settled.WaitAsync(Wait)).State);
    }

    [Fact]
    public async Task Stream_skips_the_preview_when_the_full_layer_decodes_first()
    {
        (StreamLayer preview, StreamLayer full) = StreamLayers();
        _air.Drop = p => p[0] == (byte)RadioPacketType.Stream
            && PacketCipher.TryOpen(p, _bobKey, out _, out byte[]? plain)
            && StreamSymbol.TryDecode(plain!)!.Layer == 0;
        var received = new List<IncomingMessage>();
        Task<IncomingMessage> fullReceived = NextFull(_bobMessenger, received);
        Task<OutgoingMessage> settled = Settled(_aliceMessenger);

        _aliceMessenger.SendStream(_bob.Address, [preview, full]);

        await fullReceived.WaitAsync(Wait);
        Assert.Equal(DeliveryState.Delivered, (await settled.WaitAsync(Wait)).State);
        lock (received)
        {
            Assert.Single(received);
        }
    }

    [Fact]
    public async Task Stream_receiver_asks_for_the_missing_symbol_count()
    {
        (StreamLayer preview, StreamLayer full) = StreamLayers(repair: 0);
        int dropped = 0;
        _air.Drop = p => p[0] == (byte)RadioPacketType.Stream
            && PacketCipher.TryOpen(p, _bobKey, out _, out byte[]? plain)
            && StreamSymbol.TryDecode(plain!)!.Layer == 1
            && Interlocked.Increment(ref dropped) <= 3;
        Task<IncomingMessage> fullReceived = NextFull(_bobMessenger, []);

        _aliceMessenger.SendStream(_bob.Address, [preview, full]);

        await fullReceived.WaitAsync(Wait);
        AckPayload nack = _air.Sent
            .Where(p => p[0] == (byte)RadioPacketType.Ack)
            .Select(p => PacketCipher.TryOpen(p, _aliceKey, out _, out byte[]? plain) ? AckPayload.TryDecode(plain!) : null)
            .First(a => a is { Status: AckPayload.StatusStreamNeed })!;
        Assert.Equal(new byte[] { 0, 3 }, nack.Need);
    }

    [Fact]
    public async Task Stream_is_sent_in_short_bursts()
    {
        (StreamLayer preview, StreamLayer full) = StreamLayers();
        Task<OutgoingMessage> settled = Settled(_aliceMessenger);

        _aliceMessenger.SendStream(_bob.Address, [preview, full]);

        Assert.Equal(DeliveryState.Delivered, (await settled.WaitAsync(Wait)).State);
        List<RadioHeader> stream = _air.Sent
            .Where(p => p[0] == (byte)RadioPacketType.Stream)
            .Select(p => RadioHeader.TryParse(p)!)
            .ToList();
        Assert.True(stream.Count > Messenger.StreamBurstSize);
        Assert.All(stream, h => Assert.InRange(h.FragmentCount, 1, Messenger.StreamBurstSize));
    }

    [Fact]
    public async Task Message_sent_while_a_photo_streams_is_delivered_between_bursts()
    {
        // A half-duplex channel: a node that is transmitting hears nothing, and overlapping
        // transmissions collide. Bob gives up quickly, so only the listen windows can save his message.
        _air.Airtime = TimeSpan.FromMilliseconds(15);
        _aliceMessenger.PacketAirtime = _bobMessenger.PacketAirtime = _air.Airtime;
        _aliceMessenger.ListenWindow = _bobMessenger.ListenWindow = TimeSpan.FromMilliseconds(80);
        _bobMessenger.AckTimeout = TimeSpan.FromMilliseconds(150);
        _aliceMessenger.FragmentGap = _bobMessenger.FragmentGap = TimeSpan.FromMilliseconds(400);

        (StreamLayer preview, StreamLayer full) = StreamLayers();
        Task<IncomingMessage> photo = NextFull(_bobMessenger, []);
        Task<IncomingMessage> reply = NextMessage(_aliceMessenger);
        Task<OutgoingMessage> photoSettled = Settled(_aliceMessenger);
        Task<OutgoingMessage> replySettled = Settled(_bobMessenger);

        _aliceMessenger.SendStream(_bob.Address, [preview, full]);
        await Task.Delay(100);
        _bobMessenger.SendText(_alice.Address, "Chegou?");

        Assert.Equal("Chegou?", (await reply.WaitAsync(Wait)).Content.Text);
        Assert.Equal(DeliveryState.Delivered, (await replySettled.WaitAsync(Wait)).State);
        await photo.WaitAsync(Wait);
        Assert.Equal(DeliveryState.Delivered, (await photoSettled.WaitAsync(Wait)).State);
    }

    private static (StreamLayer Preview, StreamLayer Full) StreamLayers(double repair = 0.25)
    {
        var random = new Random(3);
        byte[] small = new byte[1500];
        byte[] large = new byte[9000];
        random.NextBytes(small);
        random.NextBytes(large);
        return (
            new StreamLayer(MessageContent.FromImage(new ImageContent(ImageMime.Avif, 320, 200, small)), repair * 2),
            new StreamLayer(MessageContent.FromImage(new ImageContent(ImageMime.Avif, 1280, 800, large)), repair));
    }

    private static Task<IncomingMessage> NextFull(Messenger messenger, List<IncomingMessage> all)
    {
        var tcs = new TaskCompletionSource<IncomingMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        messenger.MessageReceived += (_, m) =>
        {
            lock (all)
            {
                all.Add(m);
            }

            if (!m.IsPreview)
            {
                tcs.TrySetResult(m);
            }
        };
        return tcs.Task;
    }

    public void Dispose()
    {
        _aliceMessenger.Dispose();
        _bobMessenger.Dispose();
        _aliceKey.Dispose();
        _bobKey.Dispose();
        _alice.Dispose();
        _bob.Dispose();
    }

    private static Task<IncomingMessage> NextMessage(Messenger messenger)
    {
        var tcs = new TaskCompletionSource<IncomingMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        messenger.MessageReceived += (_, m) => tcs.TrySetResult(m);
        return tcs.Task;
    }

    private static Task<OutgoingMessage> Settled(Messenger messenger)
    {
        var tcs = new TaskCompletionSource<OutgoingMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        messenger.DeliveryChanged += (_, m) =>
        {
            if (m.State is DeliveryState.Delivered or DeliveryState.NotConfirmed or DeliveryState.Failed)
            {
                tcs.TrySetResult(m);
            }
        };
        return tcs.Task;
    }

    private sealed class Counter : IMessageIdSource
    {
        private uint _next;

        public uint Allocate() => Interlocked.Increment(ref _next);
    }

    /// <summary>
    /// Carries packets between two messengers, optionally losing some. With an <see cref="Airtime"/>,
    /// it behaves like a half-duplex radio channel: a packet arrives after its airtime, and is lost
    /// if the receiver was transmitting meanwhile or another transmission overlapped it.
    /// </summary>
    private sealed class Air
    {
        private readonly Lock _gate = new();
        private readonly List<byte[]> _sent = [];
        private readonly List<(Messenger Sender, DateTime Start, DateTime End)> _transmissions = [];

        public Func<byte[], bool> Drop { get; set; } = _ => false;

        public TimeSpan Airtime { get; set; } = TimeSpan.Zero;

        public List<byte[]> Sent
        {
            get
            {
                lock (_gate)
                {
                    return [.. _sent];
                }
            }
        }

        public IRadioTransmitter Endpoint(Messenger sender, Messenger receiver) => new Link(this, sender, receiver);

        private sealed class Link(Air air, Messenger sender, Messenger receiver) : IRadioTransmitter
        {
            public async Task<TxResult> TransmitAsync(ReadOnlyMemory<byte> packet, CancellationToken cancellationToken = default)
            {
                byte[] bytes = packet.ToArray();
                DateTime start = DateTime.UtcNow;
                lock (air._gate)
                {
                    air._sent.Add(bytes);
                    air._transmissions.Add((sender, start, start + air.Airtime));
                }

                bool collided = false;
                if (air.Airtime > TimeSpan.Zero)
                {
                    await Task.Delay(air.Airtime, cancellationToken);
                    DateTime end = DateTime.UtcNow;
                    lock (air._gate)
                    {
                        // Any other transmission overlapping this one: the receiver's own (it cannot
                        // listen while it talks) or a third party's (a collision).
                        collided = air._transmissions.Any(t => t.Sender != sender && t.Start < end && t.End > start);
                    }
                }

                if (!collided && !air.Drop(bytes))
                {
                    _ = Task.Run(() => receiver.HandlePacket(new ReceivedPacket(DateTimeOffset.UtcNow, -40, 10, bytes)), cancellationToken);
                }

                return new TxResult(HostStatus.Ok, air.Airtime);
            }
        }
    }
}
