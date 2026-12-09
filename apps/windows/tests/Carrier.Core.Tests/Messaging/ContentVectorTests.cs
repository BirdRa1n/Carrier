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
    [InlineData("voice Codec 2 1200, 10 s")]
    [InlineData("voice Codec 2 700C, 2 s")]
    public void Voice_content_matches_the_vector(string name)
    {
        JsonElement vector = Vectors.Case("content.json", name);
        JsonElement input = vector.GetProperty("input");
        JsonElement expected = vector.GetProperty("expected");
        var voice = new VoiceContent((VoiceMode)input.GetProperty("mode").GetInt32(), input.Hex("frames"));

        byte[] encoded = MessageContent.FromVoice(voice).Encode();

        Assert.Equal(expected.Hex("plaintext"), encoded);
        Assert.Equal(input.GetProperty("frame_count").GetInt32(), voice.FrameCount);
        Assert.Equal(expected.GetProperty("duration_ms").GetInt32(), voice.DurationMs);
        Assert.Equal(expected.GetProperty("fragment_count").GetInt32(), PacketBudget.PacketsFor(encoded.Length));

        VoiceContent decoded = MessageContent.TryDecode(encoded)!.Voice!;
        Assert.Equal(voice.Mode, decoded.Mode);
        Assert.Equal(voice.Frames, decoded.Frames);
    }

    [Theory]
    [InlineData(2, 5, 1, 6)]  // unknown codec
    [InlineData(1, 6, 1, 6)]  // unknown mode
    [InlineData(1, 5, 0, 0)]  // no frames
    [InlineData(1, 5, 2, 6)]  // frame_count does not match the length
    public void Invalid_voice_header_is_rejected(byte codec, byte mode, int frameCount, int frameBytes)
    {
        byte[] plaintext = [0x05, codec, mode, (byte)frameCount, (byte)(frameCount >> 8), .. new byte[frameBytes]];

        Assert.Null(MessageContent.TryDecode(plaintext)!.Voice);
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
