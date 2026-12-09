import CryptoKit
import Darwin
import Foundation
import XCTest
@testable import CarrierCore

/// `protocol/test-vectors/link.json`, BLAKE2b, and a full link over the loopback network (PROTOCOL.md §7).
final class LinkTests: XCTestCase {
    private static let vectors = URL(fileURLWithPath: #filePath)
        .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        .deletingLastPathComponent().deletingLastPathComponent()
        .appendingPathComponent("protocol/test-vectors/link.json")

    private func vector(_ name: String) throws -> (input: [String: Any], expected: [String: Any]) {
        let json = try JSONSerialization.jsonObject(with: Data(contentsOf: Self.vectors)) as! [String: Any]
        let c = (json["cases"] as! [[String: Any]]).first { $0["name"] as? String == name }!
        return (c["input"] as! [String: Any], c["expected"] as! [String: Any])
    }

    private func hex(_ value: Any?) -> Data { Data(hex: value as! String)! }

    // MARK: BLAKE2b

    func testBlake2bMatchesRfc7693AndHashlib() {
        XCTAssertEqual(Blake2b.hash(Data("abc".utf8), outputLength: 64).hex,
                       "ba80a53f981c4d0d6a2797b69f12f6e94c212f14685ac4b74b12bb6fdbffa2d17d87c5392aab792dc252d5de4533cc9518d38aa8dbf1925ab92386edd4009923")
        // Keyed, more than one block (values from Python's hashlib).
        XCTAssertEqual(Blake2b.hash(Data(0..<200), key: Data(0..<64), outputLength: 64).hex,
                       "3095a349d245708c7cf550118703d7302c27b60af5d4e67fc978f8a4e60953c7a04f92fcf41aee64321ccb707a895851552b1e37b00bc5e6b72fa5bcef9e3fff")
        XCTAssertEqual(Blake2b.hash(Data(), key: Data(repeating: 0x6B, count: 16), outputLength: 16).hex, "a0e1c9d6d77020e6080a21e1d1e8ddf2")
        XCTAssertEqual(Blake2b.hash(Data(count: 256), outputLength: 32).hex, "2b69702a889248a4d6620475a105dccd5e0d4230aca8a492aaf6510e55d55b02")
    }

    // MARK: Vectors

    func testLinkCode() throws {
        let v = try vector("link code")
        let secret = try LinkSecret(hex(v.input["link_secret"]))
        let code = v.expected["code"] as! String

        XCTAssertEqual(secret.code, code)
        XCTAssertEqual(LinkSecret(code: code)?.code, code)
        XCTAssertEqual(LinkSecret(code: secret.groupedCode.lowercased())?.code, code)
        XCTAssertEqual(LinkSecret(code: "CARRIER-LINK:V0:" + secret.groupedCode.replacingOccurrences(of: " ", with: "-"))?.code, code)
        XCTAssertNil(LinkSecret(code: String(code.dropLast())))
        XCTAssertNil(LinkSecret(code: "carrier:v0:ABC"))
    }

    func testDiscovery() throws {
        let v = try vector("discovery")
        let secret = try LinkSecret(hex(v.input["link_secret"]))

        XCTAssertEqual(secret.discoveryKey, hex(v.expected["disc_key"]))
        XCTAssertEqual(Int(secret.port), (v.expected["port"] as! NSNumber).intValue)
        var announcement = secret.createAnnouncement(nonce: hex(v.input["nonce"]))
        XCTAssertEqual(announcement, hex(v.expected["announcement"]))
        XCTAssertTrue(secret.isAnnouncement(announcement))
        XCTAssertTrue(secret.isAnnouncement(secret.createAnnouncement()))

        announcement[31] ^= 1
        XCTAssertFalse(secret.isAnnouncement(announcement))
        XCTAssertFalse(LinkSecret.create().isAnnouncement(secret.createAnnouncement()))
    }

    func testSessionKeys() throws {
        let v = try vector("session keys")
        let secret = try LinkSecret(hex(v.input["link_secret"]))
        let initiator = try Curve25519.KeyAgreement.PrivateKey(rawRepresentation: hex(v.input["e_i_private"]))
        let responder = try Curve25519.KeyAgreement.PrivateKey(rawRepresentation: hex(v.input["e_r_private"]))
        let eI = initiator.publicKey.rawRepresentation
        let eR = responder.publicKey.rawRepresentation
        XCTAssertEqual(eI, hex(v.expected["e_i"]))
        XCTAssertEqual(eR, hex(v.expected["e_r"]))

        let (i2r, r2i) = try SecureChannel.deriveKeys(myEphemeral: initiator, theirEphemeral: eR, secret: secret, initiatorPublic: eI, responderPublic: eR)
        let (i2rOther, r2iOther) = try SecureChannel.deriveKeys(myEphemeral: responder, theirEphemeral: eI, secret: secret, initiatorPublic: eI, responderPublic: eR)
        XCTAssertEqual(raw(i2r), hex(v.expected["k_i2r"]))
        XCTAssertEqual(raw(r2i), hex(v.expected["k_r2i"]))
        XCTAssertEqual(raw(i2rOther), raw(i2r))
        XCTAssertEqual(raw(r2iOther), raw(r2i))
    }

    func testFrames() throws {
        for name in ["HELLO from the new device", "HELLO from the linked device", "IDENTITY", "DONE as the 300th frame"] {
            let v = try vector(name)
            let key = SymmetricKey(data: hex(v.input["key"]))
            let n = (v.input["n"] as! NSNumber).uint64Value
            let plaintext = hex(v.input["plaintext"])
            let frame = hex(v.expected["frame"])

            XCTAssertEqual(SecureChannel.seal(key: key, n: n, plaintext: plaintext), frame, name)
            XCTAssertEqual(SecureChannel.open(key: key, n: n, header: frame.prefix(4), body: frame.dropFirst(4)), plaintext, name)
            XCTAssertNil(SecureChannel.open(key: key, n: n + 1, header: frame.prefix(4), body: frame.dropFirst(4)), name)
        }
    }

    func testMessagesMatchTheVectorLayout() throws {
        let hello = LinkMessages.hello(.linkedDevice, name: "PC do escritório")
        XCTAssertEqual(hello, hex(try vector("HELLO from the linked device").input["plaintext"]))
        let read = try LinkMessages.readHello(hello)
        XCTAssertEqual(read.version, 0)
        XCTAssertEqual(read.role, .linkedDevice)
        XCTAssertEqual(read.name, "PC do escritório")

        let identity = hex(try vector("IDENTITY").input["plaintext"])
        let parsed = try LinkMessages.readIdentity(identity)
        XCTAssertEqual(parsed.deviceIndex, 1)
        XCTAssertEqual(LinkMessages.identity(parsed), identity)
    }

    func testLongNamesAreCutOnACharacterBoundary() throws {
        let name = String(repeating: "é", count: 40) // 80 bytes in UTF-8
        XCTAssertEqual(try LinkMessages.readHello(LinkMessages.hello(.newDevice, name: name)).name, String(repeating: "é", count: 32))
    }

    func testSnapshotReadsTheProtocolExampleAndIgnoresUnknownFields() throws {
        let json = """
        {"devices":[{"index":0,"name":"PC do escritório"}],
         "contacts":[{"name":"Ana","keys":"ab","verified":true,"added":1765300000000,"color":"blue"}],
         "messages":[{"contact":305419896,"outgoing":true,"time":1765300000000,"msg_id":17,"status":"delivered","text":"Oi",
                      "image":{"file":"a1b2.jpg","width":320,"height":240,"bytes":2900},"voice":{"file":"c3d4.c2","ms":7000}},
                     {"contact":1,"time":2}]}
        """
        let snapshot = try LinkMessages.readSnapshot(Data([LinkMessageType.snapshot.rawValue]) + Data(json.utf8))
        XCTAssertEqual(snapshot.devices, [LinkDevice(index: 0, name: "PC do escritório")])
        XCTAssertEqual(snapshot.contacts.first?.added, 1_765_300_000_000)
        XCTAssertEqual(snapshot.messages[0].messageId, 17)
        XCTAssertEqual(snapshot.messages[0].image?.width, 320)
        XCTAssertEqual(snapshot.messages[1].status, LinkMessage.received)
        XCTAssertEqual(snapshot.mediaFiles, ["a1b2.jpg", "c3d4.c2"])

        // Written back, the keys are the protocol's.
        let written = String(data: try LinkMessages.snapshot(snapshot).dropFirst(), encoding: .utf8)!
        XCTAssertTrue(written.contains("\"msg_id\":17"))
        XCTAssertFalse(written.contains("messageId"))
    }

    // MARK: Over the loopback network

    private var fastLoopback: LinkNetwork {
        var network = LinkNetwork.loopback
        network.announceInterval = 0.1
        return network
    }

    func testLinksOverTheLoopbackNetwork() async throws {
        let secret = LinkSecret.create()
        let network = fastLoopback
        let stored = Stored()

        async let offer = DeviceLinker.offer(secret: secret, source: FakeSource(), network: network)
        let package = try await DeviceLinker.join(secret: secret, deviceName: "Notebook", network: network) { stored.set($0.fromDevice) }
        let linked = try await offer

        XCTAssertEqual(stored.value, "PC")
        XCTAssertEqual(linked, LinkedDevice(deviceIndex: 3, name: "Notebook"))
        XCTAssertEqual(package.fromDevice, "PC")
        XCTAssertEqual(package.identity.deviceIndex, 3)
        XCTAssertEqual(package.identity.signingSeed, Data(repeating: 7, count: 32))
        XCTAssertEqual(package.identity.syncKey, Data(repeating: 9, count: 32))
        XCTAssertEqual(package.snapshot.contacts.map(\.name), ["Ana"])
        XCTAssertEqual(package.snapshot.messages.count, 2)
        XCTAssertEqual(package.media["photo.jpg"], Data([1, 2, 3]))
        XCTAssertNil(package.media["missing.c2"])
    }

    func testAStrangerWithoutTheCodeDoesNotUseItUp() async throws {
        let secret = LinkSecret.create()
        let network = fastLoopback
        async let offer = DeviceLinker.offer(secret: secret, source: FakeSource(), network: network)

        // Someone who found the port but not the code: the handshake gives them nothing.
        try await Task.sleep(nanoseconds: 200_000_000)
        let cancellation = LinkCancellation()
        let stranger = try LinkSocket.connect(to: in_addr(s_addr: UInt32(0x7F00_0001).bigEndian), port: secret.port, timeout: 5, cancellation)
        let channel = try SecureChannel.initiate(stranger, secret: LinkSecret.create())
        try channel.send(LinkMessages.hello(.newDevice, name: "intruso"))
        XCTAssertThrowsError(try channel.receive(timeout: 2)) { XCTAssertTrue($0 is LinkSessionError) }

        let package = try await DeviceLinker.join(secret: secret, deviceName: "Notebook", network: network) { _ in }
        let linked = try await offer
        XCTAssertEqual(linked.name, "Notebook")
        XCTAssertEqual(package.identity.deviceIndex, 3)
    }

    func testAFullIdentityRefusesTheLink() async throws {
        let secret = LinkSecret.create()
        let network = fastLoopback
        let source = FakeSource()
        source.freeIndex = nil
        async let offer = DeviceLinker.offer(secret: secret, source: source, network: network)

        do {
            _ = try await DeviceLinker.join(secret: secret, deviceName: "Notebook", network: network) { _ in }
            XCTFail("The join should be refused")
        } catch {
            XCTAssertEqual(error as? LinkFailure, .refused(.noFreeDeviceIndex))
        }
        do {
            _ = try await offer
            XCTFail("The offer should fail")
        } catch {
            XCTAssertEqual(error as? LinkFailure, .refused(.noFreeDeviceIndex))
        }
    }

    func testCancellingTheOfferStopsIt() async throws {
        let task = Task { try await DeviceLinker.offer(secret: LinkSecret.create(), source: FakeSource(), network: fastLoopback) }
        try await Task.sleep(nanoseconds: 300_000_000)
        task.cancel()
        let result = await task.result
        XCTAssertThrowsError(try result.get()) { XCTAssertTrue($0 is CancellationError) }
    }

    private func raw(_ key: SymmetricKey) -> Data { key.withUnsafeBytes { Data($0) } }

    private final class Stored: @unchecked Sendable {
        private let lock = NSLock()
        private var stored: String?
        func set(_ value: String) { lock.withLock { stored = value } }
        var value: String? { lock.withLock { stored } }
    }

    private final class FakeSource: LinkSource, @unchecked Sendable {
        var freeIndex: Int? = 3
        let deviceName = "PC"

        func freeDeviceIndex() -> Int? { freeIndex }

        func createIdentity(deviceIndex: Int) throws -> LinkIdentity {
            LinkIdentity(signingSeed: Data(repeating: 7, count: 32), agreementPrivateKey: Data(repeating: 8, count: 32),
                         syncKey: Data(repeating: 9, count: 32), deviceIndex: deviceIndex)
        }

        func createSnapshot() -> LinkSnapshot {
            LinkSnapshot(
                devices: [LinkDevice(index: 0, name: "PC")],
                contacts: [LinkContact(name: "Ana", keys: String(repeating: "a", count: 128), verified: true, added: 1)],
                messages: [
                    LinkMessage(contact: 1, outgoing: false, time: 2, messageId: 3, status: LinkMessage.received, text: "Oi",
                                image: LinkImage(file: "photo.jpg", width: 1, height: 1, bytes: 3)),
                    LinkMessage(contact: 1, outgoing: true, time: 4, messageId: 5, status: LinkMessage.delivered, text: "",
                                voice: LinkVoice(file: "missing.c2", ms: 1000)),
                ])
        }

        func readMedia(_ file: String) -> Data? { file == "photo.jpg" ? Data([1, 2, 3]) : nil }
    }
}
