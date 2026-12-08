using System.Globalization;
using System.Text.Json;
using Carrier.Core.Crypto;
using Carrier.Core.Protocol;

namespace Carrier.Core.Tests.Crypto;

public class CryptoVectorTests
{
    [Theory]
    [InlineData("alice")]
    [InlineData("bob")]
    public void Identity_matches_vector(string name)
    {
        JsonElement expected = Vectors.Case("identity.json", name).GetProperty("expected");
        using CarrierIdentity identity = Vectors.Person(name);

        Assert.Equal(expected.Hex("ed25519_public"), identity.Public.SigningKey.ToArray());
        Assert.Equal(expected.Hex("x25519_public"), identity.Public.AgreementKey.ToArray());
        Assert.Equal(expected.Text("address"), identity.Public.AddressText);
        Assert.Equal(expected.Text("contact_code"), identity.Public.ToContactCode());
    }

    [Fact]
    public void Contact_code_round_trips_and_ignores_case_and_spaces()
    {
        using CarrierIdentity alice = Vectors.Person("alice");
        string code = alice.Public.ToContactCode();
        string messy = "  " + code[..20].ToLowerInvariant() + " \n" + code[20..] + " ";

        Assert.True(PublicIdentity.TryParseContactCode(messy, out PublicIdentity? parsed));
        Assert.Equal(alice.Public, parsed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("carrier:v1:AAAA")]
    [InlineData("carrier:v0:AOQQ")]
    [InlineData("carrier:v0:AOQQPP7TZYIL4HLQ3UMOOS6ATFT6JVRQTOSQ2XY53SDGIESVGG4DLADS2Y3FRAGRV3VDFGW7SEQTQOCR5UQ2FDR3OXUWLUGSZULGEV1")]
    public void Invalid_contact_codes_are_rejected(string code)
    {
        Assert.False(PublicIdentity.TryParseContactCode(code, out _));
    }

    [Fact]
    public void Safety_number_matches_vector_in_both_orders()
    {
        string expected = Vectors.Case("identity.json", "safety number alice/bob").GetProperty("expected").Text("safety_number");
        using CarrierIdentity alice = Vectors.Person("alice");
        using CarrierIdentity bob = Vectors.Person("bob");

        Assert.Equal(expected, SafetyNumber.Format(alice.Public, bob.Public));
        Assert.Equal(expected, SafetyNumber.Format(bob.Public, alice.Public));
    }

    [Theory]
    [InlineData("alice", "bob")]
    [InlineData("bob", "alice")]
    public void Direct_key_matches_vector(string me, string them)
    {
        byte[] expected = Vectors.Cases("dm-key.json").First().GetProperty("expected").Hex("key");
        using CarrierIdentity mine = Vectors.Person(me);
        using CarrierIdentity theirs = Vectors.Person(them);

        Assert.Equal(expected, ConversationKey.DeriveDirectBytes(mine, theirs.Public));
    }

    public static TheoryData<string> AeadCases() => [.. Vectors.Cases("aead.json").Select(c => c.Text("name"))];

    [Theory]
    [MemberData(nameof(AeadCases))]
    public void Seal_matches_vector(string name)
    {
        JsonElement vector = Vectors.Case("aead.json", name);
        JsonElement input = vector.GetProperty("input");
        JsonElement expected = vector.GetProperty("expected");
        RadioHeader header = HeaderFrom(input);
        using var key = ConversationKey.FromBytes(input.Hex("key"));

        Assert.Equal(expected.Hex("nonce"), PacketCipher.Nonce(header));
        byte[] aad = new byte[header.EncodedLength];
        header.WriteAssociatedData(aad);
        Assert.Equal(expected.Hex("aad"), aad);
        Assert.Equal(expected.Hex("packet"), PacketCipher.Seal(header, input.Hex("plaintext"), key));
    }

    [Theory]
    [MemberData(nameof(AeadCases))]
    public void Open_recovers_plaintext_even_after_relays_change_ttl(string name)
    {
        JsonElement vector = Vectors.Case("aead.json", name);
        using var key = ConversationKey.FromBytes(vector.GetProperty("input").Hex("key"));
        byte[] packet = vector.GetProperty("expected").Hex("packet");
        packet[2] = 0x12; // TTL 1, 2 hops: relays rewrote ttl_hops.

        Assert.True(PacketCipher.TryOpen(packet, key, out RadioHeader? header, out byte[]? plaintext));
        Assert.Equal(vector.GetProperty("input").Hex("plaintext"), plaintext);
        Assert.Equal(2, header!.Hops);
    }

    [Theory]
    [InlineData(1)]   // flags
    [InlineData(5)]   // src
    [InlineData(9)]   // dst
    [InlineData(13)]  // msg_id
    [InlineData(20)]  // ciphertext
    public void Open_rejects_tampered_packets(int offset)
    {
        JsonElement vector = Vectors.Case("aead.json", "single DATA text");
        using var key = ConversationKey.FromBytes(vector.GetProperty("input").Hex("key"));
        byte[] packet = vector.GetProperty("expected").Hex("packet");
        packet[offset] ^= 0x01;

        Assert.False(PacketCipher.TryOpen(packet, key, out _, out _));
    }

    private static RadioHeader HeaderFrom(JsonElement input)
    {
        bool fragment = input.GetProperty("frag_idx").ValueKind != JsonValueKind.Null;
        return new RadioHeader(
            0,
            input.GetProperty("type").GetByte(),
            (RadioPacketOptions)input.GetProperty("flags").GetByte(),
            input.GetProperty("ttl").GetByte(),
            input.GetProperty("hops").GetByte(),
            uint.Parse(input.Text("src"), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            uint.Parse(input.Text("dst"), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            input.GetProperty("msg_id").GetUInt32(),
            fragment ? input.GetProperty("frag_idx").GetByte() : (byte)0,
            fragment ? input.GetProperty("frag_count").GetByte() : (byte)1);
    }
}
