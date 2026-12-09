import Foundation

/// Per-device `msg_id` ranges (PROTOCOL.md §5.4, D-027): the top 3 bits are the device index,
/// the low 29 bits the device's own counter. Devices that share an identity never collide.
public enum MessageIdRange {
    public static let counterBits = 29
    public static let maxDevices = 8
    /// Counter value that marks a range as exhausted. Usable counters are 1 to `counterLimit − 1`.
    public static let counterLimit: UInt32 = (1 << 29) - 1
    /// How far the counter moves forward when a backup is restored.
    public static let restoreJump: UInt32 = 1 << 24

    private static let counterMask: UInt32 = (1 << 29) - 1

    public static func compose(deviceIndex: Int, counter: UInt32) -> UInt32 {
        precondition((0..<maxDevices).contains(deviceIndex) && counter <= counterLimit, "msg_id out of range")
        return UInt32(deviceIndex) << UInt32(counterBits) | counter
    }

    public static func deviceIndex(_ msgId: UInt32) -> Int { Int(msgId >> UInt32(counterBits)) }

    public static func counter(_ msgId: UInt32) -> UInt32 { msgId & counterMask }

    /// The first id the device that owns `msgId` may not use.
    public static func end(_ msgId: UInt32) -> UInt32 { compose(deviceIndex: deviceIndex(msgId), counter: counterLimit) }

    /// The counter after restoring a backup, or `nil` if the jump leaves the range.
    public static func restoreJump(from next: UInt32) -> UInt32? {
        counter(next) + restoreJump >= counterLimit ? nil : next + restoreJump
    }
}

/// Hands out `msg_id` values from one device's range. Ids are reserved in blocks and the end of
/// each block is persisted before any id in it is returned, so after a crash the counter jumps
/// ahead instead of repeating a nonce. The persisted value is the next id to use.
public final class MessageIdAllocator: MessageIdSource, @unchecked Sendable {
    public static let blockSize: UInt32 = 64

    private let persist: (UInt32) throws -> Void
    private let lock = NSLock()
    private var next: UInt32
    private var reservedUntil: UInt32

    /// - Parameters:
    ///   - stored: the persisted value, or 0 for a new identity (device 0).
    ///   - persist: writes the value durably and throws if it cannot.
    public init(stored: UInt32, persist: @escaping (UInt32) throws -> Void) {
        self.persist = persist
        // Counter 0 is never used. Ids below the stored mark may have been used before the app closed.
        next = MessageIdRange.counter(stored) == 0 ? stored + 1 : stored
        reservedUntil = next
    }

    public var deviceIndex: Int { lock.withLock { MessageIdRange.deviceIndex(next) } }

    public var isExhausted: Bool { lock.withLock { next >= MessageIdRange.end(next) } }

    public func allocate() -> UInt32 {
        lock.withLock {
            let end = MessageIdRange.end(next)
            guard next < end else {
                fatalError("This device's msg_id range is exhausted; a new device index or identity is required.")
            }
            if next >= reservedUntil {
                let reserve = min(next + Self.blockSize, end)
                // A failed write is fatal: reusing a nonce breaks the cipher.
                do { try persist(reserve) } catch { fatalError("Could not persist the msg_id counter: \(error)") }
                reservedUntil = reserve
            }
            defer { next += 1 }
            return next
        }
    }

    /// Moves the counter forward after a backup is restored (PROTOCOL.md §5.4) and persists it.
    /// Returns `false`, changing nothing, if the jump would leave this device's range.
    @discardableResult
    public func jumpForRestore() throws -> Bool {
        try lock.withLock {
            guard let jumped = MessageIdRange.restoreJump(from: next) else { return false }
            try persist(jumped)
            next = jumped
            reservedUntil = jumped
            return true
        }
    }
}
