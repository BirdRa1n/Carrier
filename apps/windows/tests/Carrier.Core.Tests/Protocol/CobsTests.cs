using Carrier.Core.Protocol;

namespace Carrier.Core.Tests.Protocol;

public class CobsTests
{
    // Classic examples (Cheshire & Baker); the same cases are used by the firmware tests.
    [Theory]
    [InlineData("", "01")]
    [InlineData("00", "0101")]
    [InlineData("0000", "010101")]
    [InlineData("001100", "01021101")]
    [InlineData("11220033", "0311220233")]
    [InlineData("11223344", "0511223344")]
    [InlineData("11000000", "0211010101")]
    public void Encodes_and_decodes_known_vectors(string input, string expected)
    {
        byte[] data = Convert.FromHexString(input);

        byte[] encoded = Cobs.Encode(data);

        Assert.Equal(expected, Convert.ToHexStringLower(encoded));
        Assert.Equal(data, Cobs.Decode(encoded));
    }

    [Fact]
    public void Run_of_254_non_zero_bytes_is_followed_by_a_new_block()
    {
        byte[] data = Enumerable.Range(1, 254).Select(i => (byte)i).ToArray();

        byte[] encoded = Cobs.Encode(data);

        Assert.Equal(256, encoded.Length);
        Assert.Equal(0xFF, encoded[0]);
        Assert.Equal(0x01, encoded[^1]);
        Assert.Equal(data, Cobs.Decode(encoded));
    }

    [Fact]
    public void Encoded_output_never_contains_zero()
    {
        var random = new Random(42);
        for (int length = 0; length < 600; length += 7)
        {
            byte[] data = new byte[length];
            random.NextBytes(data);

            byte[] encoded = Cobs.Encode(data);

            Assert.DoesNotContain((byte)0, encoded);
            Assert.True(encoded.Length <= Cobs.MaxEncodedLength(length));
            Assert.Equal(data, Cobs.Decode(encoded));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("031100")]
    [InlineData("051122")]
    public void Rejects_malformed_input(string input)
    {
        Assert.Null(Cobs.Decode(Convert.FromHexString(input)));
    }
}
