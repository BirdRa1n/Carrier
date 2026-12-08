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
