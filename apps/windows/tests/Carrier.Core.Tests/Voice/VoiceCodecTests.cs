using Carrier.Core.Messaging;
using Carrier.Core.Protocol;
using Carrier.Voice;

namespace Carrier.Core.Tests.Voice;

public sealed class VoiceCodecTests
{
    /// <summary>A voiced tone with a syllable rhythm, close enough to speech for the codec.</summary>
    private static short[] Speech(double seconds)
    {
        var samples = new short[(int)(seconds * VoiceContent.SampleRate)];
        for (int i = 0; i < samples.Length; i++)
        {
            double t = (double)i / VoiceContent.SampleRate;
            double syllables = Math.Max(0, Math.Sin(2 * Math.PI * 1.6 * t));
            double v = 0;
            for (int h = 1; h <= 6; h++)
            {
                v += Math.Sin(2 * Math.PI * 130 * h * t) / h;
            }

            samples[i] = (short)(v * 7000 * syllables);
        }

        return samples;
    }

    [Theory]
    [InlineData(VoiceMode.Mode1200, 6)]
    [InlineData(VoiceMode.Mode700C, 4)]
    public void Encodes_ten_seconds_into_the_expected_frames(VoiceMode mode, int bytesPerFrame)
    {
        VoiceContent voice = VoiceCodec.Encode(Speech(10), mode)!;

        Assert.Equal(250, voice.FrameCount);
        Assert.Equal(250 * bytesPerFrame, voice.Frames.Length);
        Assert.Equal(10_000, voice.DurationMs);
        Assert.Equal(mode == VoiceMode.Mode1200 ? 7 : 5, PacketBudget.PacketsFor(MessageContent.FromVoice(voice).Encode().Length));
    }

    [Fact]
    public void Spare_bits_of_700C_frames_are_zero()
    {
        VoiceContent voice = VoiceCodec.Encode(Speech(2), VoiceMode.Mode700C)!;

        for (int f = 0; f < voice.FrameCount; f++)
        {
            Assert.Equal(0, voice.Frames[(f * 4) + 3] & 0x0F);
        }
    }

    [Fact]
    public void Round_trip_keeps_the_length_and_the_energy()
    {
        short[] input = Speech(3);
        VoiceContent voice = VoiceCodec.Encode(input, VoiceMode.Mode1200)!;

        short[] output = VoiceCodec.Decode(voice);

        Assert.Equal(voice.FrameCount * VoiceContent.SamplesPerFrame, output.Length);
        Assert.True(output.Max(s => Math.Abs((int)s)) > 1000, "decoded audio is silent");
    }

    [Fact]
    public void Recording_past_the_limit_is_cut()
    {
        VoiceContent voice = VoiceCodec.Encode(Speech(20), VoiceMode.Mode700C, maxFrames: 15 * 1000 / VoiceContent.FrameMs)!;

        Assert.Equal(15_000, voice.DurationMs);
    }

    [Fact]
    public void Frames_from_the_vectors_decode()
    {
        System.Text.Json.JsonElement input = Crypto.Vectors.Case("content.json", "voice Codec 2 700C, 2 s").GetProperty("input");
        var voice = new VoiceContent(VoiceMode.Mode700C, Crypto.Vectors.Hex(input, "frames"));

        Assert.Equal(50 * VoiceContent.SamplesPerFrame, VoiceCodec.Decode(voice).Length);
    }
}
