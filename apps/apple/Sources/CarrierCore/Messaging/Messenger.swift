import Foundation

/// Hands out `msg_id` values. Implementations persist the counter before returning (PROTOCOL.md §5.4).
public protocol MessageIdSource: Sendable {
    func allocate() -> UInt32
}

public enum DeliveryState: String, Sendable, Codable {
    case sending, awaitingAck, delivered
    /// Transmitted, but no ACK arrived after every attempt.
    case notConfirmed
    /// Could not be transmitted at all (no device, radio refused it).
    case failed
}

/// Progress of a message being sent, reported on every change.
public struct OutgoingStatus: Sendable {
    public var to: UInt32
    public var messageId: UInt32
    public var fragmentCount: Int
    public var isStream: Bool
    public var state: DeliveryState = .sending
    public var attempt = 0
    public var fragmentsSent = 0
    public var fragmentsToSend = 0
    /// Why it failed, in Portuguese for the UI.
    public var failureReason: String?
}

/// A decrypted, reassembled message from a contact.
public struct IncomingMessage: Sendable {
    public var from: UInt32
    public var messageId: UInt32
    public var content: MessageContent
    public var hops: Int
    public var rssi: Int16
    public var snr: Double
    public var receivedAt: Date
    public var layer = 0
    public var layerCount = 1
    /// A lower STREAM layer (a preview); a later message with the same id replaces it.
    public var isPreview: Bool { layer < layerCount - 1 }
}

/// A fragmented message or stream that is still arriving.
public struct IncomingProgress: Sendable {
    public var from: UInt32
    public var messageId: UInt32
    public var received: Int
    public var count: Int
}

/// One STREAM layer: its §5.5 content and the share of repair symbols to add.
public struct StreamLayer: Sendable {
    public var content: MessageContent
    public var repair: Double
    public init(content: MessageContent, repair: Double) {
        self.content = content
        self.repair = repair
    }
}

/// End-to-end messaging over the radio (PROTOCOL.md §5): encrypts and fragments outgoing
/// messages, waits for ACKs and resends missing fragments; decrypts, reassembles and
/// acknowledges incoming ones. A port of the Windows `Messenger`.
public actor Messenger {
    public static let maxAttempts = 4
    /// Packets per STREAM burst (§5.7, D-022). The radio is half-duplex: between bursts the sender
    /// stops for `listenWindow` so the other side can talk (a reply, an ACK).
    public static let streamBurstSize = 16
    /// Upper bound of the random delay a relay waits before repeating a packet (§4.3).
    private static let relayDelay: TimeInterval = 0.5
    private static let retention: TimeInterval = 600

    private let me: CarrierIdentity
    private let ids: MessageIdSource
    private let keyFor: @Sendable (UInt32) -> ConversationKey?

    public private(set) var transmitter: RadioTransmitter?
    public private(set) var radio = RadioConfig.default
    public var ttl: UInt8 = RadioHeader.defaultTtl

    private var onMessage: (@Sendable (IncomingMessage) -> Void)?
    private var onDelivery: (@Sendable (OutgoingStatus) -> Void)?
    private var onProgress: (@Sendable (IncomingProgress) -> Void)?

    private var awaitingAcks: [UInt32: (to: UInt32, waiter: OneShot<AckPayload>)] = [:]
    private var reassembly: [Key: Entry] = [:]
    private var streams: [Key: IncomingStream] = [:]
    private var channelBusyUntil = Date.distantPast
    private var lastHeardAt = Date.distantPast
    private var radioBusy = false
    private var radioQueue: [CheckedContinuation<Void, Never>] = []

    private struct Key: Hashable { var source: UInt32; var id: UInt32 }

    public init(me: CarrierIdentity, ids: MessageIdSource, keyFor: @escaping @Sendable (UInt32) -> ConversationKey?) {
        self.me = me
        self.ids = ids
        self.keyFor = keyFor
    }

    public func setHandlers(message: (@Sendable (IncomingMessage) -> Void)?, delivery: (@Sendable (OutgoingStatus) -> Void)?, progress: (@Sendable (IncomingProgress) -> Void)?) {
        onMessage = message
        onDelivery = delivery
        onProgress = progress
    }

    public func setTransmitter(_ transmitter: RadioTransmitter?) { self.transmitter = transmitter }
    public func setRadio(_ radio: RadioConfig) { self.radio = radio }

    private var maxAirtime: TimeInterval { LoRaAirtime.estimate(radio, payloadLength: PacketBudget.maxPacketLength) }
    private var timings: (ack: TimeInterval, gap: TimeInterval, repeatAck: TimeInterval)?

    /// Overrides the timeouts derived from the radio settings (tests).
    public func setTimings(ack: TimeInterval, gap: TimeInterval, repeatAck: TimeInterval) { timings = (ack, gap, repeatAck) }

    private var channelTimings: (packetAirtime: TimeInterval, listenWindow: TimeInterval)?

    /// Overrides the packet airtime and listen window derived from the radio settings (tests).
    public func setChannelTimings(packetAirtime: TimeInterval, listenWindow: TimeInterval) { channelTimings = (packetAirtime, listenWindow) }

    /// Airtime of a full 255-byte packet.
    public var packetAirtime: TimeInterval { channelTimings?.packetAirtime ?? maxAirtime }
    /// Pause after each STREAM burst: long enough for the other side to send one packet and for us
    /// to acknowledge it (§5.7).
    public var listenWindow: TimeInterval { channelTimings?.listenWindow ?? packetAirtime * 2 + 1 }
    /// Longest a transmission waits for a burst it is hearing to end before going anyway.
    private var maxDeferral: TimeInterval { packetAirtime * Double(Self.streamBurstSize) + listenWindow }

    /// How long to wait for an ACK after the last fragment went on air.
    public var ackTimeout: TimeInterval { timings?.ack ?? (maxAirtime + Self.relayDelay) * Double(ttl + 1) * 2 + 2 }
    /// Silence after which a receiver reports what it is still missing.
    public var fragmentGap: TimeInterval { timings?.gap ?? maxAirtime * 2 + 2 }
    /// Minimum spacing between repeated ACKs for a message that is already complete (§5.6).
    public var repeatAckInterval: TimeInterval { timings?.repeatAck ?? maxAirtime + 1 }

    // MARK: Sending

    public func send(to: UInt32, content: MessageContent) throws -> OutgoingStatus {
        guard let key = keyFor(to) else { throw HostPayloadError(description: "No conversation key for \(to.addressText).") }
        let plaintext = content.encode()
        let count = PacketBudget.packetsFor(plaintext.count)
        guard count <= PacketBudget.maxFragments else { throw HostPayloadError(description: "The message needs \(count) packets; the limit is 255.") }
        // The source persists the counter before returning it, so a crash never reuses a nonce.
        let messageId = ids.allocate()
        let packets = try buildDataPackets(to: to, messageId: messageId, plaintext: plaintext, count: count, key: key)
        let status = OutgoingStatus(to: to, messageId: messageId, fragmentCount: count, isStream: false)
        Task { await deliver(status, packets) }
        return status
    }

    /// Sends a photo as a layered STREAM (§5.7).
    public func sendStream(to: UInt32, layers: [StreamLayer]) throws -> OutgoingStatus {
        guard (1...StreamSymbol.maxLayers).contains(layers.count) else { throw HostPayloadError(description: "A stream has 1 to 16 layers.") }
        guard let key = keyFor(to) else { throw HostPayloadError(description: "No conversation key for \(to.addressText).") }
        let prepared = try layers.map { layer -> OutgoingLayer in
            let data = layer.content.encode()
            guard data.count <= CauchyCode.maxLayerLength else { throw HostPayloadError(description: "Layer too large.") }
            let source = CauchyCode.sourceSymbols(data)
            let repair = min(max(Int((Double(source.count) * layer.repair).rounded(.up)), 0), CauchyCode.maxSymbols - source.count)
            return OutgoingLayer(length: data.count, source: source, initialCount: source.count + repair)
        }
        let streamId = ids.allocate()
        let status = OutgoingStatus(to: to, messageId: streamId, fragmentCount: prepared.reduce(0) { $0 + $1.initialCount }, isStream: true)
        Task { await deliverStream(status, prepared, key) }
        return status
    }

    private func buildDataPackets(to: UInt32, messageId: UInt32, plaintext: Data, count: Int, key: ConversationKey) throws -> [Data] {
        if count == 1 {
            let header = RadioHeader(.data, flags: [.ackRequested, .encrypted], source: me.address, destination: to, messageId: messageId, ttl: ttl)
            return [try PacketCipher.seal(header, plaintext: plaintext, key: key)]
        }
        return try (0..<count).map { i in
            let offset = i * PacketBudget.fragmentPayload
            let length = min(PacketBudget.fragmentPayload, plaintext.count - offset)
            let header = RadioHeader(.data, flags: [.ackRequested, .fragment, .encrypted], source: me.address, destination: to,
                                     messageId: messageId, fragmentIndex: UInt8(i), fragmentCount: UInt8(count), ttl: ttl)
            return try PacketCipher.seal(header, plaintext: plaintext.sub(offset, length), key: key)
        }
    }

    private func deliver(_ initial: OutgoingStatus, _ packets: [Data]) async {
        var status = initial
        var acknowledged = [Bool](repeating: false, count: packets.count)
        defer { awaitingAcks[status.messageId] = nil }
        do {
            for attempt in 1...Self.maxAttempts {
                guard let transmitter else { return update(&status, .failed, "Nenhum dispositivo conectado.") }
                // Register before transmitting so a fast ACK is not missed.
                let waiter = OneShot<AckPayload>()
                awaitingAcks[status.messageId] = (status.to, waiter)
                status.attempt = attempt
                status.fragmentsSent = 0
                status.fragmentsToSend = acknowledged.filter { !$0 }.count
                update(&status, .sending)
                for i in packets.indices where !acknowledged[i] {
                    let result = try await transmitSerialized(transmitter, packets[i])
                    guard result.status == .ok else { return update(&status, .failed, Self.describe(result.status)) }
                    status.fragmentsSent += 1
                    if status.fragmentsSent < status.fragmentsToSend { update(&status, .sending) }
                }
                update(&status, .awaitingAck)
                guard let ack = try? await waiter.wait(timeout: ackTimeout, onTimeout: { HostLinkError.timeout(0) }) else { continue }
                if ack.isComplete { return update(&status, .delivered) }
                for i in acknowledged.indices { acknowledged[i] = acknowledged[i] || ack.hasFragment(i) }
            }
            update(&status, .notConfirmed)
        } catch {
            update(&status, .failed, "A conexão com o dispositivo caiu durante o envio.")
        }
    }

    private func deliverStream(_ initial: OutgoingStatus, _ layers: [OutgoingLayer], _ key: ConversationKey) async {
        var status = initial
        var layers = layers
        var symbols: [(layer: Int, esi: Int)] = []
        for l in layers.indices {
            symbols += (0..<layers[l].initialCount).map { (l, $0) }
            layers[l].nextEsi = layers[l].initialCount
        }
        var silent = 0
        var first = true
        defer { awaitingAcks[status.messageId] = nil }
        do {
            for round in 1...32 {
                guard let transmitter else { return update(&status, .failed, "Nenhum dispositivo conectado.") }
                var waiter = OneShot<AckPayload>()
                awaitingAcks[status.messageId] = (status.to, waiter)
                status.attempt = round
                status.fragmentsSent = 0
                status.fragmentsToSend = symbols.count
                update(&status, .sending)
                for start in stride(from: 0, to: symbols.count, by: Self.streamBurstSize) {
                    let burst = Array(symbols[start..<min(start + Self.streamBurstSize, symbols.count)])
                    if start > 0 {
                        // Let the other side talk between bursts (§5.7).
                        await listen()
                        if case let .success(early)? = waiter.current {
                            if early.isComplete { return update(&status, .delivered) }
                            // A request made before this round ended is stale: wait for a fresh one.
                            waiter = OneShot<AckPayload>()
                            awaitingAcks[status.messageId] = (status.to, waiter)
                        }
                    }
                    // The first burst carries the stream id; every later burst gets a fresh msg_id (§5.7).
                    let burstId = first ? status.messageId : ids.allocate()
                    first = false
                    for (i, s) in burst.enumerated() {
                        let l = layers[s.layer]
                        let symbol = StreamSymbol(streamId: status.messageId, layer: s.layer, layerCount: layers.count, esi: s.esi,
                                                  layerLength: l.length, symbol: Data(CauchyCode.symbol(l.source, esi: s.esi)))
                        let header = RadioHeader(.stream, flags: [.fragment, .encrypted], source: me.address, destination: status.to,
                                                 messageId: burstId, fragmentIndex: UInt8(i), fragmentCount: UInt8(burst.count), ttl: ttl)
                        let result = try await transmitSerialized(transmitter, try PacketCipher.seal(header, plaintext: symbol.encode(), key: key))
                        guard result.status == .ok else { return update(&status, .failed, Self.describe(result.status)) }
                        status.fragmentsSent += 1
                        if status.fragmentsSent < status.fragmentsToSend { update(&status, .sending) }
                    }
                }
                update(&status, .awaitingAck)
                let ack = try? await waiter.wait(timeout: ackTimeout, onTimeout: { HostLinkError.timeout(0) })
                if ack?.isComplete == true { return update(&status, .delivered) }
                symbols = []
                if let ack, ack.status == AckPayload.statusStreamNeed {
                    silent = 0
                    for l in layers.indices where l < ack.need.count {
                        let need = min(Int(ack.need.byte(l)), layers[l].source.count)
                        if need > 0 { symbols += layers[l].fresh(need + 2).map { (l, $0) } }
                    }
                } else {
                    silent += 1
                    if silent >= Self.maxAttempts { break }
                }
                if symbols.isEmpty {
                    // No answer: a couple of repair symbols of the top layer prompt one (§5.7).
                    let top = layers.count - 1
                    symbols = layers[top].fresh(2).map { (top, $0) }
                }
            }
            update(&status, .notConfirmed)
        } catch {
            update(&status, .failed, "A conexão com o dispositivo caiu durante o envio.")
        }
    }

    // MARK: Receiving

    /// Processes a packet the device delivered (RX event).
    public func handle(_ packet: ReceivedPacket) {
        guard let header = RadioHeader.parse(packet.packet) else { return }
        noteChannelActivity(header)
        guard header.version == 0, header.destination == me.address,
              header.flags.contains(.encrypted), let key = keyFor(header.source),
              let (_, plaintext) = PacketCipher.open(packet.packet, key: key) else { return }
        switch header.packetType {
        case .data: onData(header, plaintext, packet)
        case .ack: onAck(header, plaintext)
        case .stream: onStream(header, plaintext, packet)
        default: break
        }
    }

    private func onData(_ header: RadioHeader, _ plaintext: Data, _ packet: ReceivedPacket) {
        let now = Date()
        reassembly = reassembly.filter { now.timeIntervalSince($0.value.lastSeen) <= Self.retention }
        let key = Key(source: header.source, id: header.messageId)
        let entry = reassembly[key] ?? Entry(count: Int(header.fragmentCount))
        reassembly[key] = entry
        entry.lastSeen = now
        let ackRequested = header.flags.contains(.ackRequested)

        if entry.isComplete {
            // Our earlier ACK was probably lost; confirm again, at most once per interval.
            if ackRequested, entry.lastAckAt.map({ now.timeIntervalSince($0) >= repeatAckInterval }) ?? true {
                entry.lastAckAt = now
                Task { await sendAck(to: header.source, .complete(header.messageId)) }
            }
            return
        }
        let index = Int(header.fragmentIndex)
        guard Int(header.fragmentCount) == entry.count, index < entry.count else { return }
        let isNew = entry.store(index, plaintext)
        if entry.isComplete {
            if let content = MessageContent.decode(entry.content) {
                onMessage?(IncomingMessage(from: header.source, messageId: header.messageId, content: content, hops: Int(header.hops),
                                           rssi: packet.rssi, snr: packet.snr, receivedAt: packet.receivedAt))
            }
            if ackRequested {
                entry.lastAckAt = now
                Task { await sendAck(to: header.source, .complete(header.messageId)) }
            }
            return
        }
        if isNew { onProgress?(IncomingProgress(from: header.source, messageId: header.messageId, received: entry.received, count: entry.count)) }
        if ackRequested {
            let version = entry.version
            let gap = fragmentGap
            Task {
                try? await Task.sleep(nanoseconds: UInt64(gap * 1_000_000_000))
                await reportMissing(header.source, header.messageId, entry, version)
            }
        }
    }

    private func reportMissing(_ source: UInt32, _ messageId: UInt32, _ entry: Entry, _ version: Int) async {
        guard !entry.isComplete, entry.version == version else { return }
        await sendAck(to: source, .partial(messageId, bitmap: AckPayload.bitmap(entry.receivedMap)))
    }

    private func onAck(_ header: RadioHeader, _ plaintext: Data) {
        guard let ack = AckPayload.decode(plaintext), let waiting = awaitingAcks[ack.ackedMessageId], waiting.to == header.source else { return }
        waiting.waiter.resolve(.success(ack))
    }

    private func onStream(_ header: RadioHeader, _ plaintext: Data, _ packet: ReceivedPacket) {
        guard let symbol = StreamSymbol.decode(plaintext) else { return }
        let now = Date()
        streams = streams.filter { now.timeIntervalSince($0.value.lastSeen) <= Self.retention }
        let key = Key(source: header.source, id: symbol.streamId)
        let stream = streams[key] ?? IncomingStream(source: header.source, streamId: symbol.streamId, layerCount: symbol.layerCount)
        streams[key] = stream
        stream.lastSeen = now
        guard stream.layerCount == symbol.layerCount else { return }
        stream.activity += 1
        let activity = stream.activity
        let lastOfBurst = header.fragmentIndex == header.fragmentCount &- 1

        if stream.done {
            confirmWhenQuiet(stream, activity, lastOfBurst)
            return
        }
        let decoder = stream.decoders[symbol.layer] ?? CauchyDecoder(layerLength: symbol.layerLength)
        stream.decoders[symbol.layer] = decoder
        guard decoder.layerLength == symbol.layerLength else { return }
        let added = decoder.add(esi: symbol.esi, symbol: symbol.symbol)
        if added { stream.version += 1 }
        if decoder.canDecode, symbol.layer > stream.shown {
            stream.shown = symbol.layer
            if let content = MessageContent.decode(decoder.decode()) {
                onMessage?(IncomingMessage(from: header.source, messageId: symbol.streamId, content: content, hops: Int(header.hops), rssi: packet.rssi,
                                           snr: packet.snr, receivedAt: packet.receivedAt, layer: symbol.layer, layerCount: symbol.layerCount))
            }
        }
        if stream.shown == stream.layerCount - 1 {
            stream.done = true
            confirmWhenQuiet(stream, activity, lastOfBurst)
        } else if added {
            let decoders = stream.decoders.compactMap { $0 }
            onProgress?(IncomingProgress(from: header.source, messageId: symbol.streamId,
                                         received: decoders.reduce(0) { $0 + min($1.count, $1.k) }, count: decoders.reduce(0) { $0 + $1.k }))
            let version = stream.version
            let gap = fragmentGap
            Task {
                try? await Task.sleep(nanoseconds: UInt64(gap * 1_000_000_000))
                await requestSymbols(stream, version)
            }
        }
    }

    /// The sender cannot hear while it transmits: confirm after the burst's last packet or once the channel is quiet.
    private func confirmWhenQuiet(_ stream: IncomingStream, _ activity: Int, _ lastOfBurst: Bool) {
        let delay = lastOfBurst ? 0 : fragmentGap
        Task {
            if delay > 0 { try? await Task.sleep(nanoseconds: UInt64(delay * 1_000_000_000)) }
            await confirmStream(stream, activity, waited: delay > 0)
        }
    }

    private func confirmStream(_ stream: IncomingStream, _ activity: Int, waited: Bool) async {
        let now = Date()
        if waited && stream.activity != activity { return }
        if let last = stream.lastAckAt, now.timeIntervalSince(last) < repeatAckInterval { return }
        stream.lastAckAt = now
        await sendAck(to: stream.source, .complete(stream.streamId))
    }

    private func requestSymbols(_ stream: IncomingStream, _ version: Int) async {
        guard !stream.done, stream.version == version else { return }
        // Layers below the one shown are no longer needed; one never seen needs everything.
        let need = (0..<stream.layerCount).map { layer -> UInt8 in
            if layer <= stream.shown { return 0 }
            if let d = stream.decoders[layer] { return UInt8(min(255, d.needed)) }
            return 255
        }
        await sendAck(to: stream.source, .streamNeed(stream.streamId, need: Data(need)))
    }

    private func sendAck(to: UInt32, _ ack: AckPayload) async {
        guard let transmitter, let key = keyFor(to) else { return }
        let header = RadioHeader(.ack, flags: .encrypted, source: me.address, destination: to, messageId: ids.allocate(), ttl: ttl)
        guard let packet = try? PacketCipher.seal(header, plaintext: ack.encode(), key: key) else { return }
        _ = try? await transmitSerialized(transmitter, packet) // the sender will time out and retry
    }

    // MARK: Sharing the channel (§5.7, D-022)

    /// Remembers when the channel was last heard and, for a fragment, when its burst should end.
    /// The sender of a burst cannot hear while it transmits, so anything sent before the burst's
    /// last packet is lost.
    private func noteChannelActivity(_ header: RadioHeader) {
        let now = Date()
        lastHeardAt = now
        if header.flags.contains(.fragment), header.fragmentCount > 0 {
            let remaining = Int(header.fragmentCount) - 1 - Int(header.fragmentIndex)
            channelBusyUntil = remaining > 0 ? now.addingTimeInterval(packetAirtime * Double(remaining) + Self.relayDelay) : now
        }
    }

    /// Waits until a burst we are hearing has ended, or at most `maxDeferral`.
    private func waitForClearChannel() async {
        let deadline = Date().addingTimeInterval(maxDeferral)
        while true {
            let now = Date()
            let wait = min(channelBusyUntil, deadline).timeIntervalSince(now)
            if wait <= 0 { return }
            try? await Task.sleep(nanoseconds: UInt64(wait * 1_000_000_000))
        }
    }

    /// The pause between two STREAM bursts: `listenWindow`, extended while the other side is still
    /// talking, up to twice the window.
    private func listen() async {
        let window = listenWindow
        let limit = Date().addingTimeInterval(window * 2)
        try? await Task.sleep(nanoseconds: UInt64(window * 1_000_000_000))
        let quiet = packetAirtime / 2 + 0.3
        while true {
            let now = Date()
            if now.timeIntervalSince(lastHeardAt) >= quiet || now >= limit { return }
            try? await Task.sleep(nanoseconds: UInt64(quiet * 1_000_000_000))
        }
    }

    // MARK: Helpers

    /// One packet at a time on the radio, never over a burst we are hearing.
    private func transmitSerialized(_ transmitter: RadioTransmitter, _ packet: Data) async throws -> TxResult {
        await waitForClearChannel()
        if radioBusy {
            await withCheckedContinuation { radioQueue.append($0) }
        } else {
            radioBusy = true
        }
        defer {
            if radioQueue.isEmpty { radioBusy = false } else { radioQueue.removeFirst().resume() }
        }
        return try await transmitter.transmit(packet)
    }

    private func update(_ status: inout OutgoingStatus, _ state: DeliveryState, _ reason: String? = nil) {
        status.state = state
        status.failureReason = reason
        onDelivery?(status)
    }

    private static func describe(_ status: HostStatus) -> String {
        switch status {
        case .airtimeLimit: "O limite de tempo de ar do dispositivo foi atingido. Tente mais tarde."
        case .queueFull: "A fila de transmissão do dispositivo está cheia."
        case .radioFailure: "O rádio do dispositivo falhou ao transmitir."
        default: "O dispositivo recusou a transmissão (\(status))."
        }
    }

    private struct OutgoingLayer {
        var length: Int
        var source: [[UInt8]]
        var initialCount: Int
        var nextEsi = 0

        /// Symbol ids not sent yet; once all 256 were used they start again from 0 (§5.7).
        mutating func fresh(_ count: Int) -> [Int] {
            (0..<count).map { _ in
                defer { nextEsi = (nextEsi + 1) % CauchyCode.maxSymbols }
                return nextEsi
            }
        }
    }

    private final class Entry {
        let count: Int
        private var parts: [Data?]
        private(set) var received = 0
        private(set) var version = 0
        private(set) var content = Data()
        var lastSeen = Date()
        var lastAckAt: Date?

        init(count: Int) {
            self.count = count
            parts = Array(repeating: nil, count: count)
        }

        var isComplete: Bool { received == count }
        var receivedMap: [Bool] { parts.map { $0 != nil } }

        func store(_ index: Int, _ plaintext: Data) -> Bool {
            guard parts[index] == nil else { return false }
            parts[index] = plaintext
            received += 1
            version += 1
            if received == count {
                content = parts.reduce(into: Data()) { $0.append($1!) }
                parts = Array(repeating: Data(), count: count)
            }
            return true
        }
    }

    private final class IncomingStream {
        let source: UInt32
        let streamId: UInt32
        let layerCount: Int
        var decoders: [CauchyDecoder?]
        /// Highest layer delivered to the app, or −1.
        var shown = -1
        var done = false
        var version = 0
        /// Packets seen so far, duplicates included; tells when the channel went quiet.
        var activity = 0
        var lastSeen = Date()
        var lastAckAt: Date?

        init(source: UInt32, streamId: UInt32, layerCount: Int) {
            self.source = source
            self.streamId = streamId
            self.layerCount = layerCount
            decoders = Array(repeating: nil, count: layerCount)
        }
    }
}
