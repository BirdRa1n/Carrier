using System.Text.Json;
using Carrier.Core.Messaging;
using Carrier.Core.Protocol;
using Carrier.Core.Tests.Crypto;

namespace Carrier.Core.Tests.Messaging;

public sealed class ContentVectorTests
{
    [Fact]
    public void Text_content_matches_the_vector()
    {
        JsonElement vector = Vectors.Case("content.json", "text");

        byte[] encoded = MessageContent.FromText(vector.GetProperty("input").Text("text")).Encode();

        Assert.Equal(vector.GetProperty("expected").Hex("plaintext"), encoded);
    }

    [Fact]
    public void Image_content_matches_the_vector()
    {
        JsonElement vector = Vectors.Case("content.json", "JPEG image 160x120");
        JsonElement input = vector.GetProperty("input");
        JsonElement expected = vector.GetProperty("expected");
        var image = new ImageContent(
            (ImageMime)input.GetProperty("mime").GetInt32(),
            input.GetProperty("width").GetInt32(),
            input.GetProperty("height").GetInt32(),
            input.Hex("data"));

        byte[] encoded = MessageContent.FromImage(image).Encode();

        Assert.Equal(expected.Hex("plaintext"), encoded);
        Assert.Equal(expected.GetProperty("fragment_count").GetInt32(), PacketBudget.PacketsFor(encoded.Length));

        ImageContent decoded = MessageContent.TryDecode(encoded)!.Image!;
        Assert.Equal(image.Mime, decoded.Mime);
        Assert.Equal(160, decoded.Width);
        Assert.Equal(120, decoded.Height);
        Assert.Equal(image.Data, decoded.Data);
    }

    [Theory]
    [InlineData(1, 0, 120)]
    [InlineData(1, 4097, 120)]
    [InlineData(9, 160, 120)]
    public void Invalid_image_header_is_rejected(byte mime, int width, int height)
    {
        byte[] plaintext = [0x02, mime, (byte)width, (byte)(width >> 8), (byte)height, (byte)(height >> 8), 0xFF, 0xD8];

        Assert.Null(MessageContent.TryDecode(plaintext)!.Image);
    }
}
