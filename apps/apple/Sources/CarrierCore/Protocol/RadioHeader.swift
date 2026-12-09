import Foundation

public enum RadioPacketType: UInt8, Sendable {
    case data = 0x1, ack = 0x2, beacon = 0x3, stream = 0x4
}

public struct RadioPacketOptions: OptionSet, Sendable, Hashable {
    public let rawValue: UInt8
    public init(rawValue: UInt8) { self.rawValue = rawValue }
    public static let ackRequested = RadioPacketOptions(rawValue: 1 << 0)
    public static let fragment = RadioPacketOptions(rawValue: 1 << 1)
    public static let encrypted = RadioPacketOptions(rawValue: 1 << 2)
}

/// Sizes of a radio packet (PROTOCOL.md §5.4).
public enum PacketBudget {
    public static let maxPacketLength = 255
    public static let headerLength = 15
    public static let fragmentFieldsLength = 2
    public static let authTagLength = 16
    /// 224 bytes of plaintext in an unfragmented packet.
    public static let singlePacketPayload = maxPacketLength - headerLength - authTagLength
    /// 222 bytes of plaintext per fragment.
    public static let fragmentPayload = singlePacketPayload - fragmentFieldsLength
    public static let maxFragments = 255

    public static func packetsFor(_ plaintextLength: Int) -> Int {
        plaintextLength <= singlePacketPayload ? 1 : (plaintextLength + fragmentPayload - 1) / fragmentPayload
    }

    /// Plaintext length of a text message: the content type byte plus the UTF-8 bytes.
    public static func textPlaintextLength(_ text: String) -> Int { 1 + text.utf8.count }
}

/// Cleartext radio header (PROTOCOL.md §4.1), plus `frag_idx`/`frag_count` when `FRAG` is set.
public struct RadioHeader: Sendable, Equatable {
    public static let length = 15
    public static let broadcast: UInt32 = 0xFFFF_FFFF
    public static let defaultTtl: UInt8 = 3

    public var version: UInt8 = 0
    public var type: UInt8
    public var flags: RadioPacketOptions
    public var ttl: UInt8
    public var hops: UInt8
    public var source: UInt32
    public var destination: UInt32
    public var messageId: UInt32
    public var fragmentIndex: UInt8 = 0
    public var fragmentCount: UInt8 = 1

    public init(version: UInt8 = 0, type: UInt8, flags: RadioPacketOptions, ttl: UInt8 = RadioHeader.defaultTtl, hops: UInt8 = 0,
                source: UInt32, destination: UInt32, messageId: UInt32, fragmentIndex: UInt8 = 0, fragmentCount: UInt8 = 1) {
        self.version = version
        self.type = type
        self.flags = flags
        self.ttl = ttl
        self.hops = hops
        self.source = source
        self.destination = destination
        self.messageId = messageId
        self.fragmentIndex = fragmentIndex
        self.fragmentCount = fragmentCount
    }

    public init(_ type: RadioPacketType, flags: RadioPacketOptions, source: UInt32, destination: UInt32, messageId: UInt32,
                fragmentIndex: UInt8 = 0, fragmentCount: UInt8 = 1, ttl: UInt8 = RadioHeader.defaultTtl) {
        self.init(type: type.rawValue, flags: flags, ttl: ttl, source: source, destination: destination,
                  messageId: messageId, fragmentIndex: fragmentIndex, fragmentCount: fragmentCount)
    }

    public var isFragment: Bool { flags.contains(.fragment) }
    public var encodedLength: Int { isFragment ? Self.length + PacketBudget.fragmentFieldsLength : Self.length }
    public var packetType: RadioPacketType? { RadioPacketType(rawValue: type) }

    public func bytes() -> Data { write(ttl: ttl, hops: hops) }

    /// The AAD of §5.4: the header with `ttl_hops` set to zero, since relays change it.
    public func associatedData() -> Data { write(ttl: 0, hops: 0) }

    private func write(ttl: UInt8, hops: UInt8) -> Data {
        var d = Data()
        d.append((version << 4) | (type & 0x0F))
        d.append(flags.rawValue)
        d.append((ttl << 4) | (hops & 0x0F))
        d.appendLE(source)
        d.appendLE(destination)
        d.appendLE(messageId)
        if isFragment {
            d.append(fragmentIndex)
            d.append(fragmentCount)
        }
        return d
    }

    public static func parse(_ packet: Data) -> RadioHeader? {
        guard packet.count >= length else { return nil }
        let flags = RadioPacketOptions(rawValue: packet.byte(1))
        let fragment = flags.contains(.fragment)
        if fragment && packet.count < length + PacketBudget.fragmentFieldsLength { return nil }
        return RadioHeader(version: packet.byte(0) >> 4, type: packet.byte(0) & 0x0F, flags: flags,
                           ttl: packet.byte(2) >> 4, hops: packet.byte(2) & 0x0F,
                           source: packet.readLE32(3), destination: packet.readLE32(7), messageId: packet.readLE32(11),
                           fragmentIndex: fragment ? packet.byte(length) : 0, fragmentCount: fragment ? packet.byte(length + 1) : 1)
    }
}

/// LoRa time on air (Semtech SX127x formula, explicit header, CRC on).
public enum LoRaAirtime {
    public static func estimate(_ radio: RadioConfig, payloadLength: Int) -> TimeInterval {
        let sf = Double(radio.spreadingFactor)
        let symbol = pow(2, sf) / Double(radio.bandwidthHz)
        let lowDataRate: Double = symbol > 0.016 ? 1 : 0
        let codingRate = Double(min(max(Int(radio.codingRate) - 4, 1), 4))
        let preamble = (Double(radio.preamble) + 4.25) * symbol
        let numerator = Double(8 * payloadLength) - 4 * sf + 28 + 16
        let symbols = 8 + max((numerator / (4 * (sf - 2 * lowDataRate))).rounded(.up) * (codingRate + 4), 0)
        return preamble + symbols * symbol
    }
}
