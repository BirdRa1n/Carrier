import CryptoKit
import Foundation

/// RFC 4648 base32, uppercase, without padding (PROTOCOL.md §5.2).
public enum Base32 {
    private static let alphabet = Array("ABCDEFGHIJKLMNOPQRSTUVWXYZ234567")

    public static func encode(_ data: Data) -> String {
        var out = ""
        var buffer = 0
        var bits = 0
        for value in data {
            buffer = (buffer << 8) | Int(value)
            bits += 8
            while bits >= 5 {
                bits -= 5
                out.append(alphabet[(buffer >> bits) & 0x1F])
            }
            buffer &= (1 << bits) - 1
        }
        if bits > 0 { out.append(alphabet[(buffer << (5 - bits)) & 0x1F]) }
        return out
    }

    /// Accepts lowercase and trailing `=`; `nil` on a bad character or non-zero leftover bits.
    public static func decode(_ text: String) -> Data? {
        var out = Data()
        var buffer = 0
        var bits = 0
        for raw in text.uppercased() where raw != "=" {
            guard let value = alphabet.firstIndex(of: raw) else { return nil }
            buffer = (buffer << 5) | value
            bits += 5
            if bits >= 8 {
                bits -= 8
                out.append(UInt8((buffer >> bits) & 0xFF))
            }
            buffer &= (1 << bits) - 1
        }
        return buffer == 0 ? out : nil
    }
}

/// The public half of an identity: Ed25519 and X25519 public keys (PROTOCOL.md §5.1).
public struct PublicIdentity: Sendable, Hashable, Codable {
    public static let keyLength = 32
    public static let contactCodePrefix = "carrier:v0:"

    public let signingKey: Data
    public let agreementKey: Data

    public init(signingKey: Data, agreementKey: Data) throws {
        guard signingKey.count == Self.keyLength, agreementKey.count == Self.keyLength else {
            throw CarrierCryptoError.invalidKey
        }
        self.signingKey = Data(signingKey)
        self.agreementKey = Data(agreementKey)
    }

    public init(bytes: Data) throws {
        guard bytes.count == Self.keyLength * 2 else { throw CarrierCryptoError.invalidKey }
        try self.init(signingKey: bytes.sub(0, Self.keyLength), agreementKey: bytes.sub(Self.keyLength, Self.keyLength))
    }

    /// First 4 bytes of `SHA-256("carrier/v0/addr" || ed25519_pub || x25519_pub)`, little-endian.
    public var address: UInt32 {
        var input = Data("carrier/v0/addr".utf8)
        input.append(bytes)
        return Data(SHA256.hash(data: input)).readLE32(0)
    }

    public var bytes: Data { signingKey + agreementKey }
    public var contactCode: String { Self.contactCodePrefix + Base32.encode(bytes) }

    /// Parses `carrier:v0:<base32>`, ignoring case and whitespace.
    public init?(contactCode: String) {
        let compact = contactCode.filter { !$0.isWhitespace }
        guard compact.lowercased().hasPrefix(Self.contactCodePrefix),
              let bytes = Base32.decode(String(compact.dropFirst(Self.contactCodePrefix.count))),
              bytes.count == Self.keyLength * 2,
              let identity = try? PublicIdentity(bytes: bytes) else { return nil }
        self = identity
    }
}

public enum CarrierCryptoError: Error {
    case invalidKey
    case missingEncryptedFlag
    case packetTooLarge(Int)
}

/// The user's identity: Ed25519 (signing) and X25519 (key agreement) private keys.
/// The private keys never leave the app (docs/SECURITY.md).
public struct CarrierIdentity: Sendable {
    let signing: Curve25519.Signing.PrivateKey
    let agreement: Curve25519.KeyAgreement.PrivateKey
    public let publicIdentity: PublicIdentity

    public var address: UInt32 { publicIdentity.address }

    public static func generate() -> CarrierIdentity {
        try! CarrierIdentity(signing: .init(), agreement: .init())
    }

    public init(signingSeed: Data, agreementPrivateKey: Data) throws {
        try self.init(signing: .init(rawRepresentation: signingSeed), agreement: .init(rawRepresentation: agreementPrivateKey))
    }

    private init(signing: Curve25519.Signing.PrivateKey, agreement: Curve25519.KeyAgreement.PrivateKey) throws {
        self.signing = signing
        self.agreement = agreement
        publicIdentity = try PublicIdentity(signingKey: signing.publicKey.rawRepresentation,
                                            agreementKey: agreement.publicKey.rawRepresentation)
    }

    /// 64 bytes: the Ed25519 seed followed by the X25519 private key. For the Keychain only.
    public func exportPrivateKeys() -> Data { signing.rawRepresentation + agreement.rawRepresentation }

    public init(privateKeys: Data) throws {
        guard privateKeys.count == 64 else { throw CarrierCryptoError.invalidKey }
        try self.init(signingSeed: privateKeys.sub(0, 32), agreementPrivateKey: privateKeys.sub(32, 32))
    }
}

/// Safety number: 8 groups of 5 digits, the same on both devices (PROTOCOL.md §5.2).
public enum SafetyNumber {
    public static func compute(_ a: PublicIdentity, _ b: PublicIdentity) -> [String] {
        var first = a.bytes
        var second = b.bytes
        if second.lexicographicallyPrecedes(first) { swap(&first, &second) }
        var input = Data("carrier/v0/safety".utf8)
        input.append(first)
        input.append(second)
        let digest = [UInt8](SHA512.hash(data: input))
        return (0..<8).map { i in
            var value: UInt64 = 0
            for byte in digest[(i * 5)..<(i * 5 + 5)] { value = (value << 8) | UInt64(byte) }
            return String(format: "%05llu", value % 100_000)
        }
    }

    public static func format(_ a: PublicIdentity, _ b: PublicIdentity) -> String { compute(a, b).joined(separator: " ") }
}
