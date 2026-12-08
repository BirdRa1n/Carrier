using System.Buffers.Binary;
using Carrier.Core.Protocol;
using NSec.Cryptography;

namespace Carrier.Core.Crypto;

/// <summary>Seals and opens encrypted radio packets (PROTOCOL.md §5.4).</summary>
public static class PacketCipher
{
    public const int NonceLength = 12;

    private static readonly AeadAlgorithm Aead = AeadAlgorithm.ChaCha20Poly1305;

    /// <summary>Nonce: <c>src u32 || msg_id u32 || frag_idx u8 || type u8 || 00 00</c>.</summary>
    public static byte[] Nonce(RadioHeader header)
    {
        ArgumentNullException.ThrowIfNull(header);

        byte[] nonce = new byte[NonceLength];
        BinaryPrimitives.WriteUInt32LittleEndian(nonce, header.Source);
        BinaryPrimitives.WriteUInt32LittleEndian(nonce.AsSpan(4), header.MessageId);
        nonce[8] = header.FragmentIndex;
        nonce[9] = header.Type;
        return nonce;
    }

    /// <summary>Returns the full packet: header (with FRAG fields) followed by ciphertext and tag.</summary>
    public static byte[] Seal(RadioHeader header, ReadOnlySpan<byte> plaintext, ConversationKey key)
    {
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(key);
        if (!header.Flags.HasFlag(RadioPacketOptions.Encrypted))
        {
            throw new ArgumentException("Encrypted packets must set the ENCRYPTED flag.", nameof(header));
        }

        int headerLength = header.EncodedLength;
        int total = headerLength + plaintext.Length + PacketBudget.AuthTagLength;
        if (total > PacketBudget.MaxPacketLength)
        {
            throw new ArgumentException($"The packet would be {total} bytes; the limit is {PacketBudget.MaxPacketLength}.", nameof(plaintext));
        }

        byte[] packet = new byte[total];
        header.WriteTo(packet);

        byte[] aad = new byte[headerLength];
        header.WriteAssociatedData(aad);

        Aead.Encrypt(key.Key, Nonce(header), aad, plaintext, packet.AsSpan(headerLength));
        return packet;
    }

    /// <summary>
    /// Authenticates and decrypts <paramref name="packet"/>. Returns <c>false</c> when the packet
    /// was not encrypted with <paramref name="key"/> or was altered on the way.
    /// </summary>
    public static bool TryOpen(ReadOnlySpan<byte> packet, ConversationKey key, out RadioHeader? header, out byte[]? plaintext)
    {
        ArgumentNullException.ThrowIfNull(key);

        plaintext = null;
        header = RadioHeader.TryParse(packet);
        if (header is null || !header.Flags.HasFlag(RadioPacketOptions.Encrypted))
        {
            return false;
        }

        int headerLength = header.EncodedLength;
        if (packet.Length < headerLength + PacketBudget.AuthTagLength)
        {
            return false;
        }

        byte[] aad = new byte[headerLength];
        header.WriteAssociatedData(aad);

        byte[] output = new byte[packet.Length - headerLength - PacketBudget.AuthTagLength];
        if (!Aead.Decrypt(key.Key, Nonce(header), aad, packet[headerLength..], output))
        {
            return false;
        }

        plaintext = output;
        return true;
    }
}
