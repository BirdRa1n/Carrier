using Carrier.Core.Protocol;

namespace Carrier.Core.Link;

/// <summary>Puts a complete radio packet (PROTOCOL.md §4) on air through the device.</summary>
public interface IRadioTransmitter
{
    /// <summary>Completes after the device reports the transmission (TX_RESULT).</summary>
    Task<TxResult> TransmitAsync(ReadOnlyMemory<byte> packet, CancellationToken cancellationToken = default);
}
