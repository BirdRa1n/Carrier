using System.Buffers.Binary;

namespace Carrier.Core.Protocol;

public enum RadioPacketType : byte
{
    Data = 0x1,
    Ack = 0x2,
    Beacon = 0x3,
}

[Flags]
public enum RadioPacketOptions : byte
{
    None = 0,
    AckRequested = 1 << 0,
    Fragment = 1 << 1,
    Encrypted = 1 << 2,
}

/// <summary>Clear-text radio packet header (PROTOCOL.md §4.1).</summary>
public sealed record RadioHeader(
    byte Version,
    byte Type,
    RadioPacketOptions Flags,
    byte Ttl,
    byte Hops,
    uint Source,
    uint Destination,
    uint MessageId,
    byte FragmentIndex,
    byte FragmentCount)
{
    public const int Length = 15;
    public const uint BroadcastAddress = 0xFFFFFFFF;

    public bool IsFragment => Flags.HasFlag(RadioPacketOptions.Fragment);

    public bool IsBroadcast => Destination == BroadcastAddress;

    public string TypeName => Type switch
    {
        (byte)RadioPacketType.Data => "DATA",
        (byte)RadioPacketType.Ack => "ACK",
        (byte)RadioPacketType.Beacon => "BEACON",
        _ => $"0x{Type:X}",
    };

    /// <summary>Parses the header; returns <c>null</c> if the packet is too short.</summary>
    public static RadioHeader? TryParse(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < Length)
        {
            return null;
        }

        var flags = (RadioPacketOptions)packet[1];
        bool fragment = flags.HasFlag(RadioPacketOptions.Fragment);
        if (fragment && packet.Length < Length + PacketBudget.FragmentFieldsLength)
        {
            return null;
        }

        return new RadioHeader(
            Version: (byte)(packet[0] >> 4),
            Type: (byte)(packet[0] & 0x0F),
            Flags: flags,
            Ttl: (byte)(packet[2] >> 4),
            Hops: (byte)(packet[2] & 0x0F),
            Source: BinaryPrimitives.ReadUInt32LittleEndian(packet[3..]),
            Destination: BinaryPrimitives.ReadUInt32LittleEndian(packet[7..]),
            MessageId: BinaryPrimitives.ReadUInt32LittleEndian(packet[11..]),
            FragmentIndex: fragment ? packet[Length] : (byte)0,
            FragmentCount: fragment ? packet[Length + 1] : (byte)1);
    }
}
