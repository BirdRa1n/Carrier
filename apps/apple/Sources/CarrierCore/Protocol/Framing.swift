import Foundation

/// COBS encoding (PROTOCOL.md §3.2). The encoded output never contains `0x00`.
public enum Cobs {
    public static func maxEncodedLength(_ length: Int) -> Int { length + length / 254 + 1 }

    public static func encode(_ data: Data) -> Data {
        var output = [UInt8](repeating: 0, count: maxEncodedLength(data.count))
        var codeIndex = 0
        var writeIndex = 1
        var code: UInt8 = 1
        for value in data {
            if value == 0 {
                output[codeIndex] = code
                codeIndex = writeIndex
                writeIndex += 1
                code = 1
                continue
            }
            output[writeIndex] = value
            writeIndex += 1
            code += 1
            if code == 0xFF {
                output[codeIndex] = code
                codeIndex = writeIndex
                writeIndex += 1
                code = 1
            }
        }
        output[codeIndex] = code
        return Data(output[0..<writeIndex])
    }

    /// Decodes one frame (without the trailing delimiter); `nil` if it is malformed.
    public static func decode(_ encoded: Data) -> Data? {
        let input = [UInt8](encoded)
        guard !input.isEmpty else { return nil }
        var output = [UInt8]()
        output.reserveCapacity(input.count)
        var read = 0
        while read < input.count {
            let code = Int(input[read])
            if code == 0 || read + code > input.count { return nil }
            read += 1
            for _ in 1..<code {
                let value = input[read]
                read += 1
                if value == 0 { return nil }
                output.append(value)
            }
            if code != 0xFF && read != input.count {
                output.append(0)
            }
        }
        return Data(output)
    }
}

/// CRC-16/CCITT-FALSE: poly 0x1021, init 0xFFFF, no reflection, xorout 0 (PROTOCOL.md §3.2).
public enum Crc16 {
    public static func compute(_ data: Data) -> UInt16 {
        var crc: UInt16 = 0xFFFF
        for value in data {
            crc ^= UInt16(value) << 8
            for _ in 0..<8 {
                crc = (crc & 0x8000) != 0 ? (crc << 1) ^ 0x1021 : crc << 1
            }
        }
        return crc
    }
}

/// Command and event codes of the host link (PROTOCOL.md §3.3, §3.4).
public enum HostCommand {
    public static let hello: UInt8 = 0x01
    public static let setAddresses: UInt8 = 0x02
    public static let setRadio: UInt8 = 0x03
    public static let getRadio: UInt8 = 0x04
    public static let transmit: UInt8 = 0x05
    public static let getStats: UInt8 = 0x06
    public static let setRelay: UInt8 = 0x07
    public static let getNeighbors: UInt8 = 0x08
    public static let responseFlag: UInt8 = 0x80
    public static let eventReceive: UInt8 = 0xA0
    public static let eventLog: UInt8 = 0xA1
    public static let eventError: UInt8 = 0xBF
}

public enum HostFrameError: Error, Equatable {
    case invalidCobs, tooShort, tooLong, badCrc
}

/// One host-link frame: `cmd`, `seq`, payload and CRC, COBS-encoded and ended by `0x00`.
public struct HostFrame: Equatable, Sendable {
    public static let maxDecodedLength = 320
    static let overhead = 4
    public static let delimiter: UInt8 = 0

    public var command: UInt8
    public var sequence: UInt8
    public var payload: Data

    public init(command: UInt8, sequence: UInt8, payload: Data = Data()) {
        self.command = command
        self.sequence = sequence
        self.payload = payload
    }

    /// The bytes to put on the wire, delimiter included.
    public func encode() throws -> Data {
        guard payload.count + Self.overhead <= Self.maxDecodedLength else { throw HostFrameError.tooLong }
        var raw = Data([command, sequence])
        raw.append(payload)
        raw.appendLE(Crc16.compute(raw))
        var wire = Cobs.encode(raw)
        wire.append(Self.delimiter)
        return wire
    }

    public static func decode(_ encoded: Data) -> Result<HostFrame, HostFrameError> {
        guard let raw = Cobs.decode(encoded) else { return .failure(.invalidCobs) }
        if raw.count < overhead { return .failure(.tooShort) }
        if raw.count > maxDecodedLength { return .failure(.tooLong) }
        let expected = raw.readLE16(raw.count - 2)
        guard expected == Crc16.compute(raw.sub(0, raw.count - 2)) else { return .failure(.badCrc) }
        return .success(HostFrame(command: raw.byte(0), sequence: raw.byte(1), payload: raw.sub(2, raw.count - overhead)))
    }
}

/// Splits a byte stream into frames at each `0x00`. Bytes may arrive in any chunking
/// (serial reads, BLE notifications), so it keeps a partial frame between calls.
public struct HostFrameReader: Sendable {
    private static let maxEncoded = Cobs.maxEncodedLength(HostFrame.maxDecodedLength)
    private var buffer = Data()
    private var overflowed = false

    public init() {}

    public mutating func feed(_ data: Data) -> [Result<HostFrame, HostFrameError>] {
        var results: [Result<HostFrame, HostFrameError>] = []
        for value in data {
            if value == HostFrame.delimiter {
                if overflowed {
                    results.append(.failure(.tooLong))
                } else if !buffer.isEmpty {
                    results.append(HostFrame.decode(buffer))
                }
                buffer.removeAll(keepingCapacity: true)
                overflowed = false
                continue
            }
            if buffer.count == Self.maxEncoded {
                overflowed = true
                continue
            }
            buffer.append(value)
        }
        return results
    }

    public mutating func reset() {
        buffer.removeAll()
        overflowed = false
    }
}
