import Foundation
import XCTest
@testable import CarrierCore

/// Two messengers joined by a simulated radio that can drop packets.
final class MessengerTests: XCTestCase {
    final class Counter: MessageIdSource, @unchecked Sendable {
        private let lock = NSLock()
        private var next: UInt32 = 1
        func allocate() -> UInt32 {
            lock.lock(); defer { lock.unlock() }
            defer { next += 1 }
            return next
        }
    }

    /// The shared radio channel. With an `airtime`, it is half-duplex: a packet arrives after its
    /// airtime, and is lost if any other transmission overlapped it (the receiver's own, since it
    /// cannot listen while it talks, or a collision).
    final class Channel: @unchecked Sendable {
        let lock = NSLock()
        var airtime: TimeInterval = 0
        var transmissions: [(sender: ObjectIdentifier, start: Date, end: Date)] = []
        var packets: [Data] = []
    }

    final class Air: RadioTransmitter, @unchecked Sendable {
        let lock = NSLock()
        var peer: Messenger?
        var drop: (Int) -> Bool = { _ in false }
        var sent = 0
        var channel = Channel()
        func transmit(_ packet: Data) async throws -> TxResult {
            let (target, lost): (Messenger?, Bool) = lock.withLock { let n = sent; sent += 1; return (peer, drop(n)) }
            let me = ObjectIdentifier(self)
            let start = Date()
            let airtime = channel.lock.withLock {
                channel.packets.append(packet)
                channel.transmissions.append((me, start, start.addingTimeInterval(channel.airtime)))
                return channel.airtime
            }
            var collided = false
            if airtime > 0 {
                try? await Task.sleep(nanoseconds: UInt64(airtime * 1_000_000_000))
                let end = Date()
                collided = channel.lock.withLock { channel.transmissions.contains { $0.sender != me && $0.start < end && $0.end > start } }
            }
            if !lost, !collided, let target {
                Task { await target.handle(ReceivedPacket(receivedAt: Date(), rssi: -90, snr: 5, packet: packet)) }
            }
            return TxResult(status: .ok, airtime: airtime)
        }
    }

    final class Inbox: @unchecked Sendable {
        let lock = NSLock()
        var messages: [IncomingMessage] = []
        var states: [DeliveryState] = []
        func add(_ m: IncomingMessage) { lock.lock(); messages.append(m); lock.unlock() }
        func add(_ s: DeliveryState) { lock.lock(); states.append(s); lock.unlock() }
    }

    private func pair() async throws -> (Messenger, UInt32, Air, Air, Inbox, Inbox) {
        let alice = CarrierIdentity.generate(), bob = CarrierIdentity.generate()
        let ab = try ConversationKey.deriveDirect(me: alice, them: bob.publicIdentity)
        let ba = try ConversationKey.deriveDirect(me: bob, them: alice.publicIdentity)
        let mA = Messenger(me: alice, ids: Counter()) { $0 == bob.address ? ab : nil }
        let mB = Messenger(me: bob, ids: Counter()) { $0 == alice.address ? ba : nil }
        let airA = Air(), airB = Air()
        airA.peer = mB; airB.peer = mA
        airB.channel = airA.channel
        let inA = Inbox(), inB = Inbox()
        for (m, air, inbox) in [(mA, airA, inA), (mB, airB, inB)] {
            await m.setTransmitter(air)
            await m.setTimings(ack: 0.5, gap: 0.1, repeatAck: 0.05)
            await m.setChannelTimings(packetAirtime: 0.01, listenWindow: 0.03)
            await m.setHandlers(message: { inbox.add($0) }, delivery: { inbox.add($0.state) }, progress: nil)
        }
        lastPair = (mA, mB, alice.address)
        return (mA, bob.address, airA, airB, inA, inB)
    }

    private var lastPair: (alice: Messenger, bob: Messenger, aliceAddress: UInt32)?

    private func streamLayers() throws -> [StreamLayer] {
        let preview = try MessageContent.image(ImageContent(mime: .avif, width: 32, height: 20, data: Data((0..<900).map { UInt8($0 & 0xFF) })))
        let hd = try MessageContent.image(ImageContent(mime: .avif, width: 640, height: 400, data: Data((0..<5000).map { UInt8(($0 * 7) & 0xFF) })))
        return [StreamLayer(content: preview, repair: 0.5), StreamLayer(content: hd, repair: 0.25)]
    }

    private func waitFor(_ condition: @escaping () -> Bool) async {
        for _ in 0..<100 where !condition() { try? await Task.sleep(nanoseconds: 50_000_000) }
    }

    func testTextIsDeliveredAndAcknowledged() async throws {
        let (mA, bobAddress, _, _, inA, inB) = try await pair()
        _ = try await mA.send(to: bobAddress, content: .text("Olá, Bob!"))
        await waitFor { inA.states.last == .delivered }
        XCTAssertEqual(inB.messages.first?.content.text, "Olá, Bob!")
        XCTAssertEqual(inA.states.last, .delivered)
    }

    func testLostFragmentsAreResent() async throws {
        let (mA, bobAddress, airA, _, inA, inB) = try await pair()
        airA.drop = { $0 == 1 || $0 == 3 } // two of the first attempt's fragments
        let text = String(repeating: "Mensagem longa pelo rádio. ", count: 40)
        _ = try await mA.send(to: bobAddress, content: .text(text))
        await waitFor { inA.states.last == .delivered }
        XCTAssertEqual(inB.messages.count, 1)
        XCTAssertEqual(inB.messages.first?.content.text, text)
        XCTAssertEqual(inA.states.last, .delivered)
    }

    func testStreamSurvivesLoss() async throws {
        let (mA, bobAddress, airA, _, inA, inB) = try await pair()
        airA.drop = { $0 % 4 == 1 }
        let preview = try MessageContent.image(ImageContent(mime: .avif, width: 32, height: 20, data: Data((0..<900).map { UInt8($0 & 0xFF) })))
        let hd = try MessageContent.image(ImageContent(mime: .avif, width: 640, height: 400, data: Data((0..<5000).map { UInt8(($0 * 7) & 0xFF) })))
        _ = try await mA.sendStream(to: bobAddress, layers: [StreamLayer(content: preview, repair: 0.5), StreamLayer(content: hd, repair: 0.25)])
        await waitFor { inA.states.last == .delivered }
        XCTAssertEqual(inB.messages.last?.content, hd)
        XCTAssertEqual(inA.states.last, .delivered)
    }

    func testStreamIsSentInShortBursts() async throws {
        let (mA, bobAddress, airA, _, inA, _) = try await pair()
        _ = try await mA.sendStream(to: bobAddress, layers: try streamLayers())
        await waitFor { inA.states.last == .delivered }
        XCTAssertEqual(inA.states.last, .delivered)
        let headers = airA.channel.lock.withLock { airA.channel.packets }.compactMap(RadioHeader.parse).filter { $0.packetType == .stream }
        XCTAssertGreaterThan(headers.count, Messenger.streamBurstSize)
        for h in headers { XCTAssertTrue((1...Messenger.streamBurstSize).contains(Int(h.fragmentCount))) }
    }

    /// Half-duplex channel: Bob's reply only gets through in a listen window between bursts.
    func testMessageSentWhileAPhotoStreamsIsDeliveredBetweenBursts() async throws {
        let (mA, bobAddress, airA, _, inA, inB) = try await pair()
        let (_, mB, aliceAddress) = lastPair!
        airA.channel.airtime = 0.015
        await mA.setChannelTimings(packetAirtime: 0.015, listenWindow: 0.08)
        await mB.setChannelTimings(packetAirtime: 0.015, listenWindow: 0.08)
        await mA.setTimings(ack: 0.5, gap: 0.4, repeatAck: 0.05)
        // Bob gives up quickly, so only the listen windows can save his message.
        await mB.setTimings(ack: 0.15, gap: 0.4, repeatAck: 0.05)

        let layers = try streamLayers()
        _ = try await mA.sendStream(to: bobAddress, layers: layers)
        try await Task.sleep(nanoseconds: 100_000_000)
        _ = try await mB.send(to: aliceAddress, content: .text("Chegou?"))

        await waitFor { inA.messages.contains { $0.content.text == "Chegou?" } && inA.states.contains(.delivered) && inB.states.contains(.delivered) }
        XCTAssertEqual(inA.messages.first { $0.content.text != nil }?.content.text, "Chegou?")
        XCTAssertTrue(inB.states.contains(.delivered), "Bob's reply should be acknowledged")
        XCTAssertEqual(inB.messages.last?.content, layers[1].content)
        XCTAssertTrue(inA.states.contains(.delivered), "the photo should be delivered")
    }
}
