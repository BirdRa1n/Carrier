using System.Buffers.Binary;

namespace Carrier.Core.Messaging;

/// <summary>
/// Decrypted ACK content (PROTOCOL.md §5.6): <c>acked_msg_id u32</c>, <c>status u8</c> and, when
/// fragments are missing, a bitmap where bit <c>i</c> (byte <c>i / 8</c>, mask <c>1 &lt;&lt; (i % 8)</c>)
/// marks fragment <c>i</c> as received.
/// </summary>
public sealed record AckPayload(uint AckedMessageId, bool Complete, byte[] ReceivedBitmap)
{
    public static AckPayload ForComplete(uint messageId) => new(messageId, true, []);

    public static AckPayload ForPartial(uint messageId, byte[] receivedBitmap) => new(messageId, false, receivedBitmap);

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
        || (index / 8 < ReceivedBitmap.Length && (ReceivedBitmap[index / 8] & (1 << (index % 8))) != 0);

    public byte[] Encode()
    {
        byte[] bytes = new byte[5 + (Complete ? 0 : ReceivedBitmap.Length)];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, AckedMessageId);
        bytes[4] = Complete ? (byte)0 : (byte)1;
        if (!Complete)
        {
            ReceivedBitmap.CopyTo(bytes, 5);
        }

        return bytes;
    }

    public static AckPayload? TryDecode(ReadOnlySpan<byte> plaintext)
    {
        if (plaintext.Length < 5 || plaintext[4] > 1)
        {
            return null;
        }

        uint id = BinaryPrimitives.ReadUInt32LittleEndian(plaintext);
        return plaintext[4] == 0 ? ForComplete(id) : ForPartial(id, plaintext[5..].ToArray());
    }
}
