using System.Buffers.Binary;
using System.Text;

namespace Carrier.Core.Messaging;

/// <summary><c>content_type</c> of a decrypted DATA message (PROTOCOL.md §5.5).</summary>
public enum MessageContentType : byte
{
    Text = 0x01,
    Image = 0x02,
    GroupInvite = 0x03,
    ReadReceipt = 0x04,
    Voice = 0x05,
}

/// <summary>Image encoding of an image message (PROTOCOL.md §5.5).</summary>
public enum ImageMime : byte
{
    Jpeg = 1,
    WebP = 2,
    Avif = 3,
}

/// <summary>An image message: its encoding, size in pixels and the encoded file bytes.</summary>
public sealed record ImageContent(ImageMime Mime, int Width, int Height, byte[] Data)
{
    /// <summary>Largest accepted width or height (§5.5).</summary>
    public const int MaxDimension = 4096;

    /// <summary><c>mime u8</c>, <c>width u16</c>, <c>height u16</c>.</summary>
    public const int HeaderLength = 5;

    public static bool IsValidSize(int width, int height) =>
        width is > 0 and <= MaxDimension && height is > 0 and <= MaxDimension;
}

/// <summary>Codec 2 modes allowed in voice content (PROTOCOL.md §5.5). The value is the Codec 2 mode number.</summary>
public enum VoiceMode : byte
{
    /// <summary>1200 bit/s, 6 bytes per 40 ms frame; used at SF7–SF10.</summary>
    Mode1200 = 5,

    /// <summary>700 bit/s (700C), 4 bytes per 40 ms frame; used at SF11–SF12.</summary>
    Mode700C = 8,
}

/// <summary>
/// Voice content of §5.5: <c>codec u8</c> (1 = Codec 2), <c>mode u8</c>, <c>frame_count u16</c>, then
/// fixed-size codec frames back to back. Audio is 8 kHz mono; a frame is 40 ms (320 samples).
/// </summary>
public sealed record VoiceContent(VoiceMode Mode, byte[] Frames)
{
    public const byte CodecCodec2 = 1;

    /// <summary><c>codec u8</c>, <c>mode u8</c>, <c>frame_count u16</c>.</summary>
    public const int HeaderLength = 4;

    /// <summary>30 s (§5.5).</summary>
    public const int MaxFrames = 750;

    public const int FrameMs = 40;
    public const int SamplesPerFrame = 320;
    public const int SampleRate = 8000;

    public int FrameCount => Frames.Length / BytesPerFrame(Mode);

    public int DurationMs => FrameCount * FrameMs;

    public static int BytesPerFrame(VoiceMode mode) => mode == VoiceMode.Mode1200 ? 6 : 4;

    /// <summary>1200 at SF7–SF10, 700C at SF11–SF12.</summary>
    public static VoiceMode ModeFor(int spreadingFactor) => spreadingFactor >= 11 ? VoiceMode.Mode700C : VoiceMode.Mode1200;

    /// <summary>30 s, or 15 s at SF11–SF12.</summary>
    public static int MaxSecondsFor(int spreadingFactor) => spreadingFactor >= 11 ? 15 : 30;

    /// <summary>Plaintext length (content type included) of a voice message with <paramref name="frames"/> frames.</summary>
    public static int ContentLength(int frames, VoiceMode mode) => 1 + HeaderLength + (frames * BytesPerFrame(mode));
}

/// <summary>Decrypted DATA content: a type byte followed by type-specific bytes.</summary>
public sealed record MessageContent(MessageContentType Type, byte[] Body)
{
    public static MessageContent FromText(string text) => new(MessageContentType.Text, Encoding.UTF8.GetBytes(text));

    public static MessageContent FromImage(ImageContent image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (!Enum.IsDefined(image.Mime) || !ImageContent.IsValidSize(image.Width, image.Height))
        {
            throw new ArgumentException("Unsupported image type or size.", nameof(image));
        }

        byte[] body = new byte[ImageContent.HeaderLength + image.Data.Length];
        body[0] = (byte)image.Mime;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), (ushort)image.Width);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(3), (ushort)image.Height);
        image.Data.CopyTo(body, ImageContent.HeaderLength);
        return new MessageContent(MessageContentType.Image, body);
    }

    public static MessageContent FromVoice(VoiceContent voice)
    {
        ArgumentNullException.ThrowIfNull(voice);
        int count = voice.FrameCount;
        if (!Enum.IsDefined(voice.Mode) || count is < 1 or > VoiceContent.MaxFrames
            || voice.Frames.Length != count * VoiceContent.BytesPerFrame(voice.Mode))
        {
            throw new ArgumentException("Invalid voice content.", nameof(voice));
        }

        byte[] body = new byte[VoiceContent.HeaderLength + voice.Frames.Length];
        body[0] = VoiceContent.CodecCodec2;
        body[1] = (byte)voice.Mode;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2), (ushort)count);
        voice.Frames.CopyTo(body, VoiceContent.HeaderLength);
        return new MessageContent(MessageContentType.Voice, body);
    }

    /// <summary>
    /// The voice message, or <c>null</c> when the codec or mode is unknown, <c>frame_count</c> is 0,
    /// or the length does not match <c>frame_count</c> (§5.5).
    /// </summary>
    public VoiceContent? Voice
    {
        get
        {
            if (Type != MessageContentType.Voice || Body.Length <= VoiceContent.HeaderLength || Body[0] != VoiceContent.CodecCodec2)
            {
                return null;
            }

            var mode = (VoiceMode)Body[1];
            int count = BinaryPrimitives.ReadUInt16LittleEndian(Body.AsSpan(2));
            return Enum.IsDefined(mode) && count > 0 && Body.Length == VoiceContent.HeaderLength + (count * VoiceContent.BytesPerFrame(mode))
                ? new VoiceContent(mode, Body[VoiceContent.HeaderLength..])
                : null;
        }
    }

    public string? Text => Type == MessageContentType.Text ? Encoding.UTF8.GetString(Body) : null;

    /// <summary>The image, or <c>null</c> when this is not a valid image message (§5.5).</summary>
    public ImageContent? Image
    {
        get
        {
            if (Type != MessageContentType.Image || Body.Length <= ImageContent.HeaderLength)
            {
                return null;
            }

            var mime = (ImageMime)Body[0];
            int width = BinaryPrimitives.ReadUInt16LittleEndian(Body.AsSpan(1));
            int height = BinaryPrimitives.ReadUInt16LittleEndian(Body.AsSpan(3));
            return Enum.IsDefined(mime) && ImageContent.IsValidSize(width, height)
                ? new ImageContent(mime, width, height, Body[ImageContent.HeaderLength..])
                : null;
        }
    }

    public byte[] Encode() => [(byte)Type, .. Body];

    public static MessageContent? TryDecode(ReadOnlySpan<byte> plaintext) => plaintext.IsEmpty
        ? null
        : new MessageContent((MessageContentType)plaintext[0], plaintext[1..].ToArray());
}
