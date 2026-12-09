import Foundation

// Little-endian helpers (PROTOCOL.md §2: multi-byte integers are little-endian).

extension Data {
    mutating func appendLE(_ value: UInt16) {
        append(UInt8(value & 0xFF))
        append(UInt8(value >> 8))
    }

    mutating func appendLE(_ value: UInt32) {
        for shift in stride(from: 0, to: 32, by: 8) {
            append(UInt8((value >> UInt32(shift)) & 0xFF))
        }
    }

    /// Reads a little-endian `UInt16` at `offset`, counted from `startIndex`.
    func readLE16(_ offset: Int) -> UInt16 {
        let i = startIndex + offset
        return UInt16(self[i]) | (UInt16(self[i + 1]) << 8)
    }

    /// Reads a little-endian `UInt32` at `offset`, counted from `startIndex`.
    func readLE32(_ offset: Int) -> UInt32 {
        let i = startIndex + offset
        return UInt32(self[i]) | (UInt32(self[i + 1]) << 8) | (UInt32(self[i + 2]) << 16) | (UInt32(self[i + 3]) << 24)
    }

    /// Byte at `offset`, counted from `startIndex`.
    func byte(_ offset: Int) -> UInt8 { self[startIndex + offset] }

    /// A copy of `count` bytes from `offset`, re-indexed from zero.
    func sub(_ offset: Int, _ count: Int) -> Data {
        Data(self[(startIndex + offset)..<(startIndex + offset + count)])
    }

    /// A copy of the bytes from `offset` to the end, re-indexed from zero.
    func sub(from offset: Int) -> Data {
        Data(self[(startIndex + offset)...])
    }

    /// Lowercase hexadecimal, as in the test vectors.
    public var hex: String { map { String(format: "%02x", $0) }.joined() }

    /// Parses lowercase or uppercase hexadecimal; `nil` on odd length or a bad digit.
    public init?(hex: String) {
        var bytes = [UInt8]()
        bytes.reserveCapacity(hex.count / 2)
        var iterator = hex.makeIterator()
        while let high = iterator.next() {
            guard let low = iterator.next(), let h = high.hexDigitValue, let l = low.hexDigitValue else { return nil }
            bytes.append(UInt8(h << 4 | l))
        }
        self.init(bytes)
    }

    /// Lexicographic byte order, used to order keys (PROTOCOL.md §5.2, §5.3).
    static func lexicographicallyPrecedes(_ a: Data, _ b: Data) -> Bool {
        a.lexicographicallyPrecedes(b)
    }
}

public extension UInt32 {
    /// Address as shown in the UI: 8 uppercase hex digits (PROTOCOL.md §2).
    var addressText: String { String(format: "%08X", self) }
}
