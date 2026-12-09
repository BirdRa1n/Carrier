import Foundation
import XCTest
@testable import CarrierCore

/// Runs the shared vectors in `protocol/test-vectors/` (PROTOCOL.md; D-005).
final class VectorTests: XCTestCase {
    private static let vectorsDir = URL(fileURLWithPath: #filePath)
        .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        .deletingLastPathComponent().deletingLastPathComponent()
        .appendingPathComponent("protocol/test-vectors")

    private func cases(_ file: String) throws -> [[String: Any]] {
        let data = try Data(contentsOf: Self.vectorsDir.appendingPathComponent(file))
        let json = try JSONSerialization.jsonObject(with: data) as! [String: Any]
        return json["cases"] as! [[String: Any]]
    }

    private func hex(_ value: Any?) -> Data { Data(hex: value as! String)! }

    private func identities() throws -> [String: CarrierIdentity] {
        var result: [String: CarrierIdentity] = [:]
        for c in try cases("identity.json") {
            let input = c["input"] as! [String: Any]
            guard let seed = input["ed25519_seed"] else { continue }
            result[c["name"] as! String] = try CarrierIdentity(signingSeed: hex(seed), agreementPrivateKey: hex(input["x25519_private"]))
        }
        return result
    }

    func testIdentity() throws {
        let ids = try identities()
        for c in try cases("identity.json") {
            let input = c["input"] as! [String: Any]
            let expected = c["expected"] as! [String: Any]
            if let safety = expected["safety_number"] as? String {
                let a = ids[input["a"] as! String]!.publicIdentity
                let b = ids[input["b"] as! String]!.publicIdentity
                XCTAssertEqual(SafetyNumber.format(a, b), safety)
                XCTAssertEqual(SafetyNumber.format(b, a), safety)
                continue
            }
            let id = ids[c["name"] as! String]!
            XCTAssertEqual(id.publicIdentity.signingKey.hex, expected["ed25519_public"] as! String)
            XCTAssertEqual(id.publicIdentity.agreementKey.hex, expected["x25519_public"] as! String)
            XCTAssertEqual(id.address.addressText, expected["address"] as! String)
            let code = expected["contact_code"] as! String
            XCTAssertEqual(id.publicIdentity.contactCode, code)
            XCTAssertEqual(PublicIdentity(contactCode: code.lowercased()), id.publicIdentity)
            XCTAssertEqual(try CarrierIdentity(privateKeys: id.exportPrivateKeys()).address, id.address)
        }
    }

    func testDirectKey() throws {
        let ids = try identities()
        for c in try cases("dm-key.json") {
            let input = c["input"] as! [String: Any]
            let key = try ConversationKey.deriveDirect(me: ids[input["me"] as! String]!, them: ids[input["them"] as! String]!.publicIdentity)
            XCTAssertEqual(key.rawBytes.hex, (c["expected"] as! [String: Any])["key"] as! String)
        }
    }

    private func checkPackets(_ file: String) throws {
        let fallbackKey = (try cases("dm-key.json")[0]["expected"] as! [String: Any])["key"]
        for c in try cases(file) {
            let input = c["input"] as! [String: Any]
            let expected = c["expected"] as! [String: Any]
            guard let type = input["type"] as? Int, let flags = input["flags"] as? Int, expected["packet"] != nil else { continue }
            let key = try ConversationKey(bytes: hex(input["key"] ?? fallbackKey))
            let header = RadioHeader(type: UInt8(type), flags: RadioPacketOptions(rawValue: UInt8(flags)),
                                     ttl: UInt8(input["ttl"] as? Int ?? 3), hops: UInt8(input["hops"] as? Int ?? 0),
                                     source: UInt32(input["src"] as! String, radix: 16)!, destination: UInt32(input["dst"] as! String, radix: 16)!,
                                     messageId: UInt32(input["msg_id"] as! Int),
                                     fragmentIndex: UInt8(input["frag_idx"] as? Int ?? 0), fragmentCount: UInt8(input["frag_count"] as? Int ?? 1))
            let plaintext = hex(input["plaintext"])
            XCTAssertEqual(PacketCipher.nonce(header).hex, expected["nonce"] as! String, c["name"] as! String)
            XCTAssertEqual(header.associatedData().hex, expected["aad"] as! String, c["name"] as! String)
            let packet = try PacketCipher.seal(header, plaintext: plaintext, key: key)
            XCTAssertEqual(packet.hex, expected["packet"] as! String, c["name"] as! String)
            let opened = try XCTUnwrap(PacketCipher.open(packet, key: key))
            XCTAssertEqual(opened.0, header)
            XCTAssertEqual(opened.1, plaintext)
            var tampered = packet
            tampered[tampered.count - 1] ^= 1
            XCTAssertNil(PacketCipher.open(tampered, key: key))
            var relayed = packet
            relayed[2] = 0x21 // a relay changed ttl_hops: still authentic
            XCTAssertNotNil(PacketCipher.open(relayed, key: key))
        }
    }

    func testAead() throws { try checkPackets("aead.json") }
    func testStreamPackets() throws { try checkPackets("stream.json") }

    func testFragmentationAndContent() throws {
        for c in try cases("fragmentation.json") + cases("content.json") {
            let input = c["input"] as! [String: Any]
            let expected = c["expected"] as! [String: Any]
            var plaintext: Data
            if input["type"] as? String == "text" {
                plaintext = MessageContent.text(input["text"] as! String).encode()
                XCTAssertEqual(plaintext.hex, expected["plaintext"] as! String)
            } else if input["type"] as? String == "image" {
                let image = ImageContent(mime: ImageMime(rawValue: UInt8(input["mime"] as! Int))!, width: input["width"] as! Int, height: input["height"] as! Int, data: hex(input["data"]))
                let content = try MessageContent.image(image)
                plaintext = content.encode()
                XCTAssertEqual(plaintext.hex, expected["plaintext"] as! String)
                XCTAssertEqual(MessageContent.decode(plaintext)?.image, image)
            } else if input["type"] as? String == "voice" {
                let voice = VoiceContent(codec: UInt8(input["codec"] as! Int), mode: VoiceMode(rawValue: UInt8(input["mode"] as! Int))!,
                                         frames: hex(input["frames"]))
                XCTAssertEqual(voice.frameCount, input["frame_count"] as! Int)
                XCTAssertEqual(voice.durationMs, expected["duration_ms"] as! Int)
                plaintext = try MessageContent.voice(voice).encode()
                XCTAssertEqual(plaintext.hex, expected["plaintext"] as! String)
                XCTAssertEqual(MessageContent.decode(plaintext)?.voice, voice)
                // A length that does not match frame_count is discarded.
                XCTAssertNil(MessageContent.decode(plaintext.dropLast())?.voice)
            } else {
                plaintext = hex(input["plaintext"])
            }
            guard let fragments = expected["fragments"] as? [String] else { continue }
            XCTAssertEqual(PacketBudget.packetsFor(plaintext.count), expected["fragment_count"] as! Int)
            let pieces = stride(from: 0, to: plaintext.count, by: PacketBudget.fragmentPayload).map {
                plaintext.sub($0, min(PacketBudget.fragmentPayload, plaintext.count - $0)).hex
            }
            XCTAssertEqual(pieces, fragments)
        }
    }

    func testErasure() throws {
        for c in try cases("stream.json") {
            let input = c["input"] as! [String: Any]
            let expected = c["expected"] as! [String: Any]
            if let product = expected["product"] as? Int {
                XCTAssertEqual(Int(Gf256.mul(UInt8(input["a"] as! Int), UInt8(input["b"] as! Int))), product)
            } else if let inverse = expected["inverse"] as? Int {
                XCTAssertEqual(Int(Gf256.inv(UInt8(input["a"] as! Int))), inverse)
            } else if let layerHex = input["layer"] as? String {
                let layer = Data(hex: layerHex)!
                let source = CauchyCode.sourceSymbols(layer)
                XCTAssertEqual(source.count, expected["k"] as! Int)
                let symbols = expected["symbols"] as! [String]
                for (esi, s) in symbols.enumerated() {
                    XCTAssertEqual(Data(CauchyCode.symbol(source, esi: esi)).hex, s)
                }
                let decoder = CauchyDecoder(layerLength: layer.count)
                for esi in expected["decode_from_esi"] as! [Int] {
                    decoder.add(esi: esi, symbol: Data(hex: symbols[esi])!)
                }
                XCTAssertTrue(decoder.canDecode)
                XCTAssertEqual(decoder.decode().hex, expected["decoded"] as! String)
            }
        }
    }

    func testHostFrameRoundTrip() throws {
        let frame = HostFrame(command: HostCommand.transmit, sequence: 7, payload: Data([0, 1, 0, 2, 0xFF, 0]))
        let wire = try frame.encode()
        XCTAssertFalse(wire.dropLast().contains(0))
        var reader = HostFrameReader()
        var results = [Result<HostFrame, HostFrameError>]()
        for byte in wire { results += reader.feed(Data([byte])) }
        XCTAssertEqual(try results.single().get(), frame)
        XCTAssertEqual(Crc16.compute(Data("123456789".utf8)), 0x29B1)
        var corrupted = wire
        corrupted[1] ^= 0x40
        XCTAssertEqual(reader.feed(corrupted).count, 1)
    }

    func testRadioConfigRoundTrip() throws {
        let config = RadioConfig.default
        XCTAssertEqual(try RadioConfig.parse(config.encode()), config)
    }
}

private extension Array {
    func single() throws -> Element {
        guard count == 1 else { throw NSError(domain: "count \(count)", code: 0) }
        return self[0]
    }
}
