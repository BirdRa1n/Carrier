using System.Threading.Channels;
using Carrier.Core.Link;
using Carrier.Core.Protocol;

namespace Carrier.Core.Tests.Link;

/// <summary>In-memory device that decodes the app's frames and answers through a handler.</summary>
internal sealed class FakeDevice : IByteLink
{
    private readonly Channel<byte[]> _toApp = Channel.CreateUnbounded<byte[]>();
    private readonly HostFrameReader _reader = new();
    private byte[] _pendingRead = [];
    private int _pendingOffset;

    public string Name => "FAKE";

    /// <summary>Returns the frames to send back for each request (may be empty to simulate silence).</summary>
    public Func<HostFrame, IEnumerable<HostFrame>> Handler { get; set; } = _ => [];

    public List<HostFrame> Received { get; } = [];

    public void Emit(HostFrame frame) => _toApp.Writer.TryWrite(frame.Encode());

    public void EmitRaw(byte[] bytes) => _toApp.Writer.TryWrite(bytes);

    public void Close() => _toApp.Writer.TryComplete();

    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        if (_pendingOffset >= _pendingRead.Length)
        {
            try
            {
                _pendingRead = await _toApp.Reader.ReadAsync(cancellationToken);
            }
            catch (ChannelClosedException)
            {
                return 0;
            }

            _pendingOffset = 0;
        }

        int count = Math.Min(buffer.Length, _pendingRead.Length - _pendingOffset);
        _pendingRead.AsMemory(_pendingOffset, count).CopyTo(buffer);
        _pendingOffset += count;
        return count;
    }

    public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        foreach (HostFrameReadResult result in _reader.Feed(data.Span))
        {
            if (result.Frame is { } frame)
            {
                Received.Add(frame);
                foreach (HostFrame reply in Handler(frame))
                {
                    Emit(reply);
                }
            }
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        Close();
        return ValueTask.CompletedTask;
    }

    public static byte[] InfoPayload(string firmware = "0.1.0", uint nodeId = 0x7C10AB12, byte protocol = 0)
    {
        byte[] fw = System.Text.Encoding.UTF8.GetBytes(firmware);
        byte[] payload = new byte[9 + fw.Length];
        payload[0] = protocol;
        payload[1] = (byte)DeviceHardware.Esp32;
        BitConverter.TryWriteBytes(payload.AsSpan(2), nodeId);
        payload[6] = (byte)(DeviceCapabilities.Ble | DeviceCapabilities.Relay);
        payload[7] = 255;
        payload[8] = (byte)fw.Length;
        fw.CopyTo(payload, 9);
        return payload;
    }
}
