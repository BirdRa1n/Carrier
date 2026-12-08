using System.Buffers.Binary;
using System.Collections.Concurrent;
using Carrier.Core.Protocol;

namespace Carrier.Core.Link;

/// <summary>The device answered a request with a non-OK status.</summary>
public sealed class HostLinkException(HostStatus status, string message) : Exception(message)
{
    public HostStatus Status { get; } = status;
}

/// <summary>
/// Speaks the host-link protocol (PROTOCOL.md §3) over an <see cref="IByteLink"/>:
/// assigns sequence numbers, matches responses to requests and raises events for
/// spontaneous device messages. Events are raised on the read-loop thread.
/// </summary>
public sealed class HostLinkClient : IRadioTransmitter, IAsyncDisposable
{
    public const byte SupportedProtocolVersion = 0;

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(2);

    // Transmissions answer only after the packet is on air, which can take seconds at SF12.
    private static readonly TimeSpan TransmitTimeout = TimeSpan.FromSeconds(15);

    private readonly IByteLink _link;
    private readonly HostFrameReader _reader = new();
    private readonly ConcurrentDictionary<byte, PendingRequest> _pending = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly TimeProvider _time;
    private Task? _readLoop;
    private int _nextSequence;
    private int _disconnected;

    public HostLinkClient(IByteLink link, TimeProvider? timeProvider = null)
    {
        _link = link;
        _time = timeProvider ?? TimeProvider.System;
    }

    public string LinkName => _link.Name;

    public event EventHandler<ReceivedPacket>? PacketReceived;

    public event EventHandler<DeviceLog>? LogReceived;

    public event EventHandler<DeviceError>? ErrorReceived;

    /// <summary>Raised once when the link closes; carries the cause, or null for a requested shutdown.</summary>
    public event EventHandler<Exception?>? Disconnected;

    public void Start()
    {
        _readLoop ??= Task.Run(ReadLoopAsync);
    }

    /// <summary>
    /// Sends HELLO until the device answers. Boards often reset when the port opens,
    /// so the first attempts may go unanswered while the firmware boots.
    /// </summary>
    public async Task<DeviceInfo> HandshakeAsync(int attempts = 5, CancellationToken cancellationToken = default)
    {
        Start();
        TimeoutException? last = null;

        for (int i = 0; i < attempts; i++)
        {
            try
            {
                HostFrame response = await RequestAsync(HostCommand.Hello, [SupportedProtocolVersion], TimeSpan.FromMilliseconds(800), cancellationToken).ConfigureAwait(false);
                DeviceInfo info = DeviceInfo.Parse(response.Payload);
                if (info.ProtocolVersion != SupportedProtocolVersion)
                {
                    throw new HostLinkException(HostStatus.InvalidParameter, $"Protocolo v{info.ProtocolVersion} não suportado (esperado v{SupportedProtocolVersion}).");
                }

                return info;
            }
            catch (TimeoutException ex)
            {
                last = ex;
            }
        }

        throw new TimeoutException("O dispositivo não respondeu ao HELLO.", last);
    }

    public async Task<RadioConfig> GetRadioAsync(CancellationToken cancellationToken = default)
    {
        HostFrame response = await RequestAsync(HostCommand.GetRadio, [], DefaultTimeout, cancellationToken).ConfigureAwait(false);
        return RadioConfig.Parse(response.Payload);
    }

    public Task SetRadioAsync(RadioConfig config, CancellationToken cancellationToken = default) =>
        RequestStatusAsync(HostCommand.SetRadio, config.Encode(), cancellationToken);

    public async Task<DeviceStats> GetStatsAsync(CancellationToken cancellationToken = default)
    {
        HostFrame response = await RequestAsync(HostCommand.GetStats, [], DefaultTimeout, cancellationToken).ConfigureAwait(false);
        return DeviceStats.Parse(response.Payload);
    }

    public async Task<IReadOnlyList<Neighbor>> GetNeighborsAsync(CancellationToken cancellationToken = default)
    {
        HostFrame response = await RequestAsync(HostCommand.GetNeighbors, [], DefaultTimeout, cancellationToken).ConfigureAwait(false);
        return Neighbor.ParseList(response.Payload);
    }

    public Task SetRelayAsync(bool enabled, CancellationToken cancellationToken = default) =>
        RequestStatusAsync(HostCommand.SetRelay, [enabled ? (byte)1 : (byte)0], cancellationToken);

    /// <summary>The first address is the user's own; the rest are groups (PROTOCOL.md §3.3).</summary>
    public Task SetAddressesAsync(IReadOnlyList<uint> addresses, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(addresses.Count, byte.MaxValue);

        byte[] payload = new byte[1 + (addresses.Count * 4)];
        payload[0] = (byte)addresses.Count;
        for (int i = 0; i < addresses.Count; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(1 + (i * 4)), addresses[i]);
        }

        return RequestStatusAsync(HostCommand.SetAddresses, payload, cancellationToken);
    }

    public async Task<TxResult> TransmitAsync(ReadOnlyMemory<byte> packet, CancellationToken cancellationToken = default)
    {
        if (packet.Length > PacketBudget.MaxPacketLength)
        {
            throw new ArgumentException($"Radio packets are limited to {PacketBudget.MaxPacketLength} bytes.", nameof(packet));
        }

        HostFrame response = await RequestAsync(HostCommand.Transmit, packet.ToArray(), TransmitTimeout, cancellationToken).ConfigureAwait(false);
        return TxResult.Parse(response.Payload);
    }

    public async ValueTask DisposeAsync()
    {
        if (!_shutdown.IsCancellationRequested)
        {
            await _shutdown.CancelAsync().ConfigureAwait(false);
        }

        await _link.DisposeAsync().ConfigureAwait(false);

        if (_readLoop is not null)
        {
            try
            {
                await _readLoop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        OnDisconnected(null);
        _shutdown.Dispose();
        _writeLock.Dispose();
    }

    private async Task RequestStatusAsync(byte command, byte[] payload, CancellationToken cancellationToken)
    {
        HostFrame response = await RequestAsync(command, payload, DefaultTimeout, cancellationToken).ConfigureAwait(false);
        var status = response.Payload.Length > 0 ? (HostStatus)response.Payload[0] : HostStatus.InvalidParameter;
        if (status != HostStatus.Ok)
        {
            throw new HostLinkException(status, $"O dispositivo recusou o comando 0x{command:X2}: {status}.");
        }
    }

    private async Task<HostFrame> RequestAsync(byte command, byte[] payload, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disconnected) != 0)
        {
            throw new InvalidOperationException("O link com o dispositivo está fechado.");
        }

        Start();

        byte sequence = AllocateSequence();
        var pending = new PendingRequest((byte)(command | HostCommand.ResponseFlag));
        _pending[sequence] = pending;

        try
        {
            byte[] wire = new HostFrame(command, sequence, payload).Encode();
            await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await _link.WriteAsync(wire, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }

            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
            timeoutSource.CancelAfter(timeout);
            try
            {
                return await pending.Completion.Task.WaitAsync(timeoutSource.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && !_shutdown.IsCancellationRequested)
            {
                throw new TimeoutException($"Sem resposta ao comando 0x{command:X2} em {timeout.TotalMilliseconds:0} ms.");
            }
        }
        finally
        {
            _pending.TryRemove(sequence, out _);
        }
    }

    private byte AllocateSequence()
    {
        // 1..255; 0 is reserved for spontaneous events.
        int next = Interlocked.Increment(ref _nextSequence);
        return (byte)((next % 255) + 1);
    }

    private async Task ReadLoopAsync()
    {
        byte[] buffer = new byte[512];
        Exception? failure = null;

        try
        {
            while (!_shutdown.IsCancellationRequested)
            {
                int read = await _link.ReadAsync(buffer, _shutdown.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    failure = _shutdown.IsCancellationRequested ? null : new IOException("O dispositivo fechou a conexão.");
                    break;
                }

                foreach (HostFrameReadResult result in _reader.Feed(buffer.AsSpan(0, read)))
                {
                    if (result.Frame is { } frame)
                    {
                        Dispatch(frame);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or ObjectDisposedException)
        {
            failure = _shutdown.IsCancellationRequested ? null : ex;
        }

        OnDisconnected(failure);
    }

    private void Dispatch(HostFrame frame)
    {
        try
        {
            switch (frame.Command)
            {
                case HostCommand.EventReceive:
                    PacketReceived?.Invoke(this, ReceivedPacket.Parse(frame.Payload, _time.GetUtcNow()));
                    return;
                case HostCommand.EventLog:
                    LogReceived?.Invoke(this, DeviceLog.Parse(frame.Payload));
                    return;
                case HostCommand.EventError:
                    DeviceError error = DeviceError.Parse(frame.Payload);
                    if (_pending.TryGetValue(error.ReferenceSequence, out PendingRequest? failed))
                    {
                        failed.Completion.TrySetException(new HostLinkException(error.Code, $"O dispositivo respondeu com erro: {error.Code}."));
                    }

                    ErrorReceived?.Invoke(this, error);
                    return;
            }

            if (frame.Sequence != 0
                && _pending.TryGetValue(frame.Sequence, out PendingRequest? pending)
                && pending.ExpectedCommand == frame.Command)
            {
                pending.Completion.TrySetResult(frame);
            }
        }
        catch (HostPayloadException)
        {
            // A malformed event is dropped; requests time out on their own.
        }
    }

    private void OnDisconnected(Exception? cause)
    {
        if (Interlocked.Exchange(ref _disconnected, 1) != 0)
        {
            return;
        }

        foreach (PendingRequest pending in _pending.Values)
        {
            pending.Completion.TrySetException(new IOException("O link com o dispositivo foi fechado.", cause));
        }

        Disconnected?.Invoke(this, cause);
    }

    private sealed class PendingRequest(byte expectedCommand)
    {
        public byte ExpectedCommand { get; } = expectedCommand;

        public TaskCompletionSource<HostFrame> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
