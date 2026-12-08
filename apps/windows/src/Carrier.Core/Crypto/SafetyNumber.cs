using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using NSec.Cryptography;

namespace Carrier.Core.Crypto;

/// <summary>Safety number that two people compare in person (PROTOCOL.md §5.2).</summary>
public static class SafetyNumber
{
    public const int Groups = 8;

    private static readonly byte[] Label = Encoding.ASCII.GetBytes("carrier/v0/safety");

    /// <summary>Eight groups of five digits, identical on both devices.</summary>
    public static IReadOnlyList<string> Compute(PublicIdentity a, PublicIdentity b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);

        byte[] first = a.ToBytes();
        byte[] second = b.ToBytes();
        if (first.AsSpan().SequenceCompareTo(second) > 0)
        {
            (first, second) = (second, first);
        }

        byte[] digest = HashAlgorithm.Sha512.Hash([.. Label, .. first, .. second]);

        var groups = new string[Groups];
        Span<byte> block = stackalloc byte[8];
        for (int i = 0; i < Groups; i++)
        {
            block.Clear();
            digest.AsSpan(i * 5, 5).CopyTo(block[3..]);
            ulong value = BinaryPrimitives.ReadUInt64BigEndian(block) % 100000;
            groups[i] = value.ToString("D5", CultureInfo.InvariantCulture);
        }

        return groups;
    }

    /// <summary>Formatted for display, e.g. "12345 67890 …".</summary>
    public static string Format(PublicIdentity a, PublicIdentity b) => string.Join(' ', Compute(a, b));
}
