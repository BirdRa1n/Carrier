import CryptoKit
import Foundation

/// The one-time secret behind a link code, and the discovery values derived from it
/// (PROTOCOL.md §7.1, §7.2).
public struct LinkSecret: Sendable {
    public static let length = 16
    public static let announcementLength = 32
    public static let prefix = "carrier-link:v0:"

    let bytes: Data
    let discoveryKey: Data
    /// UDP and TCP port for this code.
    public let port: UInt16

    public init(_ secret: Data) throws {
        guard secret.count == Self.length else { throw CarrierCryptoError.invalidKey }
        bytes = Data(secret)
        discoveryKey = Blake2b.hash(Data("carrier/v0/link-disc".utf8), key: bytes, outputLength: 32)
        let portHash = Blake2b.hash(Data("carrier/v0/link-port".utf8), key: bytes, outputLength: 32)
        port = 49152 + ((UInt16(portHash[0]) << 8 | UInt16(portHash[1])) % 16384)
    }

    public static func create() -> LinkSecret {
        let random = SymmetricKey(size: .bits128).withUnsafeBytes { Data($0) }
        return try! LinkSecret(random)
    }

    /// The text form: `carrier-link:v0:` and 26 base32 characters.
    public var code: String { Self.prefix + Base32.encode(bytes) }

    /// The 26 characters in groups of 4, for reading aloud or typing.
    public var groupedCode: String {
        let chars = Array(Base32.encode(bytes))
        return stride(from: 0, to: chars.count, by: 4).map { String(chars[$0..<min($0 + 4, chars.count)]) }.joined(separator: " ")
    }

    /// Reads a link code, with or without the `carrier-link:v0:` prefix, ignoring case, spaces,
    /// dashes and line breaks.
    public init?(code text: String) {
        var trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        if trimmed.lowercased().hasPrefix(Self.prefix) { trimmed = String(trimmed.dropFirst(Self.prefix.count)) }
        // The prefix has a dash of its own, so the separators are removed only after it.
        let compact = trimmed.filter { !$0.isWhitespace && $0 != "-" }
        guard compact.count == 26, let bytes = Base32.decode(compact), bytes.count == Self.length,
              let secret = try? LinkSecret(bytes) else { return nil }
        self = secret
    }

    /// A 32-byte announcement: a random nonce and its tag (PROTOCOL.md §7.2).
    public func createAnnouncement() -> Data {
        createAnnouncement(nonce: SymmetricKey(size: .bits128).withUnsafeBytes { Data($0) })
    }

    func createAnnouncement(nonce: Data) -> Data { nonce + Blake2b.hash(nonce, key: discoveryKey, outputLength: 16) }

    /// Whether a datagram is an announcement for this code, compared in constant time.
    public func isAnnouncement(_ datagram: Data) -> Bool {
        guard datagram.count == Self.announcementLength else { return false }
        let expected = Blake2b.hash(datagram.sub(0, 16), key: discoveryKey, outputLength: 16)
        let tag = datagram.sub(16, 16)
        var difference: UInt8 = 0
        for i in 0..<16 { difference |= expected[i] ^ tag[i] }
        return difference == 0
    }
}
