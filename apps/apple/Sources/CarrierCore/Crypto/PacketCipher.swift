import CryptoKit
import Foundation

/// A 32-byte ChaCha20-Poly1305 conversation key (PROTOCOL.md §5.3).
public struct ConversationKey: Sendable {
    public static let length = 32
    let key: SymmetricKey

    public init(bytes: Data) throws {
        guard bytes.count == Self.length else { throw CarrierCryptoError.invalidKey }
        key = SymmetricKey(data: bytes)
    }

    /// `HKDF-SHA256(X25519(me, them), salt = SHA-256(pubA || pubB), info = "carrier/v0/dm", 32)`,
    /// with the X25519 public keys in lexicographic order.
    public static func deriveDirect(me: CarrierIdentity, them: PublicIdentity) throws -> ConversationKey {
        let theirKey = try Curve25519.KeyAgreement.PublicKey(rawRepresentation: them.agreementKey)
        let secret = try me.agreement.sharedSecretFromKeyAgreement(with: theirKey)
        let mine = me.publicIdentity.agreementKey
        let theirs = them.agreementKey
        let ordered = theirs.lexicographicallyPrecedes(mine) ? theirs + mine : mine + theirs
        let salt = Data(SHA256.hash(data: ordered))
        let derived = secret.hkdfDerivedSymmetricKey(using: SHA256.self, salt: salt, sharedInfo: Data("carrier/v0/dm".utf8), outputByteCount: length)
        return ConversationKey(key: derived)
    }

    private init(key: SymmetricKey) { self.key = key }

    /// Raw bytes, for tests only. Never log them.
    public var rawBytes: Data { key.withUnsafeBytes { Data($0) } }
}

/// Seals and opens radio packets with ChaCha20-Poly1305 (PROTOCOL.md §5.4).
public enum PacketCipher {
    /// `src u32 || msg_id u32 || frag_idx u8 || type u8 || 00 00`.
    public static func nonce(_ header: RadioHeader) -> Data {
        var n = Data()
        n.appendLE(header.source)
        n.appendLE(header.messageId)
        n.append(header.fragmentIndex)
        n.append(header.type)
        n.append(contentsOf: [0, 0])
        return n
    }

    /// Header (cleartext) followed by `ciphertext || tag`.
    public static func seal(_ header: RadioHeader, plaintext: Data, key: ConversationKey) throws -> Data {
        guard header.flags.contains(.encrypted) else { throw CarrierCryptoError.missingEncryptedFlag }
        let total = header.encodedLength + plaintext.count + PacketBudget.authTagLength
        guard total <= PacketBudget.maxPacketLength else { throw CarrierCryptoError.packetTooLarge(total) }
        let box = try ChaChaPoly.seal(plaintext, using: key.key, nonce: ChaChaPoly.Nonce(data: nonce(header)), authenticating: header.associatedData())
        return header.bytes() + box.ciphertext + box.tag
    }

    /// The header and plaintext, or `nil` if the packet is malformed or does not authenticate.
    public static func open(_ packet: Data, key: ConversationKey) -> (RadioHeader, Data)? {
        guard let header = RadioHeader.parse(packet), header.flags.contains(.encrypted) else { return nil }
        let headerLength = header.encodedLength
        guard packet.count >= headerLength + PacketBudget.authTagLength,
              let nonce = try? ChaChaPoly.Nonce(data: nonce(header)) else { return nil }
        let body = packet.sub(from: headerLength)
        let ciphertext = body.sub(0, body.count - PacketBudget.authTagLength)
        let tag = body.sub(from: body.count - PacketBudget.authTagLength)
        guard let box = try? ChaChaPoly.SealedBox(nonce: nonce, ciphertext: ciphertext, tag: tag),
              let plaintext = try? ChaChaPoly.open(box, using: key.key, authenticating: header.associatedData()) else { return nil }
        return (header, plaintext)
    }
}
