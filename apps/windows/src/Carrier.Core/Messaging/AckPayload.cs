using System.Buffers.Binary;

namespace Carrier.Core.Messaging;

/// <summary>
/// Decrypted ACK content (PROTOCOL.md §5.6): <c>acked_msg_id u32</c>, <c>status u8</c> and, when
/// fragments are missing (<c>status = 1</c>), a bitmap where bit <c>i</c> (byte <c>i / 8</c>, mask
/// <c>1 &lt;&lt; (i % 8)</c>) marks fragment <c>i</c> as received; for a STREAM request
/// (<c>status = 2</c>, §5.7), one byte per layer with the symbols still needed.
/// </summary>
public sealed record AckPayload(uint AckedMessageId, byte Status, byte[] Data)
{
    public const byte StatusComplete = 0;
    public const byte StatusPartial = 1;
    public const byte StatusStreamNeed = 2;

    public static AckPayload ForComplete(uint messageId) => new(messageId, StatusComplete, []);

    public static AckPayload ForPartial(uint messageId, byte[] receivedBitmap) => new(messageId, StatusPartial, receivedBitmap);

    public static AckPayload ForStreamNeed(uint streamId, byte[] needPerLayer) => new(streamId, StatusStreamNeed, needPerLayer);

    public bool Complete => Status == StatusComplete;

    public byte[] ReceivedBitmap => Status == StatusPartial ? Data : [];

    /// <summary>Symbols still needed per layer, for <see cref="StatusStreamNeed"/>.</summary>
    public byte[] Need => Status == StatusStreamNeed ? Data : [];

    public static byte[] Bitmap(IReadOnlyList<bool> received)
    {
        ArgumentNullException.ThrowIfNull(received);

        byte[] bitmap = new byte[(received.Count + 7) / 8];
        for (int i = 0; i < received.Count; i++)
        {
            if (received[i])
            {
                bitmap[i / 8] |= (byte)(1 << (i % 8));
            }
        }

        return bitmap;
    }

    public bool HasFragment(int index) => Complete
        || (Status == StatusPartial && index / 8 < Data.Length && (Data[index / 8] & (1 << (index % 8))) != 0);

    public byte[] Encode()
    {
        byte[] bytes = new byte[5 + (Complete ? 0 : Data.Length)];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, AckedMessageId);
        bytes[4] = Status;
        if (!Complete)
        {
            Data.CopyTo(bytes, 5);
        }

        return bytes;
    }

    /// <summary>Returns <c>null</c> for a malformed ACK or an unknown status, which receivers ignore (§5.6).</summary>
    public static AckPayload? TryDecode(ReadOnlySpan<byte> plaintext)
    {
        if (plaintext.Length < 5 || plaintext[4] > StatusStreamNeed)
        {
            return null;
        }

        uint id = BinaryPrimitives.ReadUInt32LittleEndian(plaintext);
        return plaintext[4] switch
        {
            StatusComplete => ForComplete(id),
            StatusPartial => ForPartial(id, plaintext[5..].ToArray()),
            _ => plaintext.Length > 5 ? ForStreamNeed(id, plaintext[5..].ToArray()) : null,
        };
    }
}
