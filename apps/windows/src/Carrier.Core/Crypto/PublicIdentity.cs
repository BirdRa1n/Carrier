using System.Buffers.Binary;
using System.Text;
using NSec.Cryptography;

namespace Carrier.Core.Crypto;

/// <summary>
/// The public half of a user's identity: an Ed25519 signing key and an X25519 agreement key
/// (PROTOCOL.md §5.1). This is what a contact code carries.
/// </summary>
public sealed class PublicIdentity : IEquatable<PublicIdentity>
{
    public const int KeyLength = 32;
    public const string ContactCodePrefix = "carrier:v0:";

    private static readonly byte[] AddressLabel = Encoding.ASCII.GetBytes("carrier/v0/addr");

    private readonly byte[] _signingKey;
    private readonly byte[] _agreementKey;

    public PublicIdentity(ReadOnlySpan<byte> signingKey, ReadOnlySpan<byte> agreementKey)
    {
        if (signingKey.Length != KeyLength || agreementKey.Length != KeyLength)
        {
            throw new ArgumentException($"Public keys must be {KeyLength} bytes.");
        }

        _signingKey = signingKey.ToArray();
        _agreementKey = agreementKey.ToArray();
        Address = ComputeAddress(_signingKey, _agreementKey);
    }

    /// <summary>Ed25519 public key.</summary>
    public ReadOnlySpan<byte> SigningKey => _signingKey;

    /// <summary>X25519 public key.</summary>
    public ReadOnlySpan<byte> AgreementKey => _agreementKey;

    /// <summary>User address: first 4 bytes of SHA-256("carrier/v0/addr" || ed25519 || x25519), little-endian.</summary>
    public uint Address { get; }

    /// <summary>Address as shown in the UI, e.g. "A3F2091C" (PROTOCOL.md §2).</summary>
    public string AddressText => Address.ToString("X8", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary><c>ed25519_pub || x25519_pub</c>, the 64 bytes behind contact codes and safety numbers.</summary>
    public byte[] ToBytes() => [.. _signingKey, .. _agreementKey];

    /// <summary>Contact code: <c>carrier:v0:&lt;base32(ed25519_pub || x25519_pub)&gt;</c>.</summary>
    public string ToContactCode() => ContactCodePrefix + Base32.Encode(ToBytes());

    /// <summary>Parses a contact code; whitespace is ignored and the prefix is case-insensitive.</summary>
    public static bool TryParseContactCode(string? code, out PublicIdentity? identity)
    {
        identity = null;
        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        string compact = string.Concat(code.Where(c => !char.IsWhiteSpace(c)));
        if (!compact.StartsWith(ContactCodePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        byte[]? bytes = Base32.TryDecode(compact[ContactCodePrefix.Length..]);
        if (bytes is not { Length: KeyLength * 2 })
        {
            return false;
        }

        identity = FromBytes(bytes);
        return true;
    }

    public static PublicIdentity FromBytes(ReadOnlySpan<byte> bytes) => bytes.Length == KeyLength * 2
        ? new PublicIdentity(bytes[..KeyLength], bytes[KeyLength..])
        : throw new ArgumentException($"A public identity is {KeyLength * 2} bytes.", nameof(bytes));

    public bool Equals(PublicIdentity? other) =>
        other is not null && _signingKey.AsSpan().SequenceEqual(other._signingKey) && _agreementKey.AsSpan().SequenceEqual(other._agreementKey);

    public override bool Equals(object? obj) => Equals(obj as PublicIdentity);

    public override int GetHashCode() => (int)Address;

    private static uint ComputeAddress(byte[] signingKey, byte[] agreementKey)
    {
        byte[] digest = HashAlgorithm.Sha256.Hash([.. AddressLabel, .. signingKey, .. agreementKey]);
        return BinaryPrimitives.ReadUInt32LittleEndian(digest);
    }
}
