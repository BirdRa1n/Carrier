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

/// The `msg_id` counter (PROTOCOL.md §5.4). Like Windows, it reserves blocks of 64: the end of
/// the block is written to disk before its first value is used, so after a crash the app resumes
/// past anything it may have sent.
final class MessageIdStore: MessageIdSource, @unchecked Sendable {
    private static let block: UInt32 = 64
    private let lock = NSLock()
    private let url = AppPaths.file("msgid")
    private var next: UInt32
    private var reservedUntil: UInt32

    init() {
        let stored = (try? String(contentsOf: url, encoding: .utf8)).flatMap { UInt32($0.trimmingCharacters(in: .whitespacesAndNewlines)) } ?? 1
        next = max(stored, 1)
        reservedUntil = next
    }

    func allocate() -> UInt32 {
        lock.withLock {
            if next >= reservedUntil {
                reservedUntil = next &+ Self.block
                // Persist before handing out the value. A failed write is fatal: reusing a nonce breaks the cipher.
                do {
                    try String(reservedUntil).write(to: url, atomically: true, encoding: .utf8)
                } catch {
                    fatalError("Could not persist the msg_id counter: \(error)")
                }
            }
            defer { next &+= 1 }
            return next
        }
    }

    /// After restoring a backup the counter jumps ahead (docs/SECURITY.md).
    func jumpAhead() {
        lock.withLock {
            next &+= 1 << 30
            reservedUntil = next
        }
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
