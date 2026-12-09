#if canImport(AppKit)
import AppKit
#else
import UIKit
#endif
import CarrierCore
import CarrierVoice
import CarrierTransport
import Foundation
import UserNotifications

enum ConnectionKind: String, CaseIterable, Identifiable {
    case usb, bluetooth
    var id: String { rawValue }
    var title: String { self == .usb ? "USB" : "Bluetooth" }
}

enum DeviceState: Equatable {
    case disconnected
    case connecting(String)
    case connected
    case failed(String)
}

/// Conversation keys, read by the `Messenger` actor from any thread.
final class KeyRing: @unchecked Sendable {
    private let lock = NSLock()
    private var keys: [UInt32: ConversationKey] = [:]

    func set(_ keys: [UInt32: ConversationKey]) { lock.withLock { self.keys = keys } }
    func key(for address: UInt32) -> ConversationKey? { lock.withLock { keys[address] } }
}

/// The app's state: identity, contacts, history and the connected device. Shared by the macOS and
/// iOS apps; the few platform differences (USB serial, app activation) are behind `#if os(macOS)`.
@MainActor
final class AppModel: NSObject, ObservableObject, UNUserNotificationCenterDelegate {
    static let shared = AppModel()

    // Identity and conversations
    @Published private(set) var identity: CarrierIdentity?
    @Published private(set) var contacts: [Contact] = []
    @Published private(set) var messages: [UInt32: [ChatMessage]] = [:]
    @Published var selected: UInt32?
    @Published private(set) var incoming: [UInt32: IncomingProgress] = [:]
    @Published var unread: Set<UInt32> = [] {
        didSet { updateBadge() }
    }

    // Device
    @Published private(set) var deviceState: DeviceState = .disconnected
    @Published private(set) var deviceInfo: DeviceInfo?
    @Published private(set) var linkName: String?
    @Published private(set) var linkKind: ConnectionKind?
    @Published private(set) var radio = RadioConfig.default
    @Published private(set) var stats: DeviceStats?
    @Published private(set) var neighbors: [Neighbor] = []
    @Published var relayEnabled = true
    #if os(macOS)
    @Published private(set) var serialPorts: [SerialPortInfo] = []
    #endif
    @Published private(set) var bleDevices: [BleDeviceInfo] = []
    @Published private(set) var bleAvailability: String?
    @Published var lastError: String?

    // Linked devices (PROTOCOL.md §7, D-029)
    @Published private(set) var linkedDevices: [LinkedDeviceRecord] = []

    let ids = MessageIdStore()
    lazy var deviceLinks = DeviceLinkStore(persistent: !isDemo)
    private let keyRing = KeyRing()
    private let ble = BleCentral()
    private var messenger: Messenger?
    private var client: HostLinkClient?
    private var pollTask: Task<Void, Never>?
    private var reconnectTask: Task<Void, Never>?
    private var userDisconnected = false
    private var started = false

    private let defaults = UserDefaults.standard
    private static let lastKindKey = "device.lastKind"
    private static let lastTargetKey = "device.lastTarget"

    // MARK: Startup

    /// `--demo`: sample data in memory only, for screenshots and design review. Nothing is saved.
    let isDemo = CommandLine.arguments.contains("--demo")

    func start() {
        guard !started else { return }
        started = true
        if isDemo { return loadDemo() }
        identity = IdentityKeychain.load()
        linkedDevices = deviceLinks.devices
        contacts = JsonStore.load([Contact].self, "contacts.json") ?? []
        let history = JsonStore.load([ChatMessage].self, "chats.json") ?? []
        messages = Dictionary(grouping: history, by: \.contact)
        // Messages that were in flight when the app closed will never get an answer.
        for (contact, list) in messages {
            messages[contact] = list.map { m in
                var m = m
                if m.outgoing, m.state == .sending || m.state == .awaitingAck { m.state = .notConfirmed }
                return m
            }
        }
        selected = Self.defaultSelection(contacts)
        rebuildMessenger()
        ble.onDiscover = { [weak self] device in Task { @MainActor in self?.discovered(device) } }
        ble.onAvailability = { [weak self] why in Task { @MainActor in self?.bleAvailability = why } }
        #if os(macOS)
        refreshSerialPorts()
        #endif
        setUpNotifications()
        reconnectLast()
    }

    // MARK: Identity and contacts

    func createIdentity() {
        let id = CarrierIdentity.generate()
        do {
            try IdentityKeychain.save(id)
            identity = id
            rebuildMessenger()
            Task { await pushAddresses() }
        } catch {
            lastError = "Não foi possível guardar a identidade no Keychain: \(error.localizedDescription)"
        }
    }

    func deleteIdentity() {
        IdentityKeychain.delete()
        deviceLinks.clear()
        linkedDevices = []
        identity = nil
        rebuildMessenger()
    }

    func refreshLinkedDevices() { linkedDevices = deviceLinks.devices }

    /// Adopts the identity, contacts and history received from a linked device (PROTOCOL.md §7.4).
    /// The range, the identity and the sync key are stored before anything is shown.
    func adoptLink(_ link: ReceivedLink) throws {
        guard identity == nil else { throw LinkJoinError.hasIdentity }
        try ids.startRange(deviceIndex: link.deviceIndex)
        try IdentityKeychain.save(link.identity)
        try deviceLinks.replace(syncKey: link.syncKey, devices: link.devices)

        for contact in link.contacts {
            contacts.removeAll { $0.address == contact.address }
            contacts.append(contact)
        }
        for message in link.messages { messages[message.contact, default: []].append(message) }
        for (address, list) in messages { messages[address] = list.sorted { $0.date < $1.date } }
        saveContacts()
        saveHistory()

        identity = link.identity
        rebuildMessenger()
        Task { await pushAddresses() }
        selected = Self.defaultSelection(contacts)
        linkedDevices = deviceLinks.devices
    }

    /// Returns an error message in Portuguese, or `nil` on success.
    func addContact(name: String, code: String) -> String? {
        guard let identity else { return "Crie sua identidade primeiro." }
        guard let them = PublicIdentity(contactCode: code) else { return "Código inválido. Ele começa com carrier:v0: e tem 103 caracteres depois disso." }
        let trimmed = name.trimmingCharacters(in: .whitespaces)
        guard !trimmed.isEmpty else { return "Dê um nome ao contato." }
        if them.address == identity.address { return "Esse é o seu próprio código." }
        if let existing = contacts.first(where: { $0.address == them.address }) {
            return existing.identity == them ? "\(existing.name) já está nos seus contatos." : "O endereço \(them.address.addressText) já é de outro contato. Peça um novo código."
        }
        contacts.append(Contact(identity: them, name: trimmed))
        saveContacts()
        rebuildKeys()
        selected = them.address
        return nil
    }

    func setVerified(_ address: UInt32, _ verified: Bool) {
        guard let i = contacts.firstIndex(where: { $0.address == address }) else { return }
        contacts[i].verified = verified
        saveContacts()
    }

    func removeContact(_ address: UInt32) {
        contacts.removeAll { $0.address == address }
        messages[address] = nil
        if selected == address { selected = Self.defaultSelection(contacts) }
        saveContacts()
        saveHistory()
        rebuildKeys()
    }

    func contact(_ address: UInt32) -> Contact? { contacts.first { $0.address == address } }

    /// The Mac shows a conversation as soon as the window opens; on iPhone `selected` is the
    /// conversation on screen, so nothing is open at launch.
    private static func defaultSelection(_ contacts: [Contact]) -> UInt32? {
        #if os(macOS)
        contacts.first?.address
        #else
        nil
        #endif
    }

    /// Whether the user is looking at the app, so a message in the open conversation is not unread.
    static var appIsActive: Bool {
        #if os(macOS)
        NSApp.isActive
        #else
        UIApplication.shared.applicationState == .active
        #endif
    }

    func safetyNumber(_ contact: Contact) -> [String] {
        guard let identity else { return [] }
        return SafetyNumber.compute(identity.publicIdentity, contact.identity)
    }

    private func rebuildMessenger() {
        rebuildKeys()
        guard let identity else {
            messenger = nil
            return
        }
        let ring = keyRing
        let m = Messenger(me: identity, ids: ids) { ring.key(for: $0) }
        messenger = m
        let client = client
        let radio = radio
        Task {
            await m.setHandlers(
                message: { msg in Task { @MainActor in self.received(msg) } },
                delivery: { status in Task { @MainActor in self.deliveryChanged(status) } },
                progress: { p in Task { @MainActor in self.incoming[p.from] = p } })
            await m.setTransmitter(client)
            await m.setRadio(radio)
        }
    }

    private func rebuildKeys() {
        guard let identity else { return keyRing.set([:]) }
        var keys: [UInt32: ConversationKey] = [:]
        for c in contacts { keys[c.address] = try? ConversationKey.deriveDirect(me: identity, them: c.identity) }
        keyRing.set(keys)
    }

    // MARK: Messages

    func lastMessage(_ address: UInt32) -> ChatMessage? { messages[address]?.last }

    /// The latest received message, for the "Detalhes" panel.
    func lastReceived(_ address: UInt32) -> ChatMessage? { messages[address]?.last { !$0.outgoing } }

    func sendText(_ text: String, to address: UInt32) {
        let text = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty, let messenger else { return }
        Task {
            do {
                let status = try await messenger.send(to: address, content: .text(text))
                append(ChatMessage(contact: address, outgoing: true, date: Date(), messageId: status.messageId, text: text, state: .sending))
                deliveryChanged(status)
            } catch {
                lastError = error.localizedDescription
            }
        }
    }

    func sendPhoto(_ prepared: ImageCodec.Prepared, to address: UInt32) {
        guard let messenger else { return }
        let top = prepared.top
        let file = saveMedia(top)
        Task {
            do {
                let status: OutgoingStatus
                if prepared.layers.count == 1 {
                    status = try await messenger.send(to: address, content: .image(top))
                } else {
                    let layers = try zip(prepared.layers, [0.5, 0.25]).map { StreamLayer(content: try .image($0.0), repair: $0.1) }
                    status = try await messenger.sendStream(to: address, layers: layers)
                }
                append(ChatMessage(contact: address, outgoing: true, date: Date(), messageId: status.messageId, imageFile: file,
                                   imageWidth: top.width, imageHeight: top.height, imageBytes: top.data.count, state: .sending))
                deliveryChanged(status)
            } catch {
                lastError = error.localizedDescription
            }
        }
    }

    /// Records → encodes with the mode for the current spreading factor → sends (PROTOCOL.md §5.5).
    func sendVoice(_ samples: [Int16], to address: UInt32) {
        let mode = VoiceMode.forSpreadingFactor(radio.spreadingFactor)
        let maxFrames = VoiceMode.maxSeconds(spreadingFactor: radio.spreadingFactor) * 1000 / VoiceMode.frameMs
        guard let voice = VoiceCodec.encode(samples, mode: mode, maxFrames: maxFrames) else { return }
        let file = saveVoice(voice)
        if isDemo {
            // No radio in the demo: show the message as delivered so it can be played back.
            append(ChatMessage(contact: address, outgoing: true, date: Date(), messageId: 0, voiceFile: file, voiceMs: voice.durationMs, state: .delivered))
            return
        }
        guard let messenger else { return }
        Task {
            do {
                let status = try await messenger.send(to: address, content: try .voice(voice))
                append(ChatMessage(contact: address, outgoing: true, date: Date(), messageId: status.messageId,
                                   voiceFile: file, voiceMs: voice.durationMs, state: .sending))
                deliveryChanged(status)
            } catch {
                lastError = error.localizedDescription
            }
        }
    }

    /// The voice content of a message, read from its file.
    func voice(of message: ChatMessage) -> VoiceContent? {
        guard let file = message.voiceFile,
              let body = try? Data(contentsOf: AppPaths.media.appendingPathComponent(file)) else { return nil }
        return MessageContent(type: MessageContentType.voice.rawValue, body: body).voice
    }

    private func saveVoice(_ voice: VoiceContent) -> String? {
        guard let content = try? MessageContent.voice(voice) else { return nil }
        let name = UUID().uuidString + ".c2"
        try? content.body.write(to: AppPaths.media.appendingPathComponent(name), options: .atomic)
        return name
    }

    private func received(_ msg: IncomingMessage) {
        guard contact(msg.from) != nil else { return }
        incoming[msg.from] = nil
        var chat = ChatMessage(contact: msg.from, outgoing: false, date: msg.receivedAt, messageId: msg.messageId,
                               hops: msg.hops, rssi: Int(msg.rssi), snr: msg.snr)
        if let text = msg.content.text {
            chat.text = text
        } else if let voice = msg.content.voice {
            chat.voiceFile = saveVoice(voice)
            chat.voiceMs = voice.durationMs
        } else if let image = msg.content.image, ImageCodec.decode(image) != nil {
            chat.imageFile = saveMedia(image)
            chat.imageWidth = image.width
            chat.imageHeight = image.height
            chat.imageBytes = image.data.count
            chat.isPreview = msg.isPreview
            // The HD layer replaces its preview (PROTOCOL.md §5.7).
            if let i = messages[msg.from]?.firstIndex(where: { !$0.outgoing && $0.messageId == msg.messageId && $0.isPreview }) {
                chat.id = messages[msg.from]![i].id
                messages[msg.from]![i] = chat
                saveHistory()
                return
            }
        } else {
            return
        }
        append(chat)
        if selected != msg.from || !Self.appIsActive {
            unread.insert(msg.from)
            notify(chat)
        }
    }

    private func deliveryChanged(_ status: OutgoingStatus) {
        guard let i = messages[status.to]?.firstIndex(where: { $0.outgoing && $0.messageId == status.messageId }) else { return }
        messages[status.to]![i].state = status.state
        messages[status.to]![i].attempt = status.attempt
        messages[status.to]![i].fragmentsSent = status.fragmentsSent
        messages[status.to]![i].fragmentsToSend = status.fragmentsToSend
        messages[status.to]![i].failureReason = status.failureReason
        if status.state != .sending { saveHistory() }
    }

    private func append(_ message: ChatMessage) {
        messages[message.contact, default: []].append(message)
        saveHistory()
    }

    private func saveMedia(_ image: ImageContent) -> String {
        let name = UUID().uuidString + "." + image.mime.fileExtension
        try? image.data.write(to: AppPaths.media.appendingPathComponent(name), options: .atomic)
        return name
    }

    private func saveContacts() {
        if !isDemo { JsonStore.save(contacts, "contacts.json") }
    }

    private func saveHistory() {
        if !isDemo { JsonStore.save(messages.values.flatMap { $0 }.sorted { $0.date < $1.date }, "chats.json") }
    }

    private func loadDemo() {
        identity = CarrierIdentity.generate()
        let names = ["Ana Souza", "Base Lagoa", "Carlos Melo", "Trilha Norte"]
        contacts = names.enumerated().map { i, name in
            Contact(identity: CarrierIdentity.generate().publicIdentity, name: name, verified: i != 3, addedAt: Date().addingTimeInterval(Double(-i) * 3600))
        }
        let ana = contacts[0].address
        let now = Date()
        func at(_ minutes: Double) -> Date { now.addingTimeInterval(-minutes * 60) }
        messages[ana] = [
            ChatMessage(contact: ana, outgoing: false, date: at(9), messageId: 1, text: "Saí da trilha principal, o sinal aqui é bem fraco.", hops: 2, rssi: -108, snr: 2.1),
            ChatMessage(contact: ana, outgoing: true, date: at(6), messageId: 2, text: "Tô vendo você pelo relé R2. Chega no abrigo que horas?", state: .delivered),
            ChatMessage(contact: ana, outgoing: false, date: at(1), messageId: 3, text: "Chego no abrigo às 16h. Manda a foto do mapa?", hops: 2, rssi: -104, snr: 4.5),
            ChatMessage(contact: ana, outgoing: true, date: now, messageId: 4, text: "Mandando agora, são 14 pedaços.", state: .sending, attempt: 1, fragmentsSent: 7, fragmentsToSend: 14),
        ]
        // A short synthetic "voice" (a voiced tone with a syllable rhythm), so the bubble can be reviewed.
        let tone = (0..<(7 * VoiceCodec.sampleRate)).map { i -> Int16 in
            let t = Double(i) / Double(VoiceCodec.sampleRate)
            let syllables = max(0, sin(2 * .pi * 1.6 * t)) * (0.6 + 0.4 * sin(2 * .pi * 0.3 * t))
            var v = 0.0
            for h in 1...6 { v += sin(2 * .pi * 130 * Double(h) * t) / Double(h) }
            return Int16(v * 7000 * syllables)
        }
        if let voice = VoiceCodec.encode(tone, mode: .mode1200) {
            messages[ana]!.insert(ChatMessage(contact: ana, outgoing: false, date: at(3), messageId: 7, voiceFile: saveVoice(voice),
                                              voiceMs: voice.durationMs, hops: 2, rssi: -106, snr: 3.2), at: 2)
        }
        messages[contacts[1].address] = [ChatMessage(contact: contacts[1].address, outgoing: false, date: at(26), messageId: 9, text: "Rádio 2 sem bateria", hops: 0, rssi: -71, snr: 9)]
        messages[contacts[3].address] = [ChatMessage(contact: contacts[3].address, outgoing: true, date: at(60 * 20), messageId: 5, text: "Alguém na escuta?", state: .notConfirmed)]
        unread = [contacts[1].address]
        selected = ana
        linkedDevices = [LinkedDeviceRecord(index: 1, name: "iPhone de Ana", linkedAt: at(60 * 24 * 3))]
        deviceLinks.add(linkedDevices[0])
        deviceState = .connected
        deviceInfo = DeviceInfo(protocolVersion: 0, hardware: .esp32, nodeId: 0xA3F0_19C2, capabilities: [.ble, .relay], maxPacketLength: 255, firmwareVersion: "0.4.0")
        linkKind = .bluetooth
        linkName = "Carrier-ESP32"
        radio.frequencyHz = 915_000_000
        neighbors = [Neighbor(nodeId: 0x77B1_0021, rssi: -91, snr: 6.8, lastSeen: 40), Neighbor(nodeId: 0xC410_9A03, rssi: -117, snr: -6, lastSeen: 300)]
        stats = DeviceStats(uptime: 3600, received: 120, transmitted: 48, relayed: 31, duplicatesDropped: 12, airtimeLastHour: 43)
    }

    // MARK: Device

    var isConnected: Bool { deviceState == .connected }

    #if os(macOS)
    func refreshSerialPorts() { serialPorts = SerialPortCatalog.ports() }
    #endif

    func startBleScan() {
        bleDevices = []
        ble.startScan()
    }

    func stopBleScan() { ble.stopScan() }

    private func discovered(_ device: BleDeviceInfo) {
        if let i = bleDevices.firstIndex(where: { $0.id == device.id }) { bleDevices[i] = device } else { bleDevices.append(device) }
    }

    #if os(macOS)
    func connectSerial(_ port: SerialPortInfo) {
        connect(kind: .usb, target: port.path, label: port.displayName) {
            try SerialPortLink(path: port.path, displayName: port.product ?? port.path)
        }
    }
    #endif

    func connectBle(_ id: UUID, name: String) {
        let ble = ble
        connect(kind: .bluetooth, target: id.uuidString, label: name) { try await ble.connect(id) }
    }

    func disconnect() {
        userDisconnected = true
        reconnectTask?.cancel()
        Task { await client?.close() }
    }

    private func connect(kind: ConnectionKind, target: String, label: String, open: @escaping () async throws -> ByteLink) {
        reconnectTask?.cancel()
        userDisconnected = false
        Task {
            await client?.close()
            deviceState = .connecting(label)
            do {
                let link = try await open()
                let client = HostLinkClient(link: link)
                await client.setHandlers(
                    packet: { p in Task { await self.messenger?.handle(p) } },
                    log: nil,
                    disconnect: { error in Task { @MainActor in self.linkLost(client, error) } })
                let info = try await client.handshake()
                self.client = client
                deviceInfo = info
                linkName = link.name
                linkKind = kind
                radio = (try? await client.getRadio()) ?? radio
                try? await client.setRelay(relayEnabled)
                await messenger?.setTransmitter(client)
                await messenger?.setRadio(radio)
                await pushAddresses()
                deviceState = .connected
                defaults.set(kind.rawValue, forKey: Self.lastKindKey)
                defaults.set(target, forKey: Self.lastTargetKey)
                startPolling()
            } catch {
                deviceState = .failed(error.localizedDescription)
                await client?.close()
            }
        }
    }

    private func pushAddresses() async {
        guard let client, let identity else { return }
        try? await client.setAddresses([identity.address])
    }

    private func linkLost(_ lost: HostLinkClient, _ error: Error?) {
        guard lost === client else { return }
        client = nil
        pollTask?.cancel()
        stats = nil
        neighbors = []
        Task { await messenger?.setTransmitter(nil) }
        deviceState = .disconnected
        if !userDisconnected { scheduleReconnect() }
    }

    private func scheduleReconnect() {
        reconnectTask = Task {
            try? await Task.sleep(nanoseconds: 3_000_000_000)
            if !Task.isCancelled { reconnectLast() }
        }
    }

    /// Tries the last device at startup and after an unexpected disconnection.
    private func reconnectLast() {
        guard let raw = defaults.string(forKey: Self.lastKindKey), let kind = ConnectionKind(rawValue: raw),
              let target = defaults.string(forKey: Self.lastTargetKey) else { return }
        switch kind {
        case .usb:
            #if os(macOS)
            refreshSerialPorts()
            if let port = serialPorts.first(where: { $0.path == target }) { connectSerial(port) } else { scheduleReconnect() }
            #endif
        case .bluetooth:
            if let id = UUID(uuidString: target) { connectBle(id, name: "Carrier BLE") }
        }
    }

    private func startPolling() {
        pollTask?.cancel()
        pollTask = Task {
            while !Task.isCancelled, let client {
                stats = try? await client.getStats()
                neighbors = (try? await client.getNeighbors()) ?? neighbors
                try? await Task.sleep(nanoseconds: 10_000_000_000)
            }
        }
    }

    func applyRadio(_ config: RadioConfig) {
        Task {
            do {
                try await client?.setRadio(config)
                radio = config
                await messenger?.setRadio(config)
            } catch {
                lastError = error.localizedDescription
            }
        }
    }

    func setRelay(_ on: Bool) {
        relayEnabled = on
        Task { try? await client?.setRelay(on) }
    }

    /// Airtime used in the last hour, as a share of the 10 % limit (PROTOCOL.md §4.3).
    var airtimeShare: Double { min(1, (stats?.airtimeLastHour ?? 0) / 360) }

    // MARK: Notifications

    private var notificationsAvailable: Bool { Bundle.main.bundleIdentifier != nil }

    private func setUpNotifications() {
        guard notificationsAvailable else { return }
        let center = UNUserNotificationCenter.current()
        center.delegate = self
        let reply = UNTextInputNotificationAction(identifier: "reply", title: "Responder", options: [], textInputButtonTitle: "Enviar", textInputPlaceholder: "Mensagem")
        center.setNotificationCategories([UNNotificationCategory(identifier: "message", actions: [reply], intentIdentifiers: [])])
        center.requestAuthorization(options: [.alert, .sound, .badge]) { _, _ in }
    }

    /// The app icon badge on iPhone counts conversations with unread messages.
    private func updateBadge() {
        #if os(iOS)
        guard notificationsAvailable, !isDemo else { return }
        UNUserNotificationCenter.current().setBadgeCount(unread.count)
        #endif
    }

    private func notify(_ message: ChatMessage) {
        guard notificationsAvailable, let contact = contact(message.contact) else { return }
        let content = UNMutableNotificationContent()
        content.title = contact.name
        content.body = message.summary
        content.subtitle = message.hops.map { $0 == 0 ? "direto" : "via \($0) saltos" } ?? ""
        content.categoryIdentifier = "message"
        content.userInfo = ["contact": Int(message.contact)]
        content.sound = .default
        UNUserNotificationCenter.current().add(UNNotificationRequest(identifier: message.id.uuidString, content: content, trigger: nil))
    }

    nonisolated func userNotificationCenter(_ center: UNUserNotificationCenter, didReceive response: UNNotificationResponse) async {
        guard let raw = response.notification.request.content.userInfo["contact"] as? Int else { return }
        let address = UInt32(raw)
        let reply = (response as? UNTextInputNotificationResponse)?.userText
        await MainActor.run {
            if let reply {
                sendText(reply, to: address)
            } else {
                selected = address
                #if os(macOS)
                NSApp.activate(ignoringOtherApps: true)
                #endif
            }
        }
    }

    nonisolated func userNotificationCenter(_ center: UNUserNotificationCenter, willPresent notification: UNNotification) async -> UNNotificationPresentationOptions {
        [.banner, .sound]
    }
}
