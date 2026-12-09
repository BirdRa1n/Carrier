import Foundation

/// `status` and `ERROR` codes (PROTOCOL.md §3.4).
public enum HostStatus: UInt8, Sendable {
    case ok = 0, badCrc = 1, unknownCommand = 2, invalidParameter = 3, queueFull = 4, airtimeLimit = 5, radioFailure = 6
    case unknown = 0xFF

    init(code: UInt8) { self = HostStatus(rawValue: code) ?? .unknown }
}

public enum DeviceHardware: UInt8, Sendable {
    case unknown = 0, esp32 = 1, esp8266 = 2

    public var name: String {
        switch self {
        case .esp32: "ESP32"
        case .esp8266: "ESP8266"
        case .unknown: "Desconhecido"
        }
    }
}

public struct DeviceCapabilities: OptionSet, Sendable {
    public let rawValue: UInt8
    public init(rawValue: UInt8) { self.rawValue = rawValue }
    public static let ble = DeviceCapabilities(rawValue: 1 << 0)
    public static let relay = DeviceCapabilities(rawValue: 1 << 1)
}

public struct HostPayloadError: Error, CustomStringConvertible {
    public let description: String
}

/// `INFO` response to `HELLO` (PROTOCOL.md §3.3).
public struct DeviceInfo: Sendable, Equatable {
    public var protocolVersion: UInt8
    public var hardware: DeviceHardware
    public var nodeId: UInt32
    public var capabilities: DeviceCapabilities
    public var maxPacketLength: UInt8
    public var firmwareVersion: String

    public init(protocolVersion: UInt8, hardware: DeviceHardware, nodeId: UInt32, capabilities: DeviceCapabilities, maxPacketLength: UInt8, firmwareVersion: String) {
        self.protocolVersion = protocolVersion
        self.hardware = hardware
        self.nodeId = nodeId
        self.capabilities = capabilities
        self.maxPacketLength = maxPacketLength
        self.firmwareVersion = firmwareVersion
    }

    public static func parse(_ p: Data) throws -> DeviceInfo {
        guard p.count >= 9, p.count >= 9 + Int(p.byte(8)) else { throw HostPayloadError(description: "INFO payload is too short.") }
        return DeviceInfo(
            protocolVersion: p.byte(0),
            hardware: DeviceHardware(rawValue: p.byte(1)) ?? .unknown,
            nodeId: p.readLE32(2),
            capabilities: DeviceCapabilities(rawValue: p.byte(6)),
            maxPacketLength: p.byte(7),
            firmwareVersion: String(decoding: p.sub(9, Int(p.byte(8))), as: UTF8.self))
    }
}

/// `RadioConfig` (PROTOCOL.md §3.5). All nodes of a mesh must use the same one.
public struct RadioConfig: Sendable, Equatable, Codable {
    public static let encodedLength = 14
    public static let `default` = RadioConfig(frequencyHz: 433_000_000, bandwidthHz: 125_000, spreadingFactor: 9, codingRate: 5, txPowerDbm: 14, syncWord: 0x12, preamble: 8)

    public var frequencyHz: UInt32
    public var bandwidthHz: UInt32
    public var spreadingFactor: UInt8
    public var codingRate: UInt8
    public var txPowerDbm: Int8
    public var syncWord: UInt8
    public var preamble: UInt16

    public init(frequencyHz: UInt32, bandwidthHz: UInt32, spreadingFactor: UInt8, codingRate: UInt8, txPowerDbm: Int8, syncWord: UInt8, preamble: UInt16) {
        self.frequencyHz = frequencyHz
        self.bandwidthHz = bandwidthHz
        self.spreadingFactor = spreadingFactor
        self.codingRate = codingRate
        self.txPowerDbm = txPowerDbm
        self.syncWord = syncWord
        self.preamble = preamble
    }

    /// "433,000 MHz · SF9 · 125 kHz · 14 dBm", for the UI.
    public var summary: String {
        let f = NumberFormatter()
        f.locale = Locale(identifier: "pt_BR")
        f.minimumFractionDigits = 3
        f.maximumFractionDigits = 3
        let mhz = f.string(from: NSNumber(value: Double(frequencyHz) / 1_000_000)) ?? "\(frequencyHz)"
        f.minimumFractionDigits = 0
        f.maximumFractionDigits = 1
        let khz = f.string(from: NSNumber(value: Double(bandwidthHz) / 1000)) ?? "\(bandwidthHz)"
        return "\(mhz) MHz · SF\(spreadingFactor) · \(khz) kHz · \(txPowerDbm) dBm"
    }

    public func encode() -> Data {
        var d = Data()
        d.appendLE(frequencyHz)
        d.appendLE(bandwidthHz)
        d.append(spreadingFactor)
        d.append(codingRate)
        d.append(UInt8(bitPattern: txPowerDbm))
        d.append(syncWord)
        d.appendLE(preamble)
        return d
    }

    public static func parse(_ p: Data) throws -> RadioConfig {
        guard p.count >= encodedLength else { throw HostPayloadError(description: "RADIO payload is too short.") }
        return RadioConfig(frequencyHz: p.readLE32(0), bandwidthHz: p.readLE32(4), spreadingFactor: p.byte(8), codingRate: p.byte(9),
                           txPowerDbm: Int8(bitPattern: p.byte(10)), syncWord: p.byte(11), preamble: p.readLE16(12))
    }
}

public struct DeviceStats: Sendable, Equatable {
    public var uptime: TimeInterval
    public var received: UInt32
    public var transmitted: UInt32
    public var relayed: UInt32
    public var duplicatesDropped: UInt32
    public var airtimeLastHour: TimeInterval

    public init(uptime: TimeInterval, received: UInt32, transmitted: UInt32, relayed: UInt32, duplicatesDropped: UInt32, airtimeLastHour: TimeInterval) {
        self.uptime = uptime
        self.received = received
        self.transmitted = transmitted
        self.relayed = relayed
        self.duplicatesDropped = duplicatesDropped
        self.airtimeLastHour = airtimeLastHour
    }

    public static func parse(_ p: Data) throws -> DeviceStats {
        guard p.count >= 24 else { throw HostPayloadError(description: "STATS payload is too short.") }
        return DeviceStats(uptime: TimeInterval(p.readLE32(0)), received: p.readLE32(4), transmitted: p.readLE32(8),
                           relayed: p.readLE32(12), duplicatesDropped: p.readLE32(16), airtimeLastHour: TimeInterval(p.readLE32(20)) / 1000)
    }
}

public struct Neighbor: Sendable, Equatable, Identifiable {
    public var nodeId: UInt32
    public var rssi: Int16
    public var snr: Double
    public var lastSeen: TimeInterval
    public var id: UInt32 { nodeId }

    public init(nodeId: UInt32, rssi: Int16, snr: Double, lastSeen: TimeInterval) {
        self.nodeId = nodeId
        self.rssi = rssi
        self.snr = snr
        self.lastSeen = lastSeen
    }

    public static func parseList(_ p: Data) throws -> [Neighbor] {
        guard p.count >= 1, p.count >= 1 + Int(p.byte(0)) * 9 else { throw HostPayloadError(description: "NEIGHBORS payload is too short.") }
        return (0..<Int(p.byte(0))).map { i in
            let o = 1 + i * 9
            return Neighbor(nodeId: p.readLE32(o), rssi: Int16(bitPattern: p.readLE16(o + 4)),
                            snr: Double(Int8(bitPattern: p.byte(o + 6))) / 4, lastSeen: TimeInterval(p.readLE16(o + 7)))
        }
    }
}

public struct TxResult: Sendable, Equatable {
    public var status: HostStatus
    public var airtime: TimeInterval

    public init(status: HostStatus, airtime: TimeInterval) {
        self.status = status
        self.airtime = airtime
    }

    public static func parse(_ p: Data) throws -> TxResult {
        guard p.count >= 1 else { throw HostPayloadError(description: "TX_RESULT payload is empty.") }
        let ms = p.count >= 3 ? p.readLE16(1) : 0
        return TxResult(status: HostStatus(code: p.byte(0)), airtime: TimeInterval(ms) / 1000)
    }
}

/// `RX` event: a radio packet delivered by the device, with its signal (PROTOCOL.md §3.4).
public struct ReceivedPacket: Sendable {
    public var receivedAt: Date
    public var rssi: Int16
    public var snr: Double
    public var packet: Data

    public init(receivedAt: Date, rssi: Int16, snr: Double, packet: Data) {
        self.receivedAt = receivedAt
        self.rssi = rssi
        self.snr = snr
        self.packet = packet
    }

    public static func parse(_ p: Data, at date: Date) throws -> ReceivedPacket {
        guard p.count >= 3 else { throw HostPayloadError(description: "RX payload is too short.") }
        return ReceivedPacket(receivedAt: date, rssi: Int16(bitPattern: p.readLE16(0)), snr: Double(Int8(bitPattern: p.byte(2))) / 4, packet: p.sub(from: 3))
    }
}

public struct DeviceLog: Sendable {
    public var level: UInt8
    public var text: String

    public static func parse(_ p: Data) -> DeviceLog {
        p.isEmpty ? DeviceLog(level: 1, text: "") : DeviceLog(level: p.byte(0), text: String(decoding: p.sub(from: 1), as: UTF8.self))
    }
}

public struct DeviceError: Sendable {
    public var code: HostStatus
    public var referenceSequence: UInt8

    public static func parse(_ p: Data) throws -> DeviceError {
        guard p.count >= 2 else { throw HostPayloadError(description: "ERROR payload is too short.") }
        return DeviceError(code: HostStatus(code: p.byte(0)), referenceSequence: p.byte(1))
    }
}
