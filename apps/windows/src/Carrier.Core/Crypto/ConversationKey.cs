using System.Text;
using NSec.Cryptography;

namespace Carrier.Core.Crypto;

/// <summary>Symmetric key of a conversation, used with ChaCha20-Poly1305 (PROTOCOL.md §5.3, §5.4).</summary>
public sealed class ConversationKey : IDisposable
{
    public const int Length = 32;

    private static readonly byte[] DirectInfo = Encoding.ASCII.GetBytes("carrier/v0/dm");

    private ConversationKey(Key key)
    {
        Key = key;
    }

    internal Key Key { get; }

    /// <summary>
    /// Direct conversation key: HKDF-SHA256(ikm = X25519(mine, theirs), salt = SHA-256(pubA || pubB),
    /// info = "carrier/v0/dm", L = 32), with the X25519 public keys in lexicographic order.
    /// </summary>
    public static ConversationKey DeriveDirect(CarrierIdentity me, PublicIdentity them)
    {
        ArgumentNullException.ThrowIfNull(me);
        ArgumentNullException.ThrowIfNull(them);

        byte[] raw = DeriveDirectBytes(me, them);
        try
        {
            return FromBytes(raw);
        }
        finally
        {
            Array.Clear(raw);
        }
    }

    /// <summary>Imports raw key bytes, e.g. a group key or a test vector.</summary>
    public static ConversationKey FromBytes(ReadOnlySpan<byte> key) => key.Length == Length
        ? new ConversationKey(Key.Import(AeadAlgorithm.ChaCha20Poly1305, key, KeyBlobFormat.RawSymmetricKey))
        : throw new ArgumentException($"Conversation keys are {Length} bytes.", nameof(key));

    /// <summary>The derived bytes, exposed only for the test vectors.</summary>
    internal static byte[] DeriveDirectBytes(CarrierIdentity me, PublicIdentity them)
    {
        PublicKey theirKey = PublicKey.Import(KeyAgreementAlgorithm.X25519, them.AgreementKey, KeyBlobFormat.RawPublicKey);
        using SharedSecret secret = KeyAgreementAlgorithm.X25519.Agree(me.AgreementKey, theirKey)
            ?? throw new CryptographicKeyException("The contact's X25519 key is not valid.");

        ReadOnlySpan<byte> mine = me.Public.AgreementKey;
        ReadOnlySpan<byte> theirs = them.AgreementKey;
        byte[] ordered = mine.SequenceCompareTo(theirs) <= 0 ? [.. mine, .. theirs] : [.. theirs, .. mine];
        byte[] salt = HashAlgorithm.Sha256.Hash(ordered);

        return KeyDerivationAlgorithm.HkdfSha256.DeriveBytes(secret, salt, DirectInfo, Length);
    }

    public void Dispose() => Key.Dispose();
}

/// <summary>A key could not be used (for example, an invalid public key).</summary>
public sealed class CryptographicKeyException : Exception
{
    public CryptographicKeyException()
    {
    }

    public CryptographicKeyException(string message)
        : base(message)
    {
    }

    public CryptographicKeyException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
