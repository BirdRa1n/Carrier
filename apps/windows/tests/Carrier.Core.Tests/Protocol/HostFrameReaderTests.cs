using Carrier.Core.Protocol;

namespace Carrier.Core.Tests.Protocol;

public class HostFrameReaderTests
{
    [Fact]
    public void Reassembles_frames_split_across_reads()
    {
        byte[] wire = [.. new HostFrame(HostCommand.Hello, 1, [0]).Encode(), .. new HostFrame(HostCommand.GetRadio, 2, []).Encode()];
        var reader = new HostFrameReader();

        var results = new List<HostFrameReadResult>();
        foreach (byte b in wire)
        {
            results.AddRange(reader.Feed([b]));
        }

        Assert.Equal(2, results.Count);
        Assert.Equal(1, results[0].Frame!.Sequence);
        Assert.Equal(HostCommand.GetRadio, results[1].Frame!.Command);
    }

    [Fact]
    public void Reports_garbage_and_recovers()
    {
        var reader = new HostFrameReader();

        var results = reader.Feed([.. "boot noise"u8.ToArray(), 0, .. new HostFrame(HostCommand.Hello, 9, [0]).Encode()]);

        Assert.Equal(2, results.Count);
        Assert.NotEqual(HostFrameError.None, results[0].Error);
        Assert.Equal(9, results[1].Frame!.Sequence);
    }

    [Fact]
    public void Ignores_empty_blocks_between_delimiters()
    {
        var reader = new HostFrameReader();

        Assert.Empty(reader.Feed([0, 0, 0]));
    }

    [Fact]
    public void Discards_oversized_input_until_the_next_delimiter()
    {
        var reader = new HostFrameReader();
        byte[] noise = Enumerable.Repeat((byte)0x41, 1000).ToArray();

        var results = reader.Feed([.. noise, 0, .. new HostFrame(HostCommand.GetStats, 4, []).Encode()]);

        Assert.Equal(HostFrameError.TooLong, results[0].Error);
        Assert.Equal(4, results[1].Frame!.Sequence);
    }
}
