using System.Net.Sockets;
using System.Text.Json;
using Carrier.Core.Linking;
using Carrier.Core.Tests.Crypto;
using NSec.Cryptography;

namespace Carrier.Core.Tests.Linking;

/// <summary>protocol/test-vectors/link.json and a full link over the loopback network (PROTOCOL.md §7).</summary>
public class LinkTests
{
    private static JsonElement Input(string name) => Vectors.Case("link.json", name).GetProperty("input");

    private static JsonElement Expected(string name) => Vectors.Case("link.json", name).GetProperty("expected");

    [Fact]
    public void LinkCode()
    {
        var secret = new LinkSecret(Input("link code").Hex("link_secret"));
        string code = Expected("link code").Text("code");

        Assert.Equal(code, secret.Code);
        Assert.True(LinkSecret.TryParse(code, out LinkSecret? parsed));
        Assert.Equal(code, parsed!.Code);
        Assert.True(LinkSecret.TryParse(secret.GroupedCode.ToLowerInvariant(), out parsed));
        Assert.Equal(code, parsed!.Code);
        Assert.False(LinkSecret.TryParse(code[..^1], out _));
        Assert.False(LinkSecret.TryParse("carrier:v0:ABC", out _));
    }

    [Fact]
    public void Discovery()
    {
        JsonElement input = Input("discovery");
        JsonElement expected = Expected("discovery");
        var secret = new LinkSecret(input.Hex("link_secret"));

        Assert.Equal(expected.Hex("disc_key"), secret.DiscoveryKey.ToArray());
        Assert.Equal(expected.GetProperty("port").GetInt32(), secret.Port);
        byte[] announcement = secret.CreateAnnouncement(input.Hex("nonce"));
        Assert.Equal(expected.Hex("announcement"), announcement);
        Assert.True(secret.IsAnnouncement(announcement));
        Assert.True(secret.IsAnnouncement(secret.CreateAnnouncement()));

        announcement[^1] ^= 1;
        Assert.False(secret.IsAnnouncement(announcement));
        Assert.False(LinkSecret.Create().IsAnnouncement(secret.CreateAnnouncement()));
    }

    [Fact]
    public void SessionKeys()
    {
        JsonElement input = Input("session keys");
        JsonElement expected = Expected("session keys");
        var secret = new LinkSecret(input.Hex("link_secret"));
        var parameters = new KeyCreationParameters { ExportPolicy = KeyExportPolicies.AllowPlaintextExport };
        using Key initiator = Key.Import(KeyAgreementAlgorithm.X25519, input.Hex("e_i_private"), KeyBlobFormat.RawPrivateKey, parameters);
        using Key responder = Key.Import(KeyAgreementAlgorithm.X25519, input.Hex("e_r_private"), KeyBlobFormat.RawPrivateKey, parameters);
        byte[] eI = initiator.PublicKey.Export(KeyBlobFormat.RawPublicKey);
        byte[] eR = responder.PublicKey.Export(KeyBlobFormat.RawPublicKey);

        Assert.Equal(expected.Hex("e_i"), eI);
        Assert.Equal(expected.Hex("e_r"), eR);

        (byte[] i2r, byte[] r2i) = SecureChannel.DeriveKeys(initiator, eR, secret, eI, eR);
        (byte[] i2rOther, byte[] r2iOther) = SecureChannel.DeriveKeys(responder, eI, secret, eI, eR);
        Assert.Equal(expected.Hex("k_i2r"), i2r);
        Assert.Equal(expected.Hex("k_r2i"), r2i);
        Assert.Equal(i2r, i2rOther);
        Assert.Equal(r2i, r2iOther);
    }

    [Theory]
    [InlineData("HELLO from the new device")]
    [InlineData("HELLO from the linked device")]
    [InlineData("IDENTITY")]
    [InlineData("DONE as the 300th frame")]
    public void Frames(string name)
    {
        JsonElement input = Input(name);
        byte[] expected = Expected(name).Hex("frame");
        using Key key = SecureChannel.ImportFrameKey(input.Hex("key"));
        ulong n = input.GetProperty("n").GetUInt64();

        Assert.Equal(expected, SecureChannel.Seal(key, n, input.Hex("plaintext")));
        Assert.Equal(input.Hex("plaintext"), SecureChannel.Open(key, n, expected.AsSpan(0, 4), expected.AsSpan(4)));
        Assert.Null(SecureChannel.Open(key, n + 1, expected.AsSpan(0, 4), expected.AsSpan(4)));
    }

    [Fact]
    public void MessagesMatchTheVectorLayout()
    {
        byte[] hello = LinkMessages.Hello(LinkRole.LinkedDevice, "PC do escritório");
        Assert.Equal(Input("HELLO from the linked device").Hex("plaintext"), hello);
        Assert.Equal((LinkMessages.Version, LinkRole.LinkedDevice, "PC do escritório"), LinkMessages.ReadHello(hello));

        byte[] identity = Input("IDENTITY").Hex("plaintext");
        LinkIdentity read = LinkMessages.ReadIdentity(identity);
        Assert.Equal(1, read.DeviceIndex);
        Assert.Equal(identity, LinkMessages.Identity(read));
    }

    [Fact]
    public void LongNamesAreCutOnACharacterBoundary()
    {
        string name = new('é', 40); // 80 bytes in UTF-8
        (_, _, string read) = LinkMessages.ReadHello(LinkMessages.Hello(LinkRole.NewDevice, name));
        Assert.Equal(new string('é', 32), read);
    }

    [Fact]
    public async Task LinksOverTheLoopbackNetwork()
    {
        LinkSecret secret = LinkSecret.Create();
        var source = new FakeSource();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        LinkPackage? stored = null;

        Task<LinkedDevice> offer = DeviceLinker.OfferAsync(secret, source, FastLoopback, timeout.Token);
        LinkPackage package = await DeviceLinker.JoinAsync(secret, "Notebook", p =>
        {
            stored = p;
            return Task.CompletedTask;
        }, FastLoopback, timeout.Token);
        LinkedDevice linked = await offer;

        Assert.Same(stored, package);
        Assert.Equal(new LinkedDevice(3, "Notebook"), linked);
        Assert.Equal("PC", package.FromDevice);
        Assert.Equal(3, package.Identity.DeviceIndex);
        Assert.Equal(Enumerable.Repeat((byte)7, 32), package.Identity.SigningSeed);
        Assert.Equal(Enumerable.Repeat((byte)9, 32), package.Identity.SyncKey);
        Assert.Equal("Ana", Assert.Single(package.Snapshot.Contacts).Name);
        Assert.Equal(2, package.Snapshot.Messages.Count);
        Assert.Equal([1, 2, 3], package.Media["photo.jpg"]);
        Assert.False(package.Media.ContainsKey("missing.c2"));
    }

    [Fact]
    public async Task AStrangerWithoutTheCodeDoesNotUseItUp()
    {
        LinkSecret secret = LinkSecret.Create();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Task<LinkedDevice> offer = DeviceLinker.OfferAsync(secret, new FakeSource(), FastLoopback, timeout.Token);

        // Someone who found the port but not the code: the handshake gives them nothing.
        await Task.Delay(200, timeout.Token);
        using (var stranger = new TcpClient())
        {
            await stranger.ConnectAsync(System.Net.IPAddress.Loopback, secret.Port, timeout.Token);
            LinkSecret wrong = LinkSecret.Create();
            using SecureChannel channel = await SecureChannel.InitiateAsync(stranger.GetStream(), wrong, timeout.Token);
            await channel.SendAsync(LinkMessages.Hello(LinkRole.NewDevice, "intruso"), timeout.Token);
            await Assert.ThrowsAsync<LinkSessionException>(() => channel.ReceiveAsync(timeout.Token, TimeSpan.FromSeconds(2)));
        }

        LinkPackage package = await DeviceLinker.JoinAsync(secret, "Notebook", _ => Task.CompletedTask, FastLoopback, timeout.Token);
        Assert.Equal("Notebook", (await offer).Name);
        Assert.Equal(3, package.Identity.DeviceIndex);
    }

    [Fact]
    public async Task AFullIdentityRefusesTheLink()
    {
        LinkSecret secret = LinkSecret.Create();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Task<LinkedDevice> offer = DeviceLinker.OfferAsync(secret, new FakeSource { FreeIndex = null }, FastLoopback, timeout.Token);

        LinkFailedException joined = await Assert.ThrowsAsync<LinkFailedException>(
            () => DeviceLinker.JoinAsync(secret, "Notebook", _ => Task.CompletedTask, FastLoopback, timeout.Token));
        LinkFailedException offered = await Assert.ThrowsAsync<LinkFailedException>(() => offer);

        Assert.Equal(LinkRefusal.NoFreeDeviceIndex, joined.Refusal);
        Assert.Equal(LinkRefusal.NoFreeDeviceIndex, offered.Refusal);
    }

    private static LinkNetwork FastLoopback { get; } = LinkNetwork.Loopback with { AnnounceInterval = TimeSpan.FromMilliseconds(100) };

    private sealed class FakeSource : ILinkSource
    {
        public int? FreeIndex { get; init; } = 3;

        public string DeviceName => "PC";

        public int? FreeDeviceIndex() => FreeIndex;

        public LinkIdentity CreateIdentity(int deviceIndex) => new(
            Enumerable.Repeat((byte)7, 32).ToArray(),
            Enumerable.Repeat((byte)8, 32).ToArray(),
            Enumerable.Repeat((byte)9, 32).ToArray(),
            deviceIndex);

        public LinkSnapshot CreateSnapshot() => new()
        {
            Devices = [new LinkDevice { Index = 0, Name = "PC" }],
            Contacts = [new LinkContact { Name = "Ana", Keys = new string('a', 128), Verified = true, Added = 1 }],
            Messages =
            [
                new LinkMessage { Contact = 1, Time = 2, MessageId = 3, Text = "Oi", Image = new LinkImage { File = "photo.jpg", Width = 1, Height = 1, Bytes = 3 } },
                new LinkMessage { Contact = 1, Outgoing = true, Time = 4, MessageId = 5, Status = LinkMessage.Delivered, Voice = new LinkVoice { File = "missing.c2", Milliseconds = 1000 } },
            ],
        };

        public byte[]? ReadMedia(string file) => file == "photo.jpg" ? [1, 2, 3] : null;
    }
}
