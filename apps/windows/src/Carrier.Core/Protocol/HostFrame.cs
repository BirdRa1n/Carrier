using System.Buffers.Binary;

namespace Carrier.Core.Protocol;

/// <summary>Command and event codes of the host link (PROTOCOL.md §3.3 and §3.4).</summary>
public static class HostCommand
{
    public const byte Hello = 0x01;
    public const byte SetAddresses = 0x02;
    public const byte SetRadio = 0x03;
    public const byte GetRadio = 0x04;
    public const byte Transmit = 0x05;
    public const byte GetStats = 0x06;
    public const byte SetRelay = 0x07;
    public const byte GetNeighbors = 0x08;

    public const byte ResponseFlag = 0x80;

    public const byte EventReceive = 0xA0;
    public const byte EventLog = 0xA1;
    public const byte EventError = 0xBF;
}

public enum HostFrameError
{
    None,
    InvalidCobs,
    TooShort,
    TooLong,
    BadCrc,
}

/// <summary>A decoded host-link frame: <c>cmd | seq | payload | crc16</c> (PROTOCOL.md §3.2).</summary>
public sealed record HostFrame(byte Command, byte Sequence, byte[] Payload)
{
    /// <summary>Maximum decoded frame size, including command, sequence and CRC.</summary>
    public const int MaxDecodedLength = 320;

    private const int OverheadLength = 4;

    public const byte Delimiter = 0x00;

    /// <summary>Encodes the frame as COBS followed by the 0x00 delimiter, ready to be written to the link.</summary>
    public byte[] Encode()
    {
        int decodedLength = Payload.Length + OverheadLength;
        if (decodedLength > MaxDecodedLength)
        {
            throw new InvalidOperationException($"Frame exceeds {MaxDecodedLength} bytes.");
        }

        Span<byte> raw = stackalloc byte[decodedLength];
        raw[0] = Command;
        raw[1] = Sequence;
        Payload.CopyTo(raw[2..]);

        ushort crc = Crc16.Compute(raw[..^2]);
        BinaryPrimitives.WriteUInt16LittleEndian(raw[^2..], crc);

        var output = new byte[Cobs.MaxEncodedLength(decodedLength) + 1];
        int written = Cobs.Encode(raw, output);
        output[written] = Delimiter;
        return output.AsSpan(0, written + 1).ToArray();
    }

    /// <summary>Decodes one COBS block (without the trailing delimiter).</summary>
    public static HostFrameError TryDecode(ReadOnlySpan<byte> encoded, out HostFrame? frame)
    {
        frame = null;

        byte[]? raw = Cobs.Decode(encoded);
        if (raw is null)
        {
            return HostFrameError.InvalidCobs;
        }

        if (raw.Length < OverheadLength)
        {
            return HostFrameError.TooShort;
        }

        if (raw.Length > MaxDecodedLength)
        {
            return HostFrameError.TooLong;
        }

        ushort expected = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(raw.Length - 2));
        ushort actual = Crc16.Compute(raw.AsSpan(0, raw.Length - 2));
        if (expected != actual)
        {
            return HostFrameError.BadCrc;
        }

        frame = new HostFrame(raw[0], raw[1], raw.AsSpan(2, raw.Length - OverheadLength).ToArray());
        return HostFrameError.None;
    }
}
