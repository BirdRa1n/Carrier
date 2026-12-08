using System.Buffers.Binary;

namespace Carrier.Core.Protocol;

public enum RadioPacketType : byte
{
    Data = 0x1,
    Ack = 0x2,
    Beacon = 0x3,
    Stream = 0x4,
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

    /// <summary>Default TTL used by apps (PROTOCOL.md §4.3).</summary>
    public const byte DefaultTtl = 3;

    /// <summary>Header bytes including <c>frag_idx</c> and <c>frag_count</c> when FRAG is set.</summary>
    public int EncodedLength => IsFragment ? Length + PacketBudget.FragmentFieldsLength : Length;

    /// <summary>Builds the header of a packet the app originates (version 0, no hops yet).</summary>
    public static RadioHeader Create(
        RadioPacketType type,
        RadioPacketOptions flags,
        uint source,
        uint destination,
        uint messageId,
        byte fragmentIndex = 0,
        byte fragmentCount = 1,
        byte ttl = DefaultTtl) =>
        new(0, (byte)type, flags, ttl, 0, source, destination, messageId, fragmentIndex, fragmentCount);

    /// <summary>Writes the header (and the FRAG fields when present) into <paramref name="destination"/>.</summary>
    public void WriteTo(Span<byte> destination) => Write(destination, Ttl, Hops);

    /// <summary>
    /// Writes the AEAD associated data: the header with <c>ttl_hops</c> zeroed, because relays
    /// change it (PROTOCOL.md §5.4).
    /// </summary>
    public void WriteAssociatedData(Span<byte> destination) => Write(destination, 0, 0);

    public byte[] ToBytes()
    {
        byte[] bytes = new byte[EncodedLength];
        WriteTo(bytes);
        return bytes;
    }

    private void Write(Span<byte> destination, byte ttl, byte hops)
    {
        if (destination.Length < EncodedLength)
        {
            throw new ArgumentException("Destination is too small for the radio header.", nameof(destination));
        }

        destination[0] = (byte)((Version << 4) | (Type & 0x0F));
        destination[1] = (byte)Flags;
        destination[2] = (byte)((ttl << 4) | (hops & 0x0F));
        BinaryPrimitives.WriteUInt32LittleEndian(destination[3..], Source);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[7..], Destination);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[11..], MessageId);
        if (IsFragment)
        {
            destination[Length] = FragmentIndex;
            destination[Length + 1] = FragmentCount;
        }
    }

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
