using System.IO.Ports;
using System.Threading.Channels;
using Carrier.Core.Link;

namespace Carrier.Transport.Serial;

/// <summary>
/// <see cref="IByteLink"/> over a USB serial port (PROTOCOL.md §3.1: 115200 baud, 8N1).
/// DTR and RTS stay de-asserted so ESP32/ESP8266 auto-reset circuits are not triggered
/// on purpose; some drivers still reset the board on open, which the handshake tolerates.
/// </summary>
/// <remarks>
/// Reads run on a dedicated thread with blocking <see cref="SerialPort.Read(byte[], int, int)"/>
/// calls. <c>SerialStream.ReadAsync</c> issues the overlapped read from a short-lived pool
/// thread, and the CH340 driver cancels every such read as soon as that thread goes idle
/// (ERROR_OPERATION_ABORTED), so the async path never delivers data on those adapters.
/// </remarks>
public sealed class SerialPortLink : IByteLink
{
    public const int BaudRate = 115200;

    /// <summary>How long <see cref="OpenAsync"/> keeps retrying a port another program holds.</summary>
    public static readonly TimeSpan DefaultBusyRetry = TimeSpan.FromSeconds(5);

    private const int ReadPollMilliseconds = 250;

    private static readonly TimeSpan BusyRetryDelay = TimeSpan.FromMilliseconds(250);

    private readonly SerialPort _port;
    private readonly Channel<byte[]> _incoming = Channel.CreateUnbounded<byte[]>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });

    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private ReadOnlyMemory<byte> _leftover;
    private volatile bool _closing;

    private SerialPortLink(SerialPort port)
    {
        _port = port;
        var reader = new Thread(ReadLoop)
        {
            IsBackground = true,
            Name = $"Serial reader {port.PortName}",
        };
        reader.Start();
    }

    public string Name => _port.PortName;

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
            ReadTimeout = ReadPollMilliseconds,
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
        if (_leftover.IsEmpty)
        {
            try
            {
                _leftover = await _incoming.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (ChannelClosedException ex)
            {
                if (ex.InnerException is not null)
                {
                    throw new IOException($"{Name}: leitura interrompida.", ex.InnerException);
                }

                return 0;
            }
        }

        int count = Math.Min(buffer.Length, _leftover.Length);
        _leftover[..count].CopyTo(buffer);
        _leftover = _leftover[count..];
        return count;
    }

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        byte[] bytes = data.ToArray();
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Blocking write on a pool thread, for the same driver reason as the reader.
            await Task.Run(() => _port.Write(bytes, 0, bytes.Length), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        _closing = true;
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

        _port.Dispose();
        _incoming.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }

    private void ReadLoop()
    {
        byte[] buffer = new byte[1024];
        while (!_closing)
        {
            try
            {
                int read = _port.Read(buffer, 0, buffer.Length);
                if (read > 0)
                {
                    _incoming.Writer.TryWrite(buffer.AsSpan(0, read).ToArray());
                }
            }
            catch (TimeoutException)
            {
                // Nothing arrived within the poll interval; check for shutdown and read again.
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or ObjectDisposedException or OperationCanceledException)
            {
                // Closed by DisposeAsync (clean end) or the device vanished (cable unplugged).
                _incoming.Writer.TryComplete(_closing ? null : ex);
                return;
            }
        }

        _incoming.Writer.TryComplete();
    }
}
