using System.Buffers.Binary;
using Carrier.Core.Messaging;

namespace Carrier.Voice;

/// <summary>
/// Codec 2 encoding and decoding of voice content (PROTOCOL.md §5.5).
/// Audio is 8 kHz mono, signed 16-bit; one frame is 40 ms (320 samples).
/// </summary>
public static unsafe class VoiceCodec
{
    /// <summary>
    /// Encodes speech into frames. The last partial frame is padded with silence; anything past
    /// <paramref name="maxFrames"/> is dropped. <c>null</c> for no audio.
    /// </summary>
    public static VoiceContent? Encode(ReadOnlySpan<short> samples, VoiceMode mode, int maxFrames = VoiceContent.MaxFrames)
    {
        if (samples.IsEmpty)
        {
            return null;
        }

        nint codec = Codec2Native.Create((int)mode);
        if (codec == 0)
        {
            return null;
        }

        try
        {
            int perFrame = Codec2Native.SamplesPerFrame(codec);
            int bytes = Codec2Native.BytesPerFrame(codec);
            int spareBits = (bytes * 8) - Codec2Native.BitsPerFrame(codec);
            if (perFrame != VoiceContent.SamplesPerFrame || bytes != VoiceContent.BytesPerFrame(mode))
            {
                throw new InvalidOperationException("Unexpected Codec 2 frame size.");
            }

            int count = Math.Min((samples.Length + perFrame - 1) / perFrame, maxFrames);
            byte[] frames = new byte[count * bytes];
            Span<short> input = stackalloc short[perFrame];
            for (int f = 0; f < count; f++)
            {
                input.Clear();
                ReadOnlySpan<short> chunk = samples.Slice(f * perFrame, Math.Min(perFrame, samples.Length - (f * perFrame)));
                chunk.CopyTo(input);
                fixed (short* speech = input)
                fixed (byte* output = &frames[f * bytes])
                {
                    Codec2Native.Encode(codec, output, speech);
                }

                // Unused low-order bits of the last byte are zero (§5.5).
                if (spareBits > 0)
                {
                    frames[(f * bytes) + bytes - 1] &= unchecked((byte)(0xFF << spareBits));
                }
            }

            return new VoiceContent(mode, frames);
        }
        finally
        {
            Codec2Native.Destroy(codec);
        }
    }

    /// <summary>Decodes voice content back into 8 kHz speech.</summary>
    public static short[] Decode(VoiceContent voice)
    {
        ArgumentNullException.ThrowIfNull(voice);
        nint codec = Codec2Native.Create((int)voice.Mode);
        if (codec == 0)
        {
            return [];
        }

        try
        {
            int perFrame = Codec2Native.SamplesPerFrame(codec);
            int bytes = VoiceContent.BytesPerFrame(voice.Mode);
            short[] samples = new short[voice.FrameCount * perFrame];
            fixed (short* output = samples)
            fixed (byte* input = voice.Frames)
            {
                for (int f = 0; f < voice.FrameCount; f++)
                {
                    Codec2Native.Decode(codec, output + (f * perFrame), input + (f * bytes));
                }
            }

            return samples;
        }
        finally
        {
            Codec2Native.Destroy(codec);
        }
    }

    /// <summary>A 16-bit PCM mono WAV file.</summary>
    public static byte[] Wav(ReadOnlySpan<short> samples, int sampleRate = VoiceContent.SampleRate)
    {
        int dataBytes = samples.Length * 2;
        byte[] wav = new byte[44 + dataBytes];
        Span<byte> d = wav;
        "RIFF"u8.CopyTo(d);
        BinaryPrimitives.WriteUInt32LittleEndian(d[4..], (uint)(36 + dataBytes));
        "WAVEfmt "u8.CopyTo(d[8..]);
        BinaryPrimitives.WriteUInt32LittleEndian(d[16..], 16);
        BinaryPrimitives.WriteUInt16LittleEndian(d[20..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(d[22..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(d[24..], (uint)sampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(d[28..], (uint)(sampleRate * 2));
        BinaryPrimitives.WriteUInt16LittleEndian(d[32..], 2);
        BinaryPrimitives.WriteUInt16LittleEndian(d[34..], 16);
        "data"u8.CopyTo(d[36..]);
        BinaryPrimitives.WriteUInt32LittleEndian(d[40..], (uint)dataBytes);
        for (int i = 0; i < samples.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(d[(44 + (i * 2))..], samples[i]);
        }

        return wav;
    }

    /// <summary>Relative level (0…1) of <paramref name="bars"/> slices of the audio, for a waveform.</summary>
    public static float[] Levels(ReadOnlySpan<short> samples, int bars)
    {
        if (samples.IsEmpty || bars <= 0)
        {
            return [];
        }

        int step = Math.Max(1, samples.Length / bars);
        var levels = new List<float>(bars);
        for (int i = 0; i < samples.Length && levels.Count < bars; i += step)
        {
            int end = Math.Min(i + step, samples.Length);
            double sum = 0;
            for (int j = i; j < end; j++)
            {
                sum += (double)samples[j] * samples[j];
            }

            levels.Add((float)(Math.Sqrt(sum / (end - i)) / 32768));
        }

        float peak = Math.Max(levels.Max(), 0.0001f);
        return [.. levels.Select(l => Math.Min(1, l / peak))];
    }
}
