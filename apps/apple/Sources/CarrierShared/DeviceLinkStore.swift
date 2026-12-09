import CarrierCore
import Foundation
import Security

/// A device that shares this identity, as listed under "Dispositivos vinculados".
struct LinkedDeviceRecord: Codable, Hashable, Identifiable {
    var index: Int
    var name: String
    var linkedAt: Date?

    var id: Int { index }
    var displayName: String { name.isEmpty ? "Dispositivo sem nome" : name }
}

/// The other devices of this identity (devices.json) and the sync key they share, which lives in
/// the Keychain next to the identity, this device only (D-029, D-030).
final class DeviceLinkStore: @unchecked Sendable {
    private struct Stored: Codable {
        var version = 1
        var devices: [LinkedDeviceRecord] = []
    }

    private static let service = "app.carrier.sync-key"
    private static let account = "default"

    private let lock = NSLock()
    private let persistent: Bool
    private var data: Stored
    /// The demo keeps its sync key here instead of the Keychain.
    private var memoryKey: Data?

    /// `persistent: false` (demo) keeps everything in memory.
    init(persistent: Bool) {
        self.persistent = persistent
        data = persistent ? JsonStore.load(Stored.self, "devices.json") ?? Stored() : Stored()
    }

    /// The other devices of this identity, in index order.
    var devices: [LinkedDeviceRecord] { lock.withLock { data.devices.sorted { $0.index < $1.index } } }

    /// The lowest index that neither this device nor a linked one uses (PROTOCOL.md §7.4).
    func freeIndex(ownIndex: Int) -> Int? {
        lock.withLock {
            (0..<MessageIdRange.maxDevices).first { index in index != ownIndex && !data.devices.contains { $0.index == index } }
        }
    }

    func add(_ device: LinkedDeviceRecord) {
        lock.withLock {
            data.devices.removeAll { $0.index == device.index }
            data.devices.append(device)
            save()
        }
    }

    /// The sync key, created and saved the first time a device is linked.
    func syncKey() throws -> Data {
        try lock.withLock {
            if let key = persistent ? Self.loadKey() : memoryKey { return key }
            let key = randomKey()
            if persistent { try Self.saveKey(key) } else { memoryKey = key }
            return key
        }
    }

    /// On the new device: the sync key and the devices it learned from the snapshot.
    func replace(syncKey: Data, devices: [LinkedDeviceRecord]) throws {
        try lock.withLock {
            if persistent { try Self.saveKey(syncKey) } else { memoryKey = syncKey }
            data = Stored(devices: devices)
            save()
        }
    }

    /// Forgets the devices and the sync key (the identity was deleted).
    func clear() {
        lock.withLock {
            if persistent { Self.deleteKey() }
            memoryKey = nil
            data = Stored()
            save()
        }
    }

    private func randomKey() -> Data {
        var bytes = [UInt8](repeating: 0, count: 32)
        precondition(SecRandomCopyBytes(kSecRandomDefault, bytes.count, &bytes) == errSecSuccess, "No random bytes")
        return Data(bytes)
    }

    private func save() {
        if persistent { JsonStore.save(data, "devices.json") }
    }

    // MARK: Keychain

    private static var query: [String: Any] {
        [kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: service, kSecAttrAccount as String: account]
    }

    private static func loadKey() -> Data? {
        var q = query
        q[kSecReturnData as String] = true
        var item: CFTypeRef?
        guard SecItemCopyMatching(q as CFDictionary, &item) == errSecSuccess, let data = item as? Data, data.count == 32 else { return nil }
        return data
    }

    private static func saveKey(_ key: Data) throws {
        deleteKey()
        var attributes = query
        attributes[kSecAttrLabel as String] = "Carrier — chave de sincronização"
        attributes[kSecAttrAccessible as String] = kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly
        attributes[kSecValueData as String] = key
        let status = SecItemAdd(attributes as CFDictionary, nil)
        guard status == errSecSuccess else { throw NSError(domain: NSOSStatusErrorDomain, code: Int(status)) }
    }

    private static func deleteKey() { SecItemDelete(query as CFDictionary) }
}
