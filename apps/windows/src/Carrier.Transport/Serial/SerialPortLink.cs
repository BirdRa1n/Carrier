using System.IO.Ports;
using Carrier.Core.Link;

namespace Carrier.Transport.Serial;

/// <summary>
/// <see cref="IByteLink"/> over a USB serial port (PROTOCOL.md §3.1: 115200 baud, 8N1).
/// DTR and RTS stay de-asserted so ESP32/ESP8266 auto-reset circuits are not triggered
/// on purpose; some drivers still reset the board on open, which the handshake tolerates.
/// </summary>
public sealed class SerialPortLink : IByteLink
{
    public const int BaudRate = 115200;

    private readonly SerialPort _port;
    private readonly Stream _stream;

    private SerialPortLink(SerialPort port)
    {
        _port = port;
        _stream = port.BaseStream;
    }

    public string Name => _port.PortName;

    /// <summary>How long <see cref="OpenAsync"/> keeps retrying a port another program holds.</summary>
    public static readonly TimeSpan DefaultBusyRetry = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan BusyRetryDelay = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Opens the port, retrying while Windows reports it as in use. Other programs (serial
    /// monitors, vendor tools) often hold a COM port only for a moment, so one "access denied"
    /// is not a reason to give up.
    /// </summary>
    public static async Task<SerialPortLink> OpenAsync(
        string portName, TimeSpan? busyRetry = null, CancellationToken cancellationToken = default)
    {
        DateTime deadline = DateTime.UtcNow + (busyRetry ?? DefaultBusyRetry);
        while (true)
        {
            try
            {
                return await Task.Run(() => Open(portName), cancellationToken).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException) when (DateTime.UtcNow + BusyRetryDelay < deadline)
            {
                await Task.Delay(BusyRetryDelay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public static SerialPortLink Open(string portName)
    {
        var port = new SerialPort(portName, BaudRate, Parity.None, 8, StopBits.One)
        {
            Handshake = Handshake.None,
            DtrEnable = false,
            RtsEnable = false,
            ReadBufferSize = 8192,
            WriteBufferSize = 4096,
            WriteTimeout = 2000,
        };

        try
        {
            port.Open();
            port.DiscardInBuffer();
            return new SerialPortLink(port);
        }
        catch
        {
            port.Dispose();
            throw;
        }
    }

    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        // SerialPort's stream ignores cancellation tokens; closing the port ends a pending read.
        await using CancellationTokenRegistration registration = cancellationToken.Register(Close);
        return await _stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        await _stream.WriteAsync(data, cancellationToken).ConfigureAwait(false);
        await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync()
    {
        Close();
        _port.Dispose();
        return ValueTask.CompletedTask;
    }

    private void Close()
    {
        try
        {
            if (_port.IsOpen)
            {
                _port.Close();
            }
        }
        catch (IOException)
        {
            // The device may already be gone (cable unplugged).
        }
    }
}
