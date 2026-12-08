using System.Globalization;
using System.Text.Json;
using Carrier.Core.Crypto;
using Carrier.Core.Messaging;
using Carrier.Core.Messaging.Erasure;
using Carrier.Core.Protocol;
using Carrier.Core.Tests.Crypto;

namespace Carrier.Core.Tests.Messaging;

/// <summary>protocol/test-vectors/stream.json (PROTOCOL.md §5.7).</summary>
public sealed class StreamVectorTests
{
    [Fact]
    public void Field_arithmetic_matches_the_vector()
    {
        foreach (JsonElement c in Vectors.Cases("stream.json").Where(c => c.Text("name").StartsWith("mul ", StringComparison.Ordinal)))
        {
            JsonElement input = c.GetProperty("input");
            byte product = Gf256.Mul((byte)input.GetProperty("a").GetInt32(), (byte)input.GetProperty("b").GetInt32());
            Assert.Equal(c.GetProperty("expected").GetProperty("product").GetInt32(), product);
        }

        foreach (JsonElement c in Vectors.Cases("stream.json").Where(c => c.Text("name").StartsWith("inv ", StringComparison.Ordinal)))
        {
            byte inverse = Gf256.Inv((byte)c.GetProperty("input").GetProperty("a").GetInt32());
            Assert.Equal(c.GetProperty("expected").GetProperty("inverse").GetInt32(), inverse);
        }
    }

    [Theory]
    [InlineData("layer 0")]
    [InlineData("layer 1")]
    public void Layer_symbols_and_decoding_match_the_vector(string name)
    {
        JsonElement vector = Vectors.Case("stream.json", name);
        byte[] layer = vector.GetProperty("input").Hex("layer");
        int repair = vector.GetProperty("input").GetProperty("repair").GetInt32();
        JsonElement expected = vector.GetProperty("expected");
        var symbols = expected.GetProperty("symbols").EnumerateArray().Select(s => Convert.FromHexString(s.GetString()!)).ToList();

        byte[][] source = CauchyCode.SourceSymbols(layer);
        Assert.Equal(expected.GetProperty("k").GetInt32(), source.Length);
        Assert.Equal(source.Length + repair, symbols.Count);
        for (int esi = 0; esi < symbols.Count; esi++)
        {
            Assert.Equal(symbols[esi], CauchyCode.Symbol(source, esi));
        }

        var decoder = new CauchyDecoder(layer.Length);
        foreach (JsonElement esi in expected.GetProperty("decode_from_esi").EnumerateArray())
        {
            Assert.True(decoder.Add(esi.GetInt32(), symbols[esi.GetInt32()]));
        }

        Assert.True(decoder.CanDecode);
        Assert.Equal(expected.Hex("decoded"), decoder.Decode());
    }

    [Fact]
    public void Stream_packets_match_the_vector()
    {
        using CarrierIdentity alice = Vectors.Person("alice");
        using CarrierIdentity bob = Vectors.Person("bob");
        using ConversationKey key = ConversationKey.DeriveDirect(alice, bob.Public);

        List<JsonElement> packets = [.. Vectors.Cases("stream.json").Where(c => c.Text("name").StartsWith("STREAM packet", StringComparison.Ordinal))];
        Assert.NotEmpty(packets);
        foreach (JsonElement c in packets)
        {
            JsonElement input = c.GetProperty("input");
            byte[] plaintext = input.Hex("plaintext");
            StreamSymbol symbol = StreamSymbol.TryDecode(plaintext)!;
            Assert.Equal((uint)input.GetProperty("msg_id").GetInt32(), symbol.StreamId);
            Assert.Equal(plaintext, symbol.Encode());

            RadioHeader header = RadioHeader.Create(
                (RadioPacketType)input.GetProperty("type").GetInt32(),
                (RadioPacketOptions)input.GetProperty("flags").GetInt32(),
                uint.Parse(input.Text("src"), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                uint.Parse(input.Text("dst"), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                (uint)input.GetProperty("msg_id").GetInt32(),
                (byte)input.GetProperty("frag_idx").GetInt32(),
                (byte)input.GetProperty("frag_count").GetInt32(),
                3);
            Assert.Equal(c.GetProperty("expected").Hex("packet"), PacketCipher.Seal(header, plaintext, key));
        }
    }

    [Fact]
    public void Nack_matches_the_vector()
    {
        JsonElement vector = Vectors.Case("stream.json", "NACK: layer 0 done, layer 1 needs 1");
        byte[] plaintext = vector.GetProperty("input").Hex("plaintext");

        AckPayload ack = AckPayload.TryDecode(plaintext)!;

        Assert.Equal(AckPayload.StatusStreamNeed, ack.Status);
        Assert.Equal(10u, ack.AckedMessageId);
        Assert.Equal(new byte[] { 0, 1 }, ack.Need);
        Assert.Equal(plaintext, AckPayload.ForStreamNeed(10, [0, 1]).Encode());
    }
}
