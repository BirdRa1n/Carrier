import Foundation
import XCTest
@testable import CarrierCore

/// Runs `protocol/test-vectors/msg-id.json` (PROTOCOL.md §5.4) and the allocator's persistence rules.
final class MessageIdTests: XCTestCase {
    private static let vectors = URL(fileURLWithPath: #filePath)
        .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        .deletingLastPathComponent().deletingLastPathComponent()
        .appendingPathComponent("protocol/test-vectors/msg-id.json")

    private func cases(_ kind: String) throws -> [(name: String, input: [String: Any], expected: [String: Any])] {
        let json = try JSONSerialization.jsonObject(with: Data(contentsOf: Self.vectors)) as! [String: Any]
        return (json["cases"] as! [[String: Any]])
            .filter { $0["kind"] as? String == kind }
            .map { ($0["name"] as! String, $0["input"] as! [String: Any], $0["expected"] as! [String: Any]) }
    }

    private func u32(_ value: Any?) -> UInt32 { (value as! NSNumber).uint32Value }

    func testCompose() throws {
        let all = try cases("compose")
        XCTAssertFalse(all.isEmpty)
        for c in all {
            let device = (c.input["device_index"] as! NSNumber).intValue
            let counter = u32(c.input["counter"])
            let expected = u32(c.expected["msg_id"])
            XCTAssertEqual(MessageIdRange.compose(deviceIndex: device, counter: counter), expected, c.name)
            XCTAssertEqual(MessageIdRange.deviceIndex(expected), device, c.name)
            XCTAssertEqual(MessageIdRange.counter(expected), counter, c.name)
        }
    }

    func testAllocate() throws {
        let all = try cases("allocate")
        XCTAssertFalse(all.isEmpty)
        for c in all {
            let allocator = MessageIdAllocator(stored: u32(c.input["stored"])) { _ in }
            XCTAssertEqual(allocator.deviceIndex, (c.expected["device_index"] as! NSNumber).intValue, c.name)
            var ids: [UInt32] = []
            for _ in 0..<(c.input["count"] as! NSNumber).intValue where !allocator.isExhausted {
                ids.append(allocator.allocate())
            }
            XCTAssertEqual(ids, (c.expected["ids"] as! [NSNumber]).map(\.uint32Value), c.name)
            XCTAssertEqual(allocator.isExhausted, c.expected["exhausted"] as! Bool, c.name)
        }
    }

    func testRestore() throws {
        let all = try cases("restore")
        XCTAssertFalse(all.isEmpty)
        for c in all {
            let jumped = MessageIdRange.restoreJump(from: u32(c.input["next"]))
            if c.expected["exhausted"] as! Bool {
                XCTAssertNil(jumped, c.name)
            } else {
                XCTAssertEqual(jumped, u32(c.expected["next"]), c.name)
            }
        }
    }

    func testReservationIsPersistedBeforeUseAndNeverCrossesTheRange() {
        var persisted: [UInt32] = []
        let start = MessageIdRange.end(0) - 10
        let allocator = MessageIdAllocator(stored: start) { persisted.append($0) }

        XCTAssertEqual(allocator.allocate(), start)
        XCTAssertEqual(persisted, [MessageIdRange.end(0)])
        XCTAssertEqual(MessageIdRange.deviceIndex(persisted[0]), 0)
    }

    func testRestoreJumpIsPersistedImmediately() throws {
        var persisted: [UInt32] = []
        let allocator = MessageIdAllocator(stored: 100) { persisted.append($0) }

        XCTAssertTrue(try allocator.jumpForRestore())
        XCTAssertEqual(persisted, [100 + MessageIdRange.restoreJump])
        XCTAssertEqual(allocator.allocate(), 100 + MessageIdRange.restoreJump)
    }

    func testResumingFromAReservationDoesNotRepeatIds() {
        var stored: UInt32 = 0
        let used = MessageIdAllocator(stored: stored) { stored = $0 }.allocate()
        let afterCrash = MessageIdAllocator(stored: stored) { stored = $0 }
        XCTAssertGreaterThan(afterCrash.allocate(), used)
    }
}
