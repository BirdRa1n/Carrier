#if canImport(AppKit)
import AppKit
#else
import UIKit
#endif
import CarrierCore
import Foundation

enum LinkJoinError: Error {
    /// This device already has an identity; linking only fills an empty one.
    case hasIdentity
    /// The keys the other device sent are not a valid identity.
    case invalidIdentity
}

/// What the new device keeps from a link, prepared off the main thread.
struct ReceivedLink {
    var identity: CarrierIdentity
    var deviceIndex: Int
    var syncKey: Data
    var devices: [LinkedDeviceRecord]
    var contacts: [Contact]
    var messages: [ChatMessage]
}

/// Device linking (PROTOCOL.md §7, D-029, D-030): copying this identity to another device, or
/// receiving one. The protocol lives in `DeviceLinker` (CarrierCore).
extension AppModel {
    /// The name other devices see for this one (only inside a link session).
    static var deviceName: String {
        #if os(macOS)
        Host.current().localizedName ?? "Mac"
        #else
        UIDevice.current.name
        #endif
    }

    /// This device's number, from 1 to 8.
    var deviceNumber: Int { ids.deviceIndex + 1 }

    var devicesSummary: String {
        guard identity != nil else { return "Crie uma identidade ou receba a de outro dispositivo com um código de vínculo." }
        let others = linkedDevices.isEmpty ? "Nenhum outro dispositivo vinculado."
            : linkedDevices.count == 1 ? "1 outro vinculado." : "\(linkedDevices.count) outros vinculados."
        return "Este dispositivo: \(Self.deviceName) (nº \(deviceNumber) de \(MessageIdRange.maxDevices)). " + others
    }

    /// Offers this identity to a new device until it links or the task is cancelled (the code
    /// expired or the user cancelled). Returns the new device.
    func offerLink(_ secret: LinkSecret) async throws -> LinkedDeviceRecord {
        guard let identity else { throw LinkJoinError.invalidIdentity }
        // The snapshot is taken here, on the main actor; the session runs on its own thread.
        let source = AppLinkSource(identity: identity, store: deviceLinks, ownIndex: ids.deviceIndex, deviceName: Self.deviceName,
                                   snapshot: linkSnapshot(), media: mediaPaths())
        // A failed link may still have taken an index ("Dispositivo sem nome"): show it either way.
        defer { refreshLinkedDevices() }
        let linked = try await DeviceLinker.offer(secret: secret, source: source)
        let record = LinkedDeviceRecord(index: linked.deviceIndex, name: linked.name, linkedAt: Date())
        deviceLinks.add(record)
        return record
    }

    /// Receives an identity, its contacts and history from a linked device. Only for a profile
    /// without an identity. Returns the name of the device it came from.
    func joinLink(_ secret: LinkSecret) async throws -> String {
        guard identity == nil else { throw LinkJoinError.hasIdentity }
        let package = try await DeviceLinker.join(secret: secret, deviceName: Self.deviceName) { [weak self] package in
            let link = try Self.prepare(package)
            // LINKED goes out only after everything is stored, so wait for the main actor.
            try DispatchQueue.main.sync {
                try MainActor.assumeIsolated {
                    guard let self else { throw CancellationError() }
                    try self.adoptLink(link)
                }
            }
        }
        return package.fromDevice
    }

    // MARK: Linked device side

    private func linkSnapshot() -> LinkSnapshot {
        let all = messages.values.flatMap { $0 }.sorted { $0.date < $1.date }
        return LinkSnapshot(
            devices: [LinkDevice(index: ids.deviceIndex, name: Self.deviceName)] + linkedDevices.map { LinkDevice(index: $0.index, name: $0.name) },
            contacts: contacts.map {
                LinkContact(name: $0.name, keys: $0.identity.bytes.hex, verified: $0.verified, added: Self.milliseconds($0.addedAt))
            },
            messages: all.map { m in
                let status: String = if !m.outgoing {
                    LinkMessage.received
                } else if m.state == .delivered {
                    LinkMessage.delivered
                } else if m.state == .failed {
                    LinkMessage.failed
                } else {
                    LinkMessage.notConfirmed
                }
                return LinkMessage(
                    contact: m.contact, outgoing: m.outgoing, time: Self.milliseconds(m.date), messageId: m.messageId,
                    status: status, text: m.text ?? "",
                    image: m.imageFile.map { LinkImage(file: $0, width: m.imageWidth ?? 0, height: m.imageHeight ?? 0, bytes: m.imageBytes ?? 0) },
                    voice: m.voiceFile.map { LinkVoice(file: $0, ms: m.voiceMs ?? 0) })
            })
    }

    private func mediaPaths() -> [String: URL] {
        var paths: [String: URL] = [:]
        for message in messages.values.joined() {
            for file in [message.imageFile, message.voiceFile].compactMap({ $0 }) { paths[file] = AppPaths.media.appendingPathComponent(file) }
        }
        return paths
    }

    private static func milliseconds(_ date: Date) -> Int64 { Int64((date.timeIntervalSince1970 * 1000).rounded()) }

    // MARK: New device side

    nonisolated private static let mediaExtensions: Set<String> = ["jpg", "jpeg", "webp", "avif", "c2"]

    /// Writes the media under new random names (never the sender's) and turns the snapshot into
    /// contacts and history. Runs on the link's thread.
    nonisolated private static func prepare(_ package: LinkPackage) throws -> ReceivedLink {
        let keys = package.identity
        guard let identity = try? CarrierIdentity(signingSeed: keys.signingSeed, agreementPrivateKey: keys.agreementPrivateKey) else {
            throw LinkJoinError.invalidIdentity
        }

        var renamed: [String: String] = [:]
        for (file, bytes) in package.media {
            let ext = (file as NSString).pathExtension.lowercased()
            guard mediaExtensions.contains(ext) else { continue }
            let name = UUID().uuidString + "." + (ext == "jpeg" ? "jpg" : ext)
            try bytes.write(to: AppPaths.media.appendingPathComponent(name), options: .atomic)
            renamed[file] = name
        }

        var contacts: [Contact] = []
        for c in package.snapshot.contacts {
            guard c.keys.count == PublicIdentity.keyLength * 4, let bytes = Data(hex: c.keys),
                  let them = try? PublicIdentity(bytes: bytes), them.address != identity.address,
                  !contacts.contains(where: { $0.address == them.address }) else { continue }
            let name = c.name.trimmingCharacters(in: .whitespacesAndNewlines)
            contacts.append(Contact(identity: them, name: name.isEmpty ? them.address.addressText : name, verified: c.verified,
                                    addedAt: Date(timeIntervalSince1970: Double(c.added) / 1000)))
        }
        let known = Set(contacts.map(\.address))

        let messages: [ChatMessage] = package.snapshot.messages.compactMap { m in
            guard known.contains(m.contact) else { return nil }
            var chat = ChatMessage(contact: m.contact, outgoing: m.outgoing, date: Date(timeIntervalSince1970: Double(m.time) / 1000),
                                   messageId: m.messageId)
            if let image = m.image, let file = renamed[image.file] {
                chat.imageFile = file
                chat.imageWidth = image.width
                chat.imageHeight = image.height
                chat.imageBytes = image.bytes
            }
            if let voice = m.voice, let file = renamed[voice.file] {
                chat.voiceFile = file
                chat.voiceMs = voice.ms
            }
            if !m.text.isEmpty || (chat.imageFile == nil && chat.voiceFile == nil) { chat.text = m.text }
            // A photo or voice message whose file did not arrive has nothing left to show.
            if chat.text?.isEmpty == true { return nil }
            if m.outgoing {
                chat.state = switch m.status {
                case LinkMessage.delivered: .delivered
                case LinkMessage.failed: .failed
                default: .notConfirmed
                }
            }
            return chat
        }

        let devices = package.snapshot.devices
            .filter { $0.index != keys.deviceIndex && (0..<MessageIdRange.maxDevices).contains($0.index) }
            .map { LinkedDeviceRecord(index: $0.index, name: $0.name, linkedAt: nil) }

        return ReceivedLink(identity: identity, deviceIndex: keys.deviceIndex, syncKey: keys.syncKey, devices: devices,
                            contacts: contacts, messages: messages)
    }
}

/// What the linked device shares, prepared on the main actor and read by the session's thread.
private final class AppLinkSource: LinkSource, @unchecked Sendable {
    let deviceName: String
    private let identity: CarrierIdentity
    private let store: DeviceLinkStore
    private let ownIndex: Int
    private let snapshot: LinkSnapshot
    private let media: [String: URL]

    init(identity: CarrierIdentity, store: DeviceLinkStore, ownIndex: Int, deviceName: String, snapshot: LinkSnapshot, media: [String: URL]) {
        self.identity = identity
        self.store = store
        self.ownIndex = ownIndex
        self.deviceName = deviceName
        self.snapshot = snapshot
        self.media = media
    }

    func freeDeviceIndex() -> Int? { store.freeIndex(ownIndex: ownIndex) }

    func createIdentity(deviceIndex: Int) throws -> LinkIdentity {
        // The index is taken as soon as the keys leave, even if the link fails afterwards:
        // an index must never be given twice (PROTOCOL.md §7.4).
        store.add(LinkedDeviceRecord(index: deviceIndex, name: "", linkedAt: Date()))
        let keys = identity.exportPrivateKeys()
        return LinkIdentity(signingSeed: Data(keys.prefix(32)), agreementPrivateKey: Data(keys.suffix(32)), syncKey: try store.syncKey(), deviceIndex: deviceIndex)
    }

    func createSnapshot() -> LinkSnapshot { snapshot }

    func readMedia(_ file: String) -> Data? { media[file].flatMap { try? Data(contentsOf: $0) } }
}
