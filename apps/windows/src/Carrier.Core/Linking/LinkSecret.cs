using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Carrier.Core.Crypto;
using NSec.Cryptography;

namespace Carrier.Core.Linking;

/// <summary>
/// The one-time secret behind a link code, and the discovery values derived from it
/// (PROTOCOL.md §7.1, §7.2).
/// </summary>
public sealed class LinkSecret
{
    public const int Length = 16;
    public const int AnnouncementLength = 32;
    public const string Prefix = "carrier-link:v0:";

    private static readonly byte[] DiscInfo = Encoding.ASCII.GetBytes("carrier/v0/link-disc");
    private static readonly byte[] PortInfo = Encoding.ASCII.GetBytes("carrier/v0/link-port");

    private readonly byte[] _secret;
    private readonly byte[] _discKey;

    public LinkSecret(ReadOnlySpan<byte> secret)
    {
        if (secret.Length != Length)
        {
            throw new ArgumentException($"A link secret is {Length} bytes.", nameof(secret));
        }

        _secret = secret.ToArray();
        _discKey = Blake2b(_secret, DiscInfo, 32);
        byte[] portHash = Blake2b(_secret, PortInfo, 32);
        Port = 49152 + (BinaryPrimitives.ReadUInt16BigEndian(portHash) % 16384);
    }

    /// <summary>UDP and TCP port for this code.</summary>
    public int Port { get; }

    /// <summary>The text form: <c>carrier-link:v0:</c> and 26 base32 characters.</summary>
    public string Code => Prefix + Base32.Encode(_secret);

    /// <summary>The 26 characters in groups of 4, for reading aloud or typing.</summary>
    public string GroupedCode => string.Join(' ', Base32.Encode(_secret).Chunk(4).Select(c => new string(c)));

    internal ReadOnlySpan<byte> Bytes => _secret;

    internal ReadOnlySpan<byte> DiscoveryKey => _discKey;

    public static LinkSecret Create() => new(RandomNumberGenerator.GetBytes(Length));

    /// <summary>
    /// Reads a link code, with or without the <c>carrier-link:v0:</c> prefix, ignoring case, spaces,
    /// dashes and line breaks.
    /// </summary>
    public static bool TryParse(string? text, out LinkSecret? secret)
    {
        secret = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string trimmed = text.Trim();
        if (trimmed.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[Prefix.Length..];
        }

        // The prefix has a dash of its own, so the separators are removed only after it.
        string compact = new([.. trimmed.Where(c => !char.IsWhiteSpace(c) && c != '-')]);

        if (compact.Length != 26 || Base32.TryDecode(compact) is not { Length: Length } bytes)
        {
            return false;
        }

        secret = new LinkSecret(bytes);
        return true;
    }

    /// <summary>A 32-byte announcement: a random nonce and its tag (PROTOCOL.md §7.2).</summary>
    public byte[] CreateAnnouncement() => CreateAnnouncement(RandomNumberGenerator.GetBytes(16));

    internal byte[] CreateAnnouncement(ReadOnlySpan<byte> nonce) => [.. nonce, .. Blake2b(_discKey, nonce, 16)];

    /// <summary>Whether a datagram is an announcement for this code, compared in constant time.</summary>
    public bool IsAnnouncement(ReadOnlySpan<byte> datagram) =>
        datagram.Length == AnnouncementLength
        && CryptographicOperations.FixedTimeEquals(datagram[16..], Blake2b(_discKey, datagram[..16], 16));

    private static byte[] Blake2b(ReadOnlySpan<byte> key, ReadOnlySpan<byte> data, int size)
    {
        var algorithm = new Blake2bMac(key.Length, size);
        using Key mac = Key.Import(algorithm, key, KeyBlobFormat.RawSymmetricKey);
        return algorithm.Mac(mac, data);
    }
}
