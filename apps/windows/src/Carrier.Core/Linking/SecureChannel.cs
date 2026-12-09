using System.Buffers.Binary;
using System.Text;
using NSec.Cryptography;

namespace Carrier.Core.Linking;

/// <summary>The peer does not know the link code, or broke the session. Close without telling it why.</summary>
public sealed class LinkSessionException : Exception
{
    public LinkSessionException()
    {
    }

    public LinkSessionException(string message)
        : base(message)
    {
    }

    public LinkSessionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// An encrypted session between two of the user's devices (PROTOCOL.md §7.3): ephemeral X25519,
/// HKDF-SHA256 salted with the shared secret, and ChaCha20-Poly1305 frames with counter nonces.
/// </summary>
public sealed class SecureChannel : IDisposable
{
    public const int MaxPlaintext = 4 * 1024 * 1024;
    public const int TagLength = 16;

    private static readonly byte[] SessionInfo = Encoding.ASCII.GetBytes("carrier/v0/session");
    private static readonly AeadAlgorithm Aead = AeadAlgorithm.ChaCha20Poly1305;

    private readonly Stream _stream;
    private readonly Key _sendKey;
    private readonly Key _receiveKey;
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private ulong _sent;
    private ulong _received;

    private SecureChannel(Stream stream, byte[] sendKey, byte[] receiveKey)
    {
        _stream = stream;
        _sendKey = Key.Import(Aead, sendKey, KeyBlobFormat.RawSymmetricKey);
        _receiveKey = Key.Import(Aead, receiveKey, KeyBlobFormat.RawSymmetricKey);
        Array.Clear(sendKey);
        Array.Clear(receiveKey);
    }

    /// <summary>How long to wait for each frame before giving up.</summary>
    public static TimeSpan FrameTimeout { get; } = TimeSpan.FromSeconds(30);

    /// <summary>Runs the handshake as the side that connected (the new device).</summary>
    public static Task<SecureChannel> InitiateAsync(Stream stream, LinkSecret secret, CancellationToken cancellationToken) =>
        HandshakeAsync(stream, secret, initiator: true, cancellationToken);

    /// <summary>Runs the handshake as the side that accepted the connection (the linked device).</summary>
    public static Task<SecureChannel> RespondAsync(Stream stream, LinkSecret secret, CancellationToken cancellationToken) =>
        HandshakeAsync(stream, secret, initiator: false, cancellationToken);

    public async Task SendAsync(ReadOnlyMemory<byte> plaintext, CancellationToken cancellationToken)
    {
        if (plaintext.Length > MaxPlaintext)
        {
            throw new ArgumentException("Frame too large.", nameof(plaintext));
        }

        await _sendGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            byte[] frame = Seal(_sendKey, _sent++, plaintext.Span);
            await _stream.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
            await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _sendGate.Release();
        }
    }

    /// <summary>Receives one frame, waiting at most <paramref name="timeout"/> (default <see cref="FrameTimeout"/>).</summary>
    public async Task<byte[]> ReceiveAsync(CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout ?? FrameTimeout);
        try
        {
            byte[] header = new byte[4];
            await _stream.ReadExactlyAsync(header, timeoutSource.Token).ConfigureAwait(false);
            uint length = BinaryPrimitives.ReadUInt32BigEndian(header);
            if (length < TagLength || length > MaxPlaintext + TagLength)
            {
                throw new LinkSessionException("Invalid frame length.");
            }

            byte[] body = new byte[length];
            await _stream.ReadExactlyAsync(body, timeoutSource.Token).ConfigureAwait(false);
            return Open(_receiveKey, _received++, header, body) ?? throw new LinkSessionException("A frame failed to decrypt.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new LinkSessionException("The other device stopped answering.");
        }
        catch (EndOfStreamException ex)
        {
            throw new LinkSessionException("The other device closed the connection.", ex);
        }
    }

    public void Dispose()
    {
        _sendKey.Dispose();
        _receiveKey.Dispose();
        _sendGate.Dispose();
    }

    /// <summary>HKDF output for the session: (k_i2r, k_r2i). Exposed for the test vectors.</summary>
    internal static (byte[] InitiatorToResponder, byte[] ResponderToInitiator) DeriveKeys(
        Key myEphemeral, ReadOnlySpan<byte> theirEphemeral, LinkSecret secret, ReadOnlySpan<byte> initiatorPublic, ReadOnlySpan<byte> responderPublic)
    {
        PublicKey their = PublicKey.Import(KeyAgreementAlgorithm.X25519, theirEphemeral, KeyBlobFormat.RawPublicKey);
        using SharedSecret shared = KeyAgreementAlgorithm.X25519.Agree(myEphemeral, their)
            ?? throw new LinkSessionException("Invalid ephemeral key.");

        byte[] info = [.. SessionInfo, .. initiatorPublic, .. responderPublic];
        byte[] okm = KeyDerivationAlgorithm.HkdfSha256.DeriveBytes(shared, secret.Bytes, info, 64);
        try
        {
            return (okm[..32], okm[32..]);
        }
        finally
        {
            Array.Clear(okm);
        }
    }

    /// <summary>One frame: <c>length u32 BE || ChaCha20-Poly1305(key, 0⁴ || n u64 BE, aad = length, plaintext)</c>.</summary>
    internal static byte[] Seal(Key key, ulong n, ReadOnlySpan<byte> plaintext)
    {
        byte[] frame = new byte[4 + plaintext.Length + TagLength];
        BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)(plaintext.Length + TagLength));
        Aead.Encrypt(key, Nonce(n), frame.AsSpan(0, 4), plaintext, frame.AsSpan(4));
        return frame;
    }

    internal static byte[]? Open(Key key, ulong n, ReadOnlySpan<byte> header, ReadOnlySpan<byte> body)
    {
        byte[] plaintext = new byte[body.Length - TagLength];
        return Aead.Decrypt(key, Nonce(n), header, body, plaintext) ? plaintext : null;
    }

    internal static Key ImportFrameKey(ReadOnlySpan<byte> key) => Key.Import(Aead, key, KeyBlobFormat.RawSymmetricKey);

    private static byte[] Nonce(ulong n)
    {
        byte[] nonce = new byte[12];
        BinaryPrimitives.WriteUInt64BigEndian(nonce.AsSpan(4), n);
        return nonce;
    }

    private static async Task<SecureChannel> HandshakeAsync(Stream stream, LinkSecret secret, bool initiator, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(secret);

        using Key ephemeral = Key.Create(KeyAgreementAlgorithm.X25519);
        byte[] mine = ephemeral.PublicKey.Export(KeyBlobFormat.RawPublicKey);
        byte[] theirs = new byte[32];

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(FrameTimeout);
        try
        {
            if (initiator)
            {
                await stream.WriteAsync(mine, timeout.Token).ConfigureAwait(false);
                await stream.FlushAsync(timeout.Token).ConfigureAwait(false);
                await stream.ReadExactlyAsync(theirs, timeout.Token).ConfigureAwait(false);
            }
            else
            {
                await stream.ReadExactlyAsync(theirs, timeout.Token).ConfigureAwait(false);
                await stream.WriteAsync(mine, timeout.Token).ConfigureAwait(false);
                await stream.FlushAsync(timeout.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new LinkSessionException("The other device stopped answering.");
        }
        catch (EndOfStreamException ex)
        {
            throw new LinkSessionException("The other device closed the connection.", ex);
        }

        (byte[] i2r, byte[] r2i) = initiator
            ? DeriveKeys(ephemeral, theirs, secret, mine, theirs)
            : DeriveKeys(ephemeral, theirs, secret, theirs, mine);
        return initiator ? new SecureChannel(stream, i2r, r2i) : new SecureChannel(stream, r2i, i2r);
    }
}
