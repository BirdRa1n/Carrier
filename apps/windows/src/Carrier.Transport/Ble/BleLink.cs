using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Channels;
using Carrier.Core.Link;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

namespace Carrier.Transport.Ble;

/// <summary>
/// <see cref="IByteLink"/> over the Carrier GATT service (PROTOCOL.md §3.1): writes go to RX
/// without response, split to the negotiated ATT payload size; notifications from TX are read
/// back. A COBS frame may span several writes or notifications, which the framing layer handles.
/// </summary>
public sealed class BleLink : IByteLink
{
    /// <summary>ATT header bytes subtracted from the PDU size for a write's payload.</summary>
    private const int AttOverhead = 3;

    private readonly BluetoothLEDevice _device;
    private readonly GattSession _session;
    private readonly GattDeviceService _service;
    private readonly GattCharacteristic _rx;
    private readonly GattCharacteristic _tx;
    private readonly Channel<byte[]> _incoming = Channel.CreateUnbounded<byte[]>(
        new UnboundedChannelOptions { SingleReader = true });

    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private ReadOnlyMemory<byte> _leftover;
    private int _closed;

    private BleLink(BluetoothLEDevice device, GattSession session, GattDeviceService service, GattCharacteristic rx, GattCharacteristic tx, string name)
    {
        _device = device;
        _session = session;
        _service = service;
        _rx = rx;
        _tx = tx;
        Name = name;
        _tx.ValueChanged += OnValueChanged;
        _device.ConnectionStatusChanged += OnConnectionStatusChanged;
    }

    /// <summary>The device's advertised name, e.g. "Carrier-34FB".</summary>
    public string Name { get; }

    public ulong Address => _device.BluetoothAddress;

    /// <summary>Connects, finds the Carrier service and subscribes to TX notifications.</summary>
    public static async Task<BleLink> ConnectAsync(ulong address, string? name = null, CancellationToken cancellationToken = default)
    {
        BluetoothLEDevice? device = await BluetoothLEDevice.FromBluetoothAddressAsync(address).AsTask(cancellationToken).ConfigureAwait(false)
            ?? throw new BleException("O dispositivo Bluetooth não foi encontrado. Ele está ligado e por perto?");

        GattSession? session = null;
        GattDeviceService? service = null;
        try
        {
            GattDeviceServicesResult services = await GetServicesAsync(device, cancellationToken).ConfigureAwait(false);
            if (services.Status == GattCommunicationStatus.Unreachable)
            {
                throw new BleException("O dispositivo Bluetooth não respondeu. Ele está ligado e por perto?");
            }

            if (services.Status != GattCommunicationStatus.Success || services.Services.Count == 0)
            {
                throw new BleException("O dispositivo não tem o serviço Carrier. O firmware está atualizado?");
            }

            service = services.Services[0];
            GattCharacteristic rx = await FindAsync(service, CarrierGatt.Rx, cancellationToken).ConfigureAwait(false);
            GattCharacteristic tx = await FindAsync(service, CarrierGatt.Tx, cancellationToken).ConfigureAwait(false);

            // Keeps the link up between our writes; without it Windows may drop an idle connection.
            session = await GattSession.FromDeviceIdAsync(device.BluetoothDeviceId).AsTask(cancellationToken).ConfigureAwait(false);
            session.MaintainConnection = true;

            var link = new BleLink(device, session, service, rx, tx, name ?? (string.IsNullOrWhiteSpace(device.Name) ? "Carrier BLE" : device.Name));
            GattCommunicationStatus subscribed = await tx
                .WriteClientCharacteristicConfigurationDescriptorAsync(GattClientCharacteristicConfigurationDescriptorValue.Notify)
                .AsTask(cancellationToken).ConfigureAwait(false);
            if (subscribed != GattCommunicationStatus.Success)
            {
                await link.DisposeAsync().ConfigureAwait(false);
                throw new BleException("Não foi possível receber dados do dispositivo por Bluetooth.");
            }

            return link;
        }
        catch (Exception ex) when (ex is not BleException and not OperationCanceledException)
        {
            Release(device, session, service);
            throw new BleException(ex.HResult == unchecked((int)0x80070016) || string.IsNullOrWhiteSpace(ex.Message)
                ? "O dispositivo Bluetooth não respondeu. Aproxime o computador da placa e tente de novo."
                : $"Não foi possível conectar por Bluetooth: {ex.Message.Trim()}", ex);
        }
        catch
        {
            Release(device, session, service);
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
                    throw new IOException($"{Name}: a conexão Bluetooth caiu.", ex.InnerException);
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
        // One frame at a time, so the chunks of two frames never interleave.
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            int chunk = Math.Max(20, _session.MaxPduSize - AttOverhead);
            for (int offset = 0; offset < data.Length; offset += chunk)
            {
                if (Volatile.Read(ref _closed) != 0)
                {
                    throw new BleException("A conexão Bluetooth caiu.");
                }

                byte[] piece = data.Slice(offset, Math.Min(chunk, data.Length - offset)).ToArray();
                GattWriteResult result = await _rx
                    .WriteValueWithResultAsync(piece.AsBuffer(), GattWriteOption.WriteWithoutResponse)
                    .AsTask(cancellationToken).ConfigureAwait(false);
                if (result.Status != GattCommunicationStatus.Success)
                {
                    throw new BleException("Não foi possível enviar ao dispositivo por Bluetooth.");
                }
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        Close(error: null);
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Discovers the Carrier service. The first GATT request right after connecting sometimes fails
    /// (the link is still being set up, more often with a weak signal), so it is retried a few times.
    /// </summary>
    private static async Task<GattDeviceServicesResult> GetServicesAsync(BluetoothLEDevice device, CancellationToken cancellationToken)
    {
        const int attempts = 4;
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                GattDeviceServicesResult result = await device
                    .GetGattServicesForUuidAsync(CarrierGatt.Service, BluetoothCacheMode.Uncached)
                    .AsTask(cancellationToken).ConfigureAwait(false);
                if (result.Status == GattCommunicationStatus.Success || attempt == attempts)
                {
                    return result;
                }
            }
            catch (System.Runtime.InteropServices.COMException) when (attempt < attempts)
            {
                // Retried below.
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500 * attempt), cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<GattCharacteristic> FindAsync(GattDeviceService service, Guid uuid, CancellationToken cancellationToken)
    {
        GattCharacteristicsResult result = await service
            .GetCharacteristicsForUuidAsync(uuid, BluetoothCacheMode.Uncached)
            .AsTask(cancellationToken).ConfigureAwait(false);
        return result.Status == GattCommunicationStatus.Success && result.Characteristics.Count > 0
            ? result.Characteristics[0]
            : throw new BleException("O dispositivo não tem o serviço Carrier. O firmware está atualizado?");
    }

    private static void Release(BluetoothLEDevice device, GattSession? session, GattDeviceService? service)
    {
        service?.Dispose();
        session?.Dispose();
        device.Dispose();
    }

    private void OnValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        if (args.CharacteristicValue.Length > 0)
        {
            _incoming.Writer.TryWrite(args.CharacteristicValue.ToArray());
        }
    }

    private void OnConnectionStatusChanged(BluetoothLEDevice sender, object args)
    {
        if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected)
        {
            Close(new BleException("A conexão Bluetooth caiu."));
        }
    }

    private void Close(Exception? error)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }

        _tx.ValueChanged -= OnValueChanged;
        _device.ConnectionStatusChanged -= OnConnectionStatusChanged;
        _incoming.Writer.TryComplete(error);
        Release(_device, _session, _service);
    }
}
