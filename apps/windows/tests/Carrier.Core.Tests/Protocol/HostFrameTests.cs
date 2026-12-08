using Carrier.Core.Protocol;

namespace Carrier.Core.Tests.Protocol;

public class HostFrameTests
{
    [Fact]
    public void Round_trips_through_encode_and_decode()
    {
        var frame = new HostFrame(HostCommand.Hello, 7, [0x00]);

        byte[] wire = frame.Encode();

        Assert.Equal(HostFrame.Delimiter, wire[^1]);
        Assert.DoesNotContain((byte)0, wire[..^1]);

        HostFrameError error = HostFrame.TryDecode(wire.AsSpan(0, wire.Length - 1), out HostFrame? decoded);

        Assert.Equal(HostFrameError.None, error);
        Assert.NotNull(decoded);
        Assert.Equal(frame.Command, decoded.Command);
        Assert.Equal(frame.Sequence, decoded.Sequence);
        Assert.Equal(frame.Payload, decoded.Payload);
    }

    [Fact]
    public void Writes_crc_in_little_endian_after_the_payload()
    {
        var frame = new HostFrame(HostCommand.GetRadio, 1, []);

        byte[]? raw = Cobs.Decode(frame.Encode().AsSpan()[..^1]);

        Assert.NotNull(raw);
        ushort crc = Crc16.Compute(raw.AsSpan(0, 2));
        Assert.Equal((byte)(crc & 0xFF), raw[2]);
        Assert.Equal((byte)(crc >> 8), raw[3]);
    }

    [Fact]
    public void Detects_corrupted_crc()
    {
        byte[]? raw = Cobs.Decode(new HostFrame(HostCommand.GetStats, 3, [0x10, 0x20]).Encode().AsSpan()[..^1]);
        Assert.NotNull(raw);
        raw[^1] ^= 0xFF;

        HostFrameError error = HostFrame.TryDecode(Cobs.Encode(raw), out HostFrame? decoded);

        Assert.Equal(HostFrameError.BadCrc, error);
        Assert.Null(decoded);
    }

    [Fact]
    public void Rejects_frames_shorter_than_the_overhead()
    {
        HostFrameError error = HostFrame.TryDecode(Cobs.Encode([0x01, 0x02, 0x03]), out _);

        Assert.Equal(HostFrameError.TooShort, error);
    }

    [Fact]
    public void Refuses_to_encode_oversized_frames()
    {
        var frame = new HostFrame(HostCommand.Transmit, 1, new byte[HostFrame.MaxDecodedLength]);

        Assert.Throws<InvalidOperationException>(() => frame.Encode());
    }
}
