import Foundation

public enum LinkMessageType: UInt8 {
    case hello = 0x01, identity, snapshot, media, done, linked, refused
}

public enum LinkRole: UInt8 {
    case newDevice = 0, linkedDevice = 1
}

public enum LinkRefusal: UInt8, Sendable {
    case hasIdentity = 1, noFreeDeviceIndex = 2, wrongRoleOrVersion = 3
}

/// What the linked device hands over (PROTOCOL.md §7.4 IDENTITY).
public struct LinkIdentity: Sendable {
    public var signingSeed: Data
    public var agreementPrivateKey: Data
    public var syncKey: Data
    public var deviceIndex: Int

    public init(signingSeed: Data, agreementPrivateKey: Data, syncKey: Data, deviceIndex: Int) {
        self.signingSeed = signingSeed
        self.agreementPrivateKey = agreementPrivateKey
        self.syncKey = syncKey
        self.deviceIndex = deviceIndex
    }
}

/// Encodes and decodes the plaintext of linking frames (PROTOCOL.md §7.4).
enum LinkMessages {
    static let version: UInt8 = 0
    static let maxNameBytes = 64
    static let keyLength = 32

    static func hello(_ role: LinkRole, name: String) -> Data {
        Data([LinkMessageType.hello.rawValue, version, role.rawValue]) + encode(name, maxBytes: maxNameBytes)
    }

    static func identity(_ identity: LinkIdentity) -> Data {
        precondition([identity.signingSeed, identity.agreementPrivateKey, identity.syncKey].allSatisfy { $0.count == keyLength }, "Keys are 32 bytes")
        return Data([LinkMessageType.identity.rawValue]) + identity.signingSeed + identity.agreementPrivateKey + identity.syncKey
            + Data([UInt8(identity.deviceIndex)])
    }

    static func snapshot(_ snapshot: LinkSnapshot) throws -> Data {
        let encoder = JSONEncoder()
        encoder.outputFormatting = .withoutEscapingSlashes
        return Data([LinkMessageType.snapshot.rawValue]) + (try encoder.encode(snapshot))
    }

    static func media(_ name: String, _ bytes: Data) -> Data {
        Data([LinkMessageType.media.rawValue]) + encode(name, maxBytes: 255) + bytes
    }

    static func done() -> Data { Data([LinkMessageType.done.rawValue]) }
    static func linked() -> Data { Data([LinkMessageType.linked.rawValue]) }
    static func refused(_ reason: LinkRefusal) -> Data { Data([LinkMessageType.refused.rawValue, reason.rawValue]) }

    static func type(of message: Data) throws -> LinkMessageType {
        guard let first = message.first, let type = LinkMessageType(rawValue: first) else { throw LinkSessionError("Unknown message.") }
        return type
    }

    static func readHello(_ message: Data) throws -> (version: UInt8, role: LinkRole?, name: String) {
        try expect(message, .hello, minLength: 4)
        return (message.byte(1), LinkRole(rawValue: message.byte(2)), try readString(message, at: 3).text)
    }

    static func readIdentity(_ message: Data) throws -> LinkIdentity {
        try expect(message, .identity, minLength: 1 + 3 * keyLength + 1)
        let index = Int(message.byte(1 + 3 * keyLength))
        guard index < MessageIdRange.maxDevices else { throw LinkSessionError("Invalid device index.") }
        return LinkIdentity(signingSeed: message.sub(1, 32), agreementPrivateKey: message.sub(33, 32), syncKey: message.sub(65, 32), deviceIndex: index)
    }

    static func readSnapshot(_ message: Data) throws -> LinkSnapshot {
        try expect(message, .snapshot, minLength: 1)
        do {
            return try JSONDecoder().decode(LinkSnapshot.self, from: message.sub(from: 1))
        } catch {
            throw LinkSessionError("Invalid snapshot.")
        }
    }

    static func readMedia(_ message: Data) throws -> (name: String, bytes: Data) {
        try expect(message, .media, minLength: 2)
        let (name, next) = try readString(message, at: 1)
        return (name, message.sub(from: next))
    }

    static func readRefused(_ message: Data) throws -> LinkRefusal {
        try expect(message, .refused, minLength: 2)
        return LinkRefusal(rawValue: message.byte(1)) ?? .wrongRoleOrVersion
    }

    private static func expect(_ message: Data, _ type: LinkMessageType, minLength: Int) throws {
        guard try Self.type(of: message) == type, message.count >= minLength else { throw LinkSessionError("Expected \(type).") }
    }

    /// `u8 length || UTF-8`, cut on a character boundary.
    static func encode(_ text: String, maxBytes: Int) -> Data {
        var bytes = Data(text.utf8)
        if bytes.count > maxBytes {
            var length = maxBytes
            while length > 0, bytes[length] & 0xC0 == 0x80 { length -= 1 }
            bytes = bytes.prefix(length)
        }
        return Data([UInt8(bytes.count)]) + bytes
    }

    private static func readString(_ message: Data, at offset: Int) throws -> (text: String, next: Int) {
        let length = Int(message.byte(offset))
        let end = offset + 1 + length
        guard end <= message.count else { throw LinkSessionError("Truncated string.") }
        guard let text = String(data: message.sub(offset + 1, length), encoding: .utf8) else { throw LinkSessionError("Invalid UTF-8.") }
        return (text, end)
    }
}

// MARK: SNAPSHOT (PROTOCOL.md §7.5)

/// Contacts and history handed to a new device. Missing fields take their defaults and unknown
/// fields are ignored, as the protocol asks of readers.
public struct LinkSnapshot: Codable, Sendable {
    public var devices: [LinkDevice] = []
    public var contacts: [LinkContact] = []
    public var messages: [LinkMessage] = []

    public init(devices: [LinkDevice] = [], contacts: [LinkContact] = [], messages: [LinkMessage] = []) {
        self.devices = devices
        self.contacts = contacts
        self.messages = messages
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        devices = try c.decodeIfPresent([LinkDevice].self, forKey: .devices) ?? []
        contacts = try c.decodeIfPresent([LinkContact].self, forKey: .contacts) ?? []
        messages = try c.decodeIfPresent([LinkMessage].self, forKey: .messages) ?? []
    }
}

public struct LinkDevice: Codable, Sendable, Equatable {
    public var index: Int
    public var name: String

    public init(index: Int, name: String) {
        self.index = index
        self.name = name
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        index = try c.decodeIfPresent(Int.self, forKey: .index) ?? 0
        name = try c.decodeIfPresent(String.self, forKey: .name) ?? ""
    }
}

public struct LinkContact: Codable, Sendable {
    public var name: String
    /// Hex of `ed25519_pub || x25519_pub`.
    public var keys: String
    public var verified: Bool
    /// Unix milliseconds.
    public var added: Int64

    public init(name: String, keys: String, verified: Bool, added: Int64) {
        self.name = name
        self.keys = keys
        self.verified = verified
        self.added = added
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        name = try c.decodeIfPresent(String.self, forKey: .name) ?? ""
        keys = try c.decodeIfPresent(String.self, forKey: .keys) ?? ""
        verified = try c.decodeIfPresent(Bool.self, forKey: .verified) ?? false
        added = try c.decodeIfPresent(Int64.self, forKey: .added) ?? 0
    }
}

public struct LinkMessage: Codable, Sendable {
    public static let received = "received"
    public static let delivered = "delivered"
    public static let notConfirmed = "not_confirmed"
    public static let failed = "failed"

    public var contact: UInt32
    public var outgoing: Bool
    /// Unix milliseconds.
    public var time: Int64
    public var messageId: UInt32
    public var status: String
    public var text: String
    public var image: LinkImage?
    public var voice: LinkVoice?

    enum CodingKeys: String, CodingKey {
        case contact, outgoing, time, messageId = "msg_id", status, text, image, voice
    }

    public init(contact: UInt32, outgoing: Bool, time: Int64, messageId: UInt32, status: String, text: String,
                image: LinkImage? = nil, voice: LinkVoice? = nil) {
        self.contact = contact
        self.outgoing = outgoing
        self.time = time
        self.messageId = messageId
        self.status = status
        self.text = text
        self.image = image
        self.voice = voice
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        contact = try c.decodeIfPresent(UInt32.self, forKey: .contact) ?? 0
        outgoing = try c.decodeIfPresent(Bool.self, forKey: .outgoing) ?? false
        time = try c.decodeIfPresent(Int64.self, forKey: .time) ?? 0
        messageId = try c.decodeIfPresent(UInt32.self, forKey: .messageId) ?? 0
        status = try c.decodeIfPresent(String.self, forKey: .status) ?? Self.received
        text = try c.decodeIfPresent(String.self, forKey: .text) ?? ""
        image = try c.decodeIfPresent(LinkImage.self, forKey: .image)
        voice = try c.decodeIfPresent(LinkVoice.self, forKey: .voice)
    }
}

public struct LinkImage: Codable, Sendable {
    public var file: String
    public var width: Int
    public var height: Int
    public var bytes: Int

    public init(file: String, width: Int, height: Int, bytes: Int) {
        self.file = file
        self.width = width
        self.height = height
        self.bytes = bytes
    }
}

public struct LinkVoice: Codable, Sendable {
    public var file: String
    public var ms: Int

    public init(file: String, ms: Int) {
        self.file = file
        self.ms = ms
    }
}

extension LinkSnapshot {
    /// Every media file the messages name, once each.
    var mediaFiles: [String] {
        var seen = Set<String>()
        return messages.flatMap { [$0.image?.file, $0.voice?.file] }
            .compactMap { $0 }
            .filter { !$0.isEmpty && seen.insert($0).inserted }
    }
}
