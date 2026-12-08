using NSec.Cryptography;

namespace Carrier.Core.Crypto;

/// <summary>
/// The user's own identity: Ed25519 and X25519 key pairs (PROTOCOL.md §5.1). The private keys
/// never leave the app; persist them only through <see cref="ExportPrivateKeys"/> into the
/// platform's protected storage (docs/SECURITY.md).
/// </summary>
public sealed class CarrierIdentity : IDisposable
{
    private readonly Key _signing;
    private readonly Key _agreement;

    private CarrierIdentity(Key signing, Key agreement)
    {
        _signing = signing;
        _agreement = agreement;
        Public = new PublicIdentity(
            signing.PublicKey.Export(KeyBlobFormat.RawPublicKey),
            agreement.PublicKey.Export(KeyBlobFormat.RawPublicKey));
    }

    public PublicIdentity Public { get; }

    public uint Address => Public.Address;

    internal Key AgreementKey => _agreement;

    public static CarrierIdentity Generate() => new(
        Key.Create(SignatureAlgorithm.Ed25519, Exportable()),
        Key.Create(KeyAgreementAlgorithm.X25519, Exportable()));

    /// <summary>Restores an identity from its 32-byte Ed25519 seed and 32-byte X25519 private key.</summary>
    public static CarrierIdentity FromPrivateKeys(ReadOnlySpan<byte> signingSeed, ReadOnlySpan<byte> agreementPrivateKey) => new(
        Key.Import(SignatureAlgorithm.Ed25519, signingSeed, KeyBlobFormat.RawPrivateKey, Exportable()),
        Key.Import(KeyAgreementAlgorithm.X25519, agreementPrivateKey, KeyBlobFormat.RawPrivateKey, Exportable()));

    /// <summary>Raw private keys, for protected storage only. Never log or transmit them.</summary>
    public (byte[] SigningSeed, byte[] AgreementPrivateKey) ExportPrivateKeys() => (
        _signing.Export(KeyBlobFormat.RawPrivateKey),
        _agreement.Export(KeyBlobFormat.RawPrivateKey));

    // KeyCreationParameters is a ref struct, so it cannot be cached in a field.
    private static KeyCreationParameters Exportable() => new() { ExportPolicy = KeyExportPolicies.AllowPlaintextExport };

    public void Dispose()
    {
        _signing.Dispose();
        _agreement.Dispose();
    }
}
