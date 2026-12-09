import Foundation

/// A byte pipe to the device: USB serial or BLE (PROTOCOL.md §3.1). Both carry the same COBS frames.
public protocol ByteLink: AnyObject, Sendable {
    var name: String { get }
    /// Bytes from the device, in any chunking. Finishes (or throws) when the link closes.
    var incoming: AsyncThrowingStream<Data, Error> { get }
    /// Writes all of `data`. Calls are serialized by the link.
    func write(_ data: Data) async throws
    func close()
}

public protocol RadioTransmitter: Sendable {
    func transmit(_ packet: Data) async throws -> TxResult
}

public enum HostLinkError: Error, LocalizedError {
    case timeout(UInt8)
    case closed
    case refused(UInt8, HostStatus)
    case unsupportedProtocol(UInt8)
    case noHelloResponse

    public var errorDescription: String? {
        switch self {
        case .timeout(let c): String(format: "Sem resposta ao comando 0x%02X.", c)
        case .closed: "O link com o dispositivo está fechado."
        case .refused(let c, let s): String(format: "O dispositivo recusou o comando 0x%02X (%@).", c, String(describing: s))
        case .unsupportedProtocol(let v): "Protocolo v\(v) não suportado (esperado v0)."
        case .noHelloResponse: "O dispositivo não respondeu ao HELLO."
        }
    }
}

/// A value that is set once and awaited once, with a timeout.
final class OneShot<T: Sendable>: @unchecked Sendable {
    private let lock = NSLock()
    private var result: Result<T, Error>?
    private var continuation: CheckedContinuation<T, Error>?

    func resolve(_ value: Result<T, Error>) {
        lock.lock()
        guard result == nil else { lock.unlock(); return }
        result = value
        let c = continuation
        continuation = nil
        lock.unlock()
        c?.resume(with: value)
    }

    /// The result, if it has already arrived.
    var current: Result<T, Error>? { lock.withLock { result } }

    func wait(timeout: TimeInterval, onTimeout: @escaping @Sendable () -> Error) async throws -> T {
        let timer = Task { [weak self] in
            try? await Task.sleep(nanoseconds: UInt64(max(timeout, 0) * 1_000_000_000))
            if !Task.isCancelled { self?.resolve(.failure(onTimeout())) }
        }
        defer { timer.cancel() }
        return try await withCheckedThrowingContinuation { c in
            lock.lock()
            if let result {
                lock.unlock()
                c.resume(with: result)
            } else {
                continuation = c
                lock.unlock()
            }
        }
    }
}

/// Request/response client for the host link (PROTOCOL.md §3.3), plus the spontaneous events of §3.4.
public actor HostLinkClient: RadioTransmitter {
    public static let supportedProtocolVersion: UInt8 = 0
    private static let defaultTimeout: TimeInterval = 2
    /// `TX` answers only after the packet is on air, which can take seconds at SF12.
    private static let transmitTimeout: TimeInterval = 15

    public nonisolated let link: ByteLink
    private var reader = HostFrameReader()
    private var pending: [UInt8: (expected: UInt8, waiter: OneShot<HostFrame>)] = [:]
    private var nextSequence = 0
    private var readTask: Task<Void, Never>?
    private var disconnected = false

    private var onPacket: (@Sendable (ReceivedPacket) -> Void)?
    private var onLog: (@Sendable (DeviceLog) -> Void)?
    private var onDisconnect: (@Sendable (Error?) -> Void)?

    public init(link: ByteLink) {
        self.link = link
    }

    public func setHandlers(packet: (@Sendable (ReceivedPacket) -> Void)?, log: (@Sendable (DeviceLog) -> Void)?, disconnect: (@Sendable (Error?) -> Void)?) {
        onPacket = packet
        onLog = log
        onDisconnect = disconnect
    }

    public func start() {
        guard readTask == nil else { return }
        let stream = link.incoming
        readTask = Task { [weak self] in
            var failure: Error?
            do {
                for try await chunk in stream {
                    await self?.feed(chunk)
                }
            } catch {
                failure = error
            }
            await self?.markDisconnected(failure)
        }
    }

    public func handshake(attempts: Int = 5) async throws -> DeviceInfo {
        start()
        for _ in 0..<attempts {
            do {
                let response = try await request(HostCommand.hello, Data([Self.supportedProtocolVersion]), timeout: 0.8)
                let info = try DeviceInfo.parse(response.payload)
                guard info.protocolVersion == Self.supportedProtocolVersion else { throw HostLinkError.unsupportedProtocol(info.protocolVersion) }
                return info
            } catch HostLinkError.timeout {
                continue
            }
        }
        throw HostLinkError.noHelloResponse
    }

    public func getRadio() async throws -> RadioConfig {
        try RadioConfig.parse(try await request(HostCommand.getRadio, Data()).payload)
    }

    public func setRadio(_ config: RadioConfig) async throws { try await requestStatus(HostCommand.setRadio, config.encode()) }

    public func getStats() async throws -> DeviceStats {
        try DeviceStats.parse(try await request(HostCommand.getStats, Data()).payload)
    }

    public func getNeighbors() async throws -> [Neighbor] {
        try Neighbor.parseList(try await request(HostCommand.getNeighbors, Data()).payload)
    }

    public func setRelay(_ enabled: Bool) async throws { try await requestStatus(HostCommand.setRelay, Data([enabled ? 1 : 0])) }

    /// The first address is the user's own; the others are groups (PROTOCOL.md §3.3).
    public func setAddresses(_ addresses: [UInt32]) async throws {
        var payload = Data([UInt8(addresses.count)])
        for a in addresses { payload.appendLE(a) }
        try await requestStatus(HostCommand.setAddresses, payload)
    }

    public func transmit(_ packet: Data) async throws -> TxResult {
        precondition(packet.count <= PacketBudget.maxPacketLength)
        return try TxResult.parse(try await request(HostCommand.transmit, packet, timeout: Self.transmitTimeout).payload)
    }

    public func close() {
        link.close()
        readTask?.cancel()
        markDisconnected(nil)
    }

    private func requestStatus(_ command: UInt8, _ payload: Data) async throws {
        let response = try await request(command, payload)
        let status = response.payload.isEmpty ? HostStatus.invalidParameter : HostStatus(code: response.payload.byte(0))
        guard status == .ok else { throw HostLinkError.refused(command, status) }
    }

    private func request(_ command: UInt8, _ payload: Data, timeout: TimeInterval = defaultTimeout) async throws -> HostFrame {
        guard !disconnected else { throw HostLinkError.closed }
        start()
        nextSequence = nextSequence % 255 + 1 // 1…255; 0 is for spontaneous events
        let sequence = UInt8(nextSequence)
        let waiter = OneShot<HostFrame>()
        pending[sequence] = (command | HostCommand.responseFlag, waiter)
        defer { pending[sequence] = nil }
        try await link.write(try HostFrame(command: command, sequence: sequence, payload: payload).encode())
        return try await waiter.wait(timeout: timeout) { HostLinkError.timeout(command) }
    }

    private func feed(_ chunk: Data) {
        for result in reader.feed(chunk) {
            guard case .success(let frame) = result else { continue }
            dispatch(frame)
        }
    }

    private func dispatch(_ frame: HostFrame) {
        switch frame.command {
        case HostCommand.eventReceive:
            if let packet = try? ReceivedPacket.parse(frame.payload, at: Date()) { onPacket?(packet) }
        case HostCommand.eventLog:
            onLog?(DeviceLog.parse(frame.payload))
        case HostCommand.eventError:
            if let error = try? DeviceError.parse(frame.payload), let p = pending[error.referenceSequence] {
                p.waiter.resolve(.failure(HostLinkError.refused(p.expected & ~HostCommand.responseFlag, error.code)))
            }
        default:
            if frame.sequence != 0, let p = pending[frame.sequence], p.expected == frame.command {
                p.waiter.resolve(.success(frame))
            }
        }
    }

    private func markDisconnected(_ cause: Error?) {
        guard !disconnected else { return }
        disconnected = true
        for p in pending.values { p.waiter.resolve(.failure(HostLinkError.closed)) }
        onDisconnect?(cause)
    }
}
