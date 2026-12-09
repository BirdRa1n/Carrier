namespace Carrier.Transport.Ble;

/// <summary>The Carrier GATT service (PROTOCOL.md §3.1). BLE carries the same COBS frames as the serial link.</summary>
public static class CarrierGatt
{
    public static readonly Guid Service = new("264f7996-024e-435b-8627-302907c86e2a");

    /// <summary>The app writes here, without response.</summary>
    public static readonly Guid Rx = new("cf05f6f3-8890-4985-b400-c980ed9f8ffb");

    /// <summary>The device notifies here.</summary>
    public static readonly Guid Tx = new("32ca8eb7-5f9c-4e0f-bd21-2814293b4520");
}

/// <summary>A Carrier device seen while scanning.</summary>
/// <param name="Address">The 48-bit Bluetooth address, which identifies the device across scans.</param>
public sealed record BleDeviceInfo(ulong Address, string Name, short Rssi)
{
    /// <summary>The address as Windows shows it, e.g. "A4:CF:12:34:56:78".</summary>
    public string AddressText => string.Join(':', BitConverter.GetBytes(Address).Take(6).Reverse().Select(b => b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)));
}

/// <summary>A BLE failure, with a message in Portuguese ready for the UI.</summary>
public sealed class BleException(string message, Exception? inner = null) : IOException(message, inner);
