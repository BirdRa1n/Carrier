using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Radios;

namespace Carrier.Transport.Ble;

/// <summary>
/// Finds Carrier devices that advertise the Carrier service (only ESP32 boards have Bluetooth).
/// Events are raised on a Windows thread-pool thread.
/// </summary>
public sealed class BleScanner : IDisposable
{
    private readonly BluetoothLEAdvertisementWatcher _watcher;

    public BleScanner()
    {
        _watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
        _watcher.AdvertisementFilter.Advertisement.ServiceUuids.Add(CarrierGatt.Service);
        _watcher.Received += OnReceived;
        _watcher.Stopped += (_, e) =>
        {
            if (e.Error != BluetoothError.Success)
            {
                Stopped?.Invoke(this, Describe(e.Error));
            }
        };
    }

    /// <summary>A Carrier device was seen (again); the same address repeats with fresh signal levels.</summary>
    public event EventHandler<BleDeviceInfo>? DeviceFound;

    /// <summary>Scanning stopped because of an error, described in Portuguese.</summary>
    public event EventHandler<string>? Stopped;

    public bool IsScanning => _watcher.Status == BluetoothLEAdvertisementWatcherStatus.Started;

    /// <summary>
    /// <c>null</c> when this PC can use Bluetooth LE, otherwise why not, in Portuguese.
    /// </summary>
    public static async Task<string?> CheckAvailabilityAsync()
    {
        try
        {
            BluetoothAdapter? adapter = await BluetoothAdapter.GetDefaultAsync();
            if (adapter is null)
            {
                return "Este computador não tem Bluetooth.";
            }

            if (!adapter.IsLowEnergySupported || !adapter.IsCentralRoleSupported)
            {
                return "O Bluetooth deste computador não suporta Bluetooth LE.";
            }

            Radio radio = await adapter.GetRadioAsync();
            return radio.State == RadioState.On ? null : "O Bluetooth está desligado. Ligue-o nas configurações do Windows.";
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            return "Não foi possível acessar o Bluetooth.";
        }
    }

    public void Start()
    {
        if (!IsScanning)
        {
            _watcher.Start();
        }
    }

    public void Stop()
    {
        if (IsScanning)
        {
            _watcher.Stop();
        }
    }

    public void Dispose()
    {
        _watcher.Received -= OnReceived;
        Stop();
    }

    private void OnReceived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
    {
        string name = string.IsNullOrWhiteSpace(args.Advertisement.LocalName) ? "Carrier" : args.Advertisement.LocalName;
        DeviceFound?.Invoke(this, new BleDeviceInfo(args.BluetoothAddress, name, args.RawSignalStrengthInDBm));
    }

    private static string Describe(BluetoothError error) => error switch
    {
        BluetoothError.RadioNotAvailable => "O Bluetooth está desligado. Ligue-o nas configurações do Windows.",
        BluetoothError.DisabledByPolicy or BluetoothError.DisabledByUser => "O Bluetooth está bloqueado nas configurações do Windows.",
        BluetoothError.NotSupported => "O Bluetooth deste computador não suporta Bluetooth LE.",
        _ => "A busca por dispositivos Bluetooth parou.",
    };
}
