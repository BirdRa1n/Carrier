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

    final class Air: RadioTransmitter, @unchecked Sendable {
        let lock = NSLock()
        var peer: Messenger?
        var drop: (Int) -> Bool = { _ in false }
        var sent = 0
        func transmit(_ packet: Data) async throws -> TxResult {
            let (target, lost): (Messenger?, Bool) = lock.withLock { let n = sent; sent += 1; return (peer, drop(n)) }
            if !lost, let target {
                await target.handle(ReceivedPacket(receivedAt: Date(), rssi: -90, snr: 5, packet: packet))
            }
            return TxResult(status: .ok, airtime: 0)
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
        let inA = Inbox(), inB = Inbox()
        for (m, air, inbox) in [(mA, airA, inA), (mB, airB, inB)] {
            await m.setTransmitter(air)
            await m.setTimings(ack: 0.5, gap: 0.1, repeatAck: 0.05)
            await m.setHandlers(message: { inbox.add($0) }, delivery: { inbox.add($0.state) }, progress: nil)
        }
        return (mA, bob.address, airA, airB, inA, inB)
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
}

