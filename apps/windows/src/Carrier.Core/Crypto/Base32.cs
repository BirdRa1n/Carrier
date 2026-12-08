using System.Text;

namespace Carrier.Core.Crypto;

/// <summary>
/// RFC 4648 base32 (alphabet A–Z, 2–7), written in upper case without padding and read
/// case-insensitively, as used by contact codes (PROTOCOL.md §5.2).
/// </summary>
public static class Base32
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static string Encode(ReadOnlySpan<byte> data)
    {
        var builder = new StringBuilder(((data.Length * 8) + 4) / 5);
        int buffer = 0;
        int bits = 0;

        foreach (byte value in data)
        {
            buffer = (buffer << 8) | value;
            bits += 8;
            while (bits >= 5)
            {
                bits -= 5;
                builder.Append(Alphabet[(buffer >> bits) & 0x1F]);
            }
        }

        if (bits > 0)
        {
            builder.Append(Alphabet[(buffer << (5 - bits)) & 0x1F]);
        }

        return builder.ToString();
    }

    /// <summary>Decodes <paramref name="text"/>; returns <c>null</c> if it is not valid base32.</summary>
    public static byte[]? TryDecode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        string trimmed = text.TrimEnd('=');
        var output = new List<byte>((trimmed.Length * 5) / 8);
        int buffer = 0;
        int bits = 0;

        foreach (char raw in trimmed)
        {
            int value = Alphabet.IndexOf(char.ToUpperInvariant(raw), StringComparison.Ordinal);
            if (value < 0)
            {
                return null;
            }

            buffer = (buffer << 5) | value;
            bits += 5;
            if (bits >= 8)
            {
                bits -= 8;
                output.Add((byte)(buffer >> bits));
            }
        }

        // Leftover bits must be zero padding, otherwise the text was truncated or altered.
        return (buffer & ((1 << bits) - 1)) == 0 ? [.. output] : null;
    }
}
