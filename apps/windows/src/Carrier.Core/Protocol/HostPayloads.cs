using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Carrier.Core.Protocol;

/// <summary>Status codes shared by responses and ERROR events (PROTOCOL.md §3.4).</summary>
public enum HostStatus : byte
{
    Ok = 0,
    BadCrc = 1,
    UnknownCommand = 2,
    InvalidParameter = 3,
    QueueFull = 4,
    AirtimeLimit = 5,
    RadioFailure = 6,
}

public enum DeviceHardware : byte
{
    Unknown = 0,
    Esp32 = 1,
    Esp8266 = 2,
}

[Flags]
public enum DeviceCapabilities : byte
{
    None = 0,
    Ble = 1 << 0,
    Relay = 1 << 1,
}

public enum DeviceLogLevel : byte
{
    Debug = 0,
    Info = 1,
    Warning = 2,
    Error = 3,
}

/// <summary>Malformed payload received from the device.</summary>
public sealed class HostPayloadException(string message) : FormatException(message);

/// <summary>INFO response to HELLO (PROTOCOL.md §3.3).</summary>
public sealed record DeviceInfo(
    byte ProtocolVersion,
    DeviceHardware Hardware,
    uint NodeId,
    DeviceCapabilities Capabilities,
    byte MaxPacketLength,
    string FirmwareVersion)
{
    public string NodeIdText => NodeId.ToString("X8", CultureInfo.InvariantCulture);

    public string HardwareName => Hardware switch
    {
        DeviceHardware.Esp32 => "ESP32",
        DeviceHardware.Esp8266 => "ESP8266",
        _ => "Desconhecido",
    };

    public static DeviceInfo Parse(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 9 || payload.Length < 9 + payload[8])
        {
            throw new HostPayloadException("INFO payload is too short.");
        }

        return new DeviceInfo(
            payload[0],
            (DeviceHardware)payload[1],
            BinaryPrimitives.ReadUInt32LittleEndian(payload[2..]),
            (DeviceCapabilities)payload[6],
            payload[7],
            Encoding.UTF8.GetString(payload.Slice(9, payload[8])));
    }
}

/// <summary>Radio parameters (PROTOCOL.md §3.5), 14 bytes on the wire.</summary>
public sealed record RadioConfig(
    uint FrequencyHz,
    uint BandwidthHz,
    byte SpreadingFactor,
    byte CodingRate,
    sbyte TxPowerDbm,
    byte SyncWord,
    ushort Preamble)
{
    public const int EncodedLength = 14;

    public static RadioConfig Default { get; } = new(433_000_000, 125_000, 9, 5, 14, 0x12, 8);

    /// <summary>Human-readable summary, e.g. "433,000 MHz · SF9 · 125 kHz · 14 dBm".</summary>
    public string Summary(CultureInfo? culture = null)
    {
        culture ??= CultureInfo.GetCultureInfo("pt-BR");
        string mhz = (FrequencyHz / 1_000_000.0).ToString("0.000", culture);
        string khz = (BandwidthHz / 1000.0).ToString("0.#", culture);
        return $"{mhz} MHz · SF{SpreadingFactor} · {khz} kHz · {TxPowerDbm} dBm";
    }

    public byte[] Encode()
    {
        byte[] output = new byte[EncodedLength];
        BinaryPrimitives.WriteUInt32LittleEndian(output, FrequencyHz);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(4), BandwidthHz);
        output[8] = SpreadingFactor;
        output[9] = CodingRate;
        output[10] = unchecked((byte)TxPowerDbm);
        output[11] = SyncWord;
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(12), Preamble);
        return output;
    }

    public static RadioConfig Parse(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < EncodedLength)
        {
            throw new HostPayloadException("RADIO payload is too short.");
        }

        return new RadioConfig(
            BinaryPrimitives.ReadUInt32LittleEndian(payload),
            BinaryPrimitives.ReadUInt32LittleEndian(payload[4..]),
            payload[8],
            payload[9],
            unchecked((sbyte)payload[10]),
            payload[11],
            BinaryPrimitives.ReadUInt16LittleEndian(payload[12..]));
    }
}

/// <summary>STATS response (PROTOCOL.md §3.3).</summary>
public sealed record DeviceStats(
    TimeSpan Uptime,
    uint Received,
    uint Transmitted,
    uint Relayed,
    uint DuplicatesDropped,
    TimeSpan AirtimeLastHour)
{
    public static DeviceStats Parse(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 24)
        {
            throw new HostPayloadException("STATS payload is too short.");
        }

        return new DeviceStats(
            TimeSpan.FromSeconds(BinaryPrimitives.ReadUInt32LittleEndian(payload)),
            BinaryPrimitives.ReadUInt32LittleEndian(payload[4..]),
            BinaryPrimitives.ReadUInt32LittleEndian(payload[8..]),
            BinaryPrimitives.ReadUInt32LittleEndian(payload[12..]),
            BinaryPrimitives.ReadUInt32LittleEndian(payload[16..]),
            TimeSpan.FromMilliseconds(BinaryPrimitives.ReadUInt32LittleEndian(payload[20..])));
    }
}

/// <summary>One entry of the NEIGHBORS response (PROTOCOL.md §3.3).</summary>
public sealed record Neighbor(uint NodeId, short Rssi, double Snr, TimeSpan LastSeen)
{
    private const int EntryLength = 9;

    public string NodeIdText => NodeId.ToString("X8", CultureInfo.InvariantCulture);

    public static IReadOnlyList<Neighbor> ParseList(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 1 || payload.Length < 1 + (payload[0] * EntryLength))
        {
            throw new HostPayloadException("NEIGHBORS payload is too short.");
        }

        var neighbors = new List<Neighbor>(payload[0]);
        for (int i = 0; i < payload[0]; i++)
        {
            ReadOnlySpan<byte> entry = payload.Slice(1 + (i * EntryLength), EntryLength);
            neighbors.Add(new Neighbor(
                BinaryPrimitives.ReadUInt32LittleEndian(entry),
                BinaryPrimitives.ReadInt16LittleEndian(entry[4..]),
                unchecked((sbyte)entry[6]) / 4.0,
                TimeSpan.FromSeconds(BinaryPrimitives.ReadUInt16LittleEndian(entry[7..]))));
        }

        return neighbors;
    }
}

/// <summary>TX_RESULT response, sent after the transmission (PROTOCOL.md §3.3).</summary>
public sealed record TxResult(HostStatus Status, TimeSpan Airtime)
{
    public static TxResult Parse(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 1)
        {
            throw new HostPayloadException("TX_RESULT payload is empty.");
        }

        ushort airtime = payload.Length >= 3 ? BinaryPrimitives.ReadUInt16LittleEndian(payload[1..]) : (ushort)0;
        return new TxResult((HostStatus)payload[0], TimeSpan.FromMilliseconds(airtime));
    }
}

/// <summary>RX event: a radio packet delivered to the app (PROTOCOL.md §3.4).</summary>
public sealed record ReceivedPacket(DateTimeOffset ReceivedAt, short Rssi, double Snr, byte[] Packet)
{
    public static ReceivedPacket Parse(ReadOnlySpan<byte> payload, DateTimeOffset receivedAt)
    {
        if (payload.Length < 3)
        {
            throw new HostPayloadException("RX payload is too short.");
        }

        return new ReceivedPacket(
            receivedAt,
            BinaryPrimitives.ReadInt16LittleEndian(payload),
            unchecked((sbyte)payload[2]) / 4.0,
            payload[3..].ToArray());
    }
}

/// <summary>LOG event (PROTOCOL.md §3.4).</summary>
public sealed record DeviceLog(DeviceLogLevel Level, string Text)
{
    public static DeviceLog Parse(ReadOnlySpan<byte> payload) => payload.IsEmpty
        ? new DeviceLog(DeviceLogLevel.Info, string.Empty)
        : new DeviceLog((DeviceLogLevel)payload[0], Encoding.UTF8.GetString(payload[1..]));
}

/// <summary>ERROR event (PROTOCOL.md §3.4).</summary>
public sealed record DeviceError(HostStatus Code, byte ReferenceSequence)
{
    public static DeviceError Parse(ReadOnlySpan<byte> payload) => payload.Length < 2
        ? throw new HostPayloadException("ERROR payload is too short.")
        : new DeviceError((HostStatus)payload[0], payload[1]);
}
