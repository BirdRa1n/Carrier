using System.Text;

namespace Carrier.Core.Protocol;

/// <summary>Size limits of a radio packet (PROTOCOL.md §4 and §5.4).</summary>
public static class PacketBudget
{
    public const int MaxPacketLength = 255;
    public const int HeaderLength = 15;
    public const int FragmentFieldsLength = 2;
    public const int AuthTagLength = 16;

    /// <summary>Plaintext bytes that fit in a single, unfragmented packet.</summary>
    public const int SinglePacketPayload = MaxPacketLength - HeaderLength - AuthTagLength;

    /// <summary>Plaintext bytes that fit in each fragment.</summary>
    public const int FragmentPayload = SinglePacketPayload - FragmentFieldsLength;

    public const int MaxFragments = 255;

    /// <summary>Number of radio packets needed for <paramref name="plaintextLength"/> bytes of decrypted content.</summary>
    public static int PacketsFor(int plaintextLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(plaintextLength);

        if (plaintextLength <= SinglePacketPayload)
        {
            return 1;
        }

        return (plaintextLength + FragmentPayload - 1) / FragmentPayload;
    }

    /// <summary>Plaintext length of a text message: the content-type byte plus the UTF-8 text (§5.5).</summary>
    public static int TextPlaintextLength(string text) => 1 + Encoding.UTF8.GetByteCount(text);
}
