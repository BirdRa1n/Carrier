import CarrierCore
import Foundation
import Security

/// `~/Library/Application Support/Carrier`, created on first use.
enum AppPaths {
    static let root: URL = {
        // --demo keeps everything in a temporary folder, so it never touches the real profile.
        let url = CommandLine.arguments.contains("--demo")
            ? FileManager.default.temporaryDirectory.appendingPathComponent("CarrierDemo", isDirectory: true)
            : FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0].appendingPathComponent("Carrier", isDirectory: true)
        try? FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        return url
    }()

    /// Received and sent photos, under random names (docs/SECURITY.md).
    static let media: URL = {
        let url = root.appendingPathComponent("media", isDirectory: true)
        try? FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        return url
    }()

    static func file(_ name: String) -> URL { root.appendingPathComponent(name) }
}

/// The identity's private keys in the login Keychain, this device only (docs/SECURITY.md).
enum IdentityKeychain {
    private static let service = "app.carrier.identity"
    private static let account = "default"

    static func load() -> CarrierIdentity? {
        let query: [String: Any] = [kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: service,
                                    kSecAttrAccount as String: account, kSecReturnData as String: true]
        var item: CFTypeRef?
        guard SecItemCopyMatching(query as CFDictionary, &item) == errSecSuccess, let data = item as? Data else { return nil }
        return try? CarrierIdentity(privateKeys: data)
    }

    static func save(_ identity: CarrierIdentity) throws {
        delete()
        let attributes: [String: Any] = [kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: service,
                                         kSecAttrAccount as String: account, kSecAttrLabel as String: "Carrier — identidade",
                                         kSecAttrAccessible as String: kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly,
                                         kSecValueData as String: identity.exportPrivateKeys()]
        let status = SecItemAdd(attributes as CFDictionary, nil)
        guard status == errSecSuccess else { throw NSError(domain: NSOSStatusErrorDomain, code: Int(status)) }
    }

    static func delete() {
        SecItemDelete([kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: service, kSecAttrAccount as String: account] as CFDictionary)
    }
}

/// The `msg_id` counter (PROTOCOL.md §5.4), persisted as the next id to use. The range and block
/// reservation rules live in `MessageIdAllocator` (CarrierCore), shared with the tests.
final class MessageIdStore: MessageIdSource, @unchecked Sendable {
    private let url = AppPaths.file("msgid")
    private let lock = NSLock()
    private var allocator: MessageIdAllocator

    init() {
        let url = url
        let stored = (try? String(contentsOf: url, encoding: .utf8)).flatMap { UInt32($0.trimmingCharacters(in: .whitespacesAndNewlines)) } ?? 0
        allocator = MessageIdAllocator(stored: stored) { try Self.persist($0, to: url) }
    }

    /// This device's index: the top 3 bits of its `msg_id` range.
    var deviceIndex: Int { lock.withLock { allocator }.deviceIndex }

    func allocate() -> UInt32 { lock.withLock { allocator }.allocate() }

    /// After restoring a backup the counter jumps ahead inside this device's range (docs/SECURITY.md).
    /// Returns `false` if the range has no room left.
    @discardableResult
    func jumpAhead() throws -> Bool { try lock.withLock { allocator }.jumpForRestore() }

    /// Starts the range a linked device was given (PROTOCOL.md §7.4). Only for a profile that has
    /// no identity yet, so no id of this identity was ever sent from here.
    func startRange(deviceIndex: Int) throws {
        let first = MessageIdRange.compose(deviceIndex: deviceIndex, counter: 0)
        let url = url
        try Self.persist(first, to: url)
        lock.withLock { allocator = MessageIdAllocator(stored: first) { try Self.persist($0, to: url) } }
    }

    private static func persist(_ next: UInt32, to url: URL) throws {
        try String(next).write(to: url, atomically: true, encoding: .utf8)
    }
}

/// A saved contact.
struct Contact: Codable, Identifiable, Hashable {
    var identity: PublicIdentity
    var name: String
    var verified = false
    var addedAt = Date()

    var id: UInt32 { identity.address }
    var address: UInt32 { identity.address }
    var initials: String {
        let parts = name.split(separator: " ").prefix(2)
        let letters = parts.compactMap(\.first).map(String.init).joined()
        return letters.isEmpty ? "?" : letters.uppercased()
    }
}

/// A message in a conversation's history.
struct ChatMessage: Codable, Identifiable, Hashable {
    var id = UUID()
    var contact: UInt32
    var outgoing: Bool
    var date: Date
    var messageId: UInt32
    var text: String?
    /// File name under `AppPaths.media`.
    var imageFile: String?
    var imageWidth: Int?
    var imageHeight: Int?
    var imageBytes: Int?
    var isPreview = false
    /// Voice content (§5.5, without the content type byte) under `AppPaths.media`.
    var voiceFile: String?
    var voiceMs: Int?
    // Outgoing
    var state: DeliveryState?
    var attempt = 0
    var fragmentsSent = 0
    var fragmentsToSend = 0
    var failureReason: String?
    // Incoming
    var hops: Int?
    var rssi: Int?
    var snr: Double?
}

/// JSON files in the profile (D-011): contacts and history. Unencrypted, like Windows v0.
enum JsonStore {
    static func load<T: Decodable>(_ type: T.Type, _ name: String) -> T? {
        guard let data = try? Data(contentsOf: AppPaths.file(name)) else { return nil }
        return try? JSONDecoder().decode(T.self, from: data)
    }

    static func save<T: Encodable>(_ value: T, _ name: String) {
        guard let data = try? JSONEncoder().encode(value) else { return }
        try? data.write(to: AppPaths.file(name), options: .atomic)
    }
}

extension ChatMessage {
    /// One line for lists and notifications.
    var summary: String {
        if let text { return text }
        if let ms = voiceMs { return "Mensagem de voz · \(Formats.duration(ms))" }
        return "Foto"
    }
}
