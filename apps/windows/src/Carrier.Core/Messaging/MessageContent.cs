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

/// <summary>Decrypted DATA content: a type byte followed by type-specific bytes.</summary>
public sealed record MessageContent(MessageContentType Type, byte[] Body)
{
    public static MessageContent FromText(string text) => new(MessageContentType.Text, Encoding.UTF8.GetBytes(text));

    public string? Text => Type == MessageContentType.Text ? Encoding.UTF8.GetString(Body) : null;

    public byte[] Encode() => [(byte)Type, .. Body];

    public static MessageContent? TryDecode(ReadOnlySpan<byte> plaintext) => plaintext.IsEmpty
        ? null
        : new MessageContent((MessageContentType)plaintext[0], plaintext[1..].ToArray());
}
