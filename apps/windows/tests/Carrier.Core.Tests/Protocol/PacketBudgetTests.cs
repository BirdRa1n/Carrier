using Carrier.Core.Protocol;

namespace Carrier.Core.Tests.Protocol;

public class PacketBudgetTests
{
    [Fact]
    public void Payload_sizes_match_the_specification()
    {
        Assert.Equal(224, PacketBudget.SinglePacketPayload);
        Assert.Equal(222, PacketBudget.FragmentPayload);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(224, 1)]
    [InlineData(225, 2)]
    [InlineData(444, 2)]
    [InlineData(445, 3)]
    [InlineData(3100, 14)]
    public void Counts_packets_for_plaintext_length(int length, int expected)
    {
        Assert.Equal(expected, PacketBudget.PacketsFor(length));
    }

    [Fact]
    public void Text_length_counts_utf8_bytes_plus_content_type()
    {
        Assert.Equal(1 + 3, PacketBudget.TextPlaintextLength("ola"));
        Assert.Equal(1 + 4, PacketBudget.TextPlaintextLength("olá"));
    }
}
