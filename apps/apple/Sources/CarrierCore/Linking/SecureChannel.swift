import CryptoKit
import Foundation

/// The peer does not know the link code, or broke the session. Close without telling it why.
public struct LinkSessionError: Error, CustomStringConvertible {
    public let description: String
    init(_ description: String) { self.description = description }
}

/// An encrypted session between two of the user's devices (PROTOCOL.md §7.3): ephemeral X25519,
/// HKDF-SHA256 salted with the shared secret, and ChaCha20-Poly1305 frames with counter nonces.
final class SecureChannel {
    static let maxPlaintext = 4 * 1024 * 1024
    static let tagLength = 16
    /// How long to wait for each frame before giving up.
    static let frameTimeout: TimeInterval = 30

    private static let sessionInfo = Data("carrier/v0/session".utf8)

    private let stream: LinkStream
    private let sendKey: SymmetricKey
    private let receiveKey: SymmetricKey
    private var sent: UInt64 = 0
    private var received: UInt64 = 0

    private init(stream: LinkStream, sendKey: SymmetricKey, receiveKey: SymmetricKey) {
        self.stream = stream
        self.sendKey = sendKey
        self.receiveKey = receiveKey
    }

    /// Runs the handshake as the side that connected (the new device).
    static func initiate(_ stream: LinkStream, secret: LinkSecret) throws -> SecureChannel {
        try handshake(stream, secret: secret, initiator: true)
    }

    /// Runs the handshake as the side that accepted the connection (the linked device).
    static func respond(_ stream: LinkStream, secret: LinkSecret) throws -> SecureChannel {
        try handshake(stream, secret: secret, initiator: false)
    }

    func send(_ plaintext: Data) throws {
        precondition(plaintext.count <= Self.maxPlaintext, "Frame too large")
        try stream.write(Self.seal(key: sendKey, n: sent, plaintext: plaintext))
        sent += 1
    }

    /// Receives one frame, waiting at most `timeout`.
    func receive(timeout: TimeInterval = frameTimeout) throws -> Data {
        let header = try stream.readExactly(4, timeout: timeout)
        let length = Int(header[0]) << 24 | Int(header[1]) << 16 | Int(header[2]) << 8 | Int(header[3])
        guard length >= Self.tagLength, length <= Self.maxPlaintext + Self.tagLength else {
            throw LinkSessionError("Invalid frame length.")
        }
        let body = try stream.readExactly(length, timeout: timeout)
        guard let plaintext = Self.open(key: receiveKey, n: received, header: header, body: body) else {
            throw LinkSessionError("A frame failed to decrypt.")
        }
        received += 1
        return plaintext
    }

    /// HKDF output for the session: (k_i2r, k_r2i). Exposed for the test vectors.
    static func deriveKeys(myEphemeral: Curve25519.KeyAgreement.PrivateKey, theirEphemeral: Data, secret: LinkSecret,
                           initiatorPublic: Data, responderPublic: Data) throws -> (SymmetricKey, SymmetricKey) {
        let their: Curve25519.KeyAgreement.PublicKey
        let shared: SharedSecret
        do {
            their = try .init(rawRepresentation: theirEphemeral)
            shared = try myEphemeral.sharedSecretFromKeyAgreement(with: their)
        } catch {
            throw LinkSessionError("Invalid ephemeral key.")
        }
        let ikm = shared.withUnsafeBytes { Data($0) }
        guard ikm.contains(where: { $0 != 0 }) else { throw LinkSessionError("Invalid ephemeral key.") }

        let okm = HKDF<SHA256>.deriveKey(inputKeyMaterial: SymmetricKey(data: ikm), salt: secret.bytes,
                                         info: sessionInfo + initiatorPublic + responderPublic, outputByteCount: 64)
        return okm.withUnsafeBytes { bytes in
            (SymmetricKey(data: Data(bytes[0..<32])), SymmetricKey(data: Data(bytes[32..<64])))
        }
    }

    /// One frame: `length u32 BE || ChaCha20-Poly1305(key, 0⁴ || n u64 BE, aad = length, plaintext)`.
    static func seal(key: SymmetricKey, n: UInt64, plaintext: Data) -> Data {
        let length = UInt32(plaintext.count + tagLength)
        let header = Data([UInt8(length >> 24), UInt8(length >> 16 & 0xFF), UInt8(length >> 8 & 0xFF), UInt8(length & 0xFF)])
        let box = try! ChaChaPoly.seal(plaintext, using: key, nonce: nonce(n), authenticating: header)
        return header + box.ciphertext + box.tag
    }

    static func open(key: SymmetricKey, n: UInt64, header: Data, body: Data) -> Data? {
        guard body.count >= tagLength,
              let box = try? ChaChaPoly.SealedBox(nonce: nonce(n), ciphertext: body.prefix(body.count - tagLength),
                                                  tag: body.suffix(tagLength)) else { return nil }
        return try? ChaChaPoly.open(box, using: key, authenticating: header)
    }

    private static func nonce(_ n: UInt64) -> ChaChaPoly.Nonce {
        var bytes = Data(count: 4)
        for shift in stride(from: 56, through: 0, by: -8) { bytes.append(UInt8(n >> UInt64(shift) & 0xFF)) }
        return try! ChaChaPoly.Nonce(data: bytes)
    }

    private static func handshake(_ stream: LinkStream, secret: LinkSecret, initiator: Bool) throws -> SecureChannel {
        let ephemeral = Curve25519.KeyAgreement.PrivateKey()
        let mine = ephemeral.publicKey.rawRepresentation
        let theirs: Data
        if initiator {
            try stream.write(mine)
            theirs = try stream.readExactly(32, timeout: frameTimeout)
        } else {
            theirs = try stream.readExactly(32, timeout: frameTimeout)
            try stream.write(mine)
        }

        let (i2r, r2i) = try initiator
            ? deriveKeys(myEphemeral: ephemeral, theirEphemeral: theirs, secret: secret, initiatorPublic: mine, responderPublic: theirs)
            : deriveKeys(myEphemeral: ephemeral, theirEphemeral: theirs, secret: secret, initiatorPublic: theirs, responderPublic: mine)
        return initiator
            ? SecureChannel(stream: stream, sendKey: i2r, receiveKey: r2i)
            : SecureChannel(stream: stream, sendKey: r2i, receiveKey: i2r)
    }
}
