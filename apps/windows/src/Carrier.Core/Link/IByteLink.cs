namespace Carrier.Core.Link;

/// <summary>
/// A raw, bidirectional byte stream to a device (serial port, BLE, or a test double).
/// Framing is handled by <see cref="HostLinkClient"/>.
/// </summary>
public interface IByteLink : IAsyncDisposable
{
    /// <summary>Display name, e.g. "COM3".</summary>
    string Name { get; }

    /// <summary>Reads available bytes. Returns 0 when the link is closed.</summary>
    ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken);

    ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken);
}
