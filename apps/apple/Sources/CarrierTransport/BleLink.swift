import CarrierCore
@preconcurrency import CoreBluetooth
import Foundation

/// The Carrier GATT service (PROTOCOL.md §3.1). BLE carries the same COBS frames as the serial link.
public enum CarrierGatt {
    public static let service = CBUUID(string: "264f7996-024e-435b-8627-302907c86e2a")
    /// App writes, without response.
    public static let rx = CBUUID(string: "cf05f6f3-8890-4985-b400-c980ed9f8ffb")
    /// Device notifies.
    public static let tx = CBUUID(string: "32ca8eb7-5f9c-4e0f-bd21-2814293b4520")
}

/// A Carrier device seen while scanning.
public struct BleDeviceInfo: Identifiable, Hashable, Sendable {
    public var id: UUID
    public var name: String
    public var rssi: Int
}

public enum BleError: Error, LocalizedError {
    case unavailable(String)
    case notFound
    case connectFailed(String)
    case serviceMissing
    case disconnected

    public var errorDescription: String? {
        switch self {
        case .unavailable(let why): why
        case .notFound: "O dispositivo Bluetooth não foi encontrado. Ele está ligado e por perto?"
        case .connectFailed(let why): "Não foi possível conectar por Bluetooth: \(why)"
        case .serviceMissing: "O dispositivo não tem o serviço Carrier. O firmware está atualizado?"
        case .disconnected: "A conexão Bluetooth caiu."
        }
    }
}

/// Owns the `CBCentralManager`: scans for Carrier devices and opens links to them.
/// All CoreBluetooth work happens on one private queue.
public final class BleCentral: NSObject, CBCentralManagerDelegate, @unchecked Sendable {
    private let queue = DispatchQueue(label: "carrier.ble")
    private lazy var central = CBCentralManager(delegate: self, queue: queue, options: [CBCentralManagerOptionShowPowerAlertKey: true])
    private var wantScan = false
    private var discovered: [UUID: CBPeripheral] = [:]
    private var connecting: [UUID: CheckedContinuation<Void, Error>] = [:]
    private var links: [UUID: BleLink] = [:]

    /// Called on the BLE queue for every advertisement of a Carrier device.
    public var onDiscover: (@Sendable (BleDeviceInfo) -> Void)?
    /// `nil` when Bluetooth is usable, otherwise why not, in Portuguese.
    public var onAvailability: (@Sendable (String?) -> Void)?

    public override init() {
        super.init()
        queue.async { _ = self.central }
    }

    public func startScan() {
        queue.async { [self] in
            wantScan = true
            if central.state == .poweredOn { scan() }
        }
    }

    public func stopScan() {
        queue.async { [self] in
            wantScan = false
            if central.state == .poweredOn { central.stopScan() }
        }
    }

    private func scan() {
        central.scanForPeripherals(withServices: [CarrierGatt.service], options: [CBCentralManagerScanOptionAllowDuplicatesKey: true])
    }

    /// Connects, discovers the service and subscribes to TX.
    public func connect(_ id: UUID, timeout: TimeInterval = 12) async throws -> BleLink {
        // Right after launch the manager is still `.unknown`; give it a few seconds to settle, so
        // reconnecting to the last device at startup does not fail.
        for _ in 0..<40 {
            let state = try await onQueue { [self] in central.state }
            if state != .unknown && state != .resetting { break }
            try? await Task.sleep(nanoseconds: 100_000_000)
        }
        let peripheral: CBPeripheral = try await onQueue { [self] in
            guard central.state == .poweredOn else { throw BleError.unavailable(Self.describe(central.state) ?? "Bluetooth indisponível.") }
            if let p = discovered[id] ?? central.retrievePeripherals(withIdentifiers: [id]).first { return p }
            throw BleError.notFound
        }
        let timer = Task { [self] in
            try? await Task.sleep(nanoseconds: UInt64(timeout * 1_000_000_000))
            if !Task.isCancelled { queue.async { self.failConnect(id, BleError.connectFailed("tempo esgotado.")) } }
        }
        defer { timer.cancel() }
        do {
            try await withCheckedThrowingContinuation { (c: CheckedContinuation<Void, Error>) in
                queue.async { [self] in
                    connecting[id] = c
                    central.connect(peripheral)
                }
            }
            let link = BleLink(peripheral: peripheral, central: self)
            queue.sync { links[id] = link }
            try await link.prepare()
            return link
        } catch {
            queue.async { [self] in central.cancelPeripheralConnection(peripheral) }
            throw error
        }
    }

    func cancel(_ peripheral: CBPeripheral) {
        queue.async { [self] in central.cancelPeripheralConnection(peripheral) }
    }

    var bleQueue: DispatchQueue { queue }

    private func onQueue<T>(_ body: @escaping () throws -> T) async throws -> T {
        try await withCheckedThrowingContinuation { c in queue.async { c.resume(with: Result { try body() }) } }
    }

    private func failConnect(_ id: UUID, _ error: Error) {
        connecting.removeValue(forKey: id)?.resume(throwing: error)
    }

    private static func describe(_ state: CBManagerState) -> String? {
        switch state {
        case .poweredOn: nil
        case .poweredOff: "O Bluetooth está desligado."
        #if os(iOS)
        case .unauthorized: "O Carrier não tem permissão para usar o Bluetooth. Libere em Ajustes › Carrier › Bluetooth."
        case .unsupported: "Este aparelho não tem Bluetooth LE."
        #else
        case .unauthorized: "O Carrier não tem permissão para usar o Bluetooth. Libere em Ajustes do Sistema › Privacidade e Segurança › Bluetooth."
        case .unsupported: "Este Mac não tem Bluetooth LE."
        #endif
        default: "O Bluetooth está iniciando…"
        }
    }

    // MARK: CBCentralManagerDelegate

    public func centralManagerDidUpdateState(_ central: CBCentralManager) {
        onAvailability?(Self.describe(central.state))
        if central.state == .poweredOn, wantScan { scan() }
    }

    public func centralManager(_ central: CBCentralManager, didDiscover peripheral: CBPeripheral, advertisementData: [String: Any], rssi: NSNumber) {
        discovered[peripheral.identifier] = peripheral
        let name = advertisementData[CBAdvertisementDataLocalNameKey] as? String ?? peripheral.name ?? "Carrier"
        onDiscover?(BleDeviceInfo(id: peripheral.identifier, name: name, rssi: rssi.intValue))
    }

    public func centralManager(_ central: CBCentralManager, didConnect peripheral: CBPeripheral) {
        connecting.removeValue(forKey: peripheral.identifier)?.resume()
    }

    public func centralManager(_ central: CBCentralManager, didFailToConnect peripheral: CBPeripheral, error: Error?) {
        failConnect(peripheral.identifier, BleError.connectFailed(error?.localizedDescription ?? "erro desconhecido."))
    }

    public func centralManager(_ central: CBCentralManager, didDisconnectPeripheral peripheral: CBPeripheral, error: Error?) {
        failConnect(peripheral.identifier, BleError.disconnected)
        links.removeValue(forKey: peripheral.identifier)?.didDisconnect(error)
    }
}

/// A connected Carrier device over BLE: writes go to RX, notifications from TX feed `incoming`.
public final class BleLink: NSObject, ByteLink, CBPeripheralDelegate, @unchecked Sendable {
    public let name: String
    public let incoming: AsyncThrowingStream<Data, Error>
    private let continuation: AsyncThrowingStream<Data, Error>.Continuation
    private let peripheral: CBPeripheral
    private weak var central: BleCentral?
    private let queue: DispatchQueue
    private var rx: CBCharacteristic?
    private var ready: CheckedContinuation<Void, Error>?
    private var canWrite: CheckedContinuation<Void, Never>?
    private var writing = false
    private var writeQueue: [CheckedContinuation<Void, Never>] = []
    private var closed = false

    init(peripheral: CBPeripheral, central: BleCentral) {
        self.peripheral = peripheral
        self.central = central
        queue = central.bleQueue
        name = peripheral.name ?? "Carrier BLE"
        (incoming, continuation) = AsyncThrowingStream.makeStream()
        super.init()
    }

    public var identifier: UUID { peripheral.identifier }

    func prepare() async throws {
        try await withCheckedThrowingContinuation { (c: CheckedContinuation<Void, Error>) in
            queue.async { [self] in
                ready = c
                peripheral.delegate = self
                peripheral.discoverServices([CarrierGatt.service])
            }
        }
    }

    private func finishPrepare(_ error: Error?) {
        guard let c = ready else { return }
        ready = nil
        if let error { c.resume(throwing: error) } else { c.resume() }
    }

    public func write(_ data: Data) async throws {
        // One frame at a time, so chunks of two frames never interleave.
        await acquire()
        defer { queue.async { [self] in release() } }
        var offset = 0
        while offset < data.count {
            let chunk: Data? = await withCheckedContinuation { c in
                queue.async { [self] in
                    guard !closed, let rx else { return c.resume(returning: nil) }
                    let size = max(20, peripheral.maximumWriteValueLength(for: .withoutResponse))
                    let piece = Data(data.dropFirst(offset).prefix(size))
                    if peripheral.canSendWriteWithoutResponse {
                        peripheral.writeValue(piece, for: rx, type: .withoutResponse)
                        c.resume(returning: piece)
                    } else {
                        c.resume(returning: Data())
                    }
                }
            }
            guard let chunk else { throw BleError.disconnected }
            if chunk.isEmpty {
                await withCheckedContinuation { (c: CheckedContinuation<Void, Never>) in
                    queue.async { [self] in
                        if peripheral.canSendWriteWithoutResponse || closed { c.resume() } else { canWrite = c }
                    }
                }
            }
            offset += chunk.count
        }
    }

    private func acquire() async {
        await withCheckedContinuation { (c: CheckedContinuation<Void, Never>) in
            queue.async { [self] in
                if writing { writeQueue.append(c) } else { writing = true; c.resume() }
            }
        }
    }

    private func release() {
        if writeQueue.isEmpty { writing = false } else { writeQueue.removeFirst().resume() }
    }

    public func close() {
        queue.async { [self] in
            guard !closed else { return }
            central?.cancel(peripheral)
            didDisconnect(nil)
        }
    }

    func didDisconnect(_ error: Error?) {
        guard !closed else { return }
        closed = true
        finishPrepare(BleError.disconnected)
        canWrite?.resume()
        canWrite = nil
        continuation.finish(throwing: error.map { _ in BleError.disconnected })
    }

    // MARK: CBPeripheralDelegate

    public func peripheral(_ peripheral: CBPeripheral, didDiscoverServices error: Error?) {
        guard let service = peripheral.services?.first(where: { $0.uuid == CarrierGatt.service }) else { return finishPrepare(BleError.serviceMissing) }
        peripheral.discoverCharacteristics([CarrierGatt.rx, CarrierGatt.tx], for: service)
    }

    public func peripheral(_ peripheral: CBPeripheral, didDiscoverCharacteristicsFor service: CBService, error: Error?) {
        let characteristics = service.characteristics ?? []
        guard let rx = characteristics.first(where: { $0.uuid == CarrierGatt.rx }),
              let tx = characteristics.first(where: { $0.uuid == CarrierGatt.tx }) else { return finishPrepare(BleError.serviceMissing) }
        self.rx = rx
        peripheral.setNotifyValue(true, for: tx)
    }

    public func peripheral(_ peripheral: CBPeripheral, didUpdateNotificationStateFor characteristic: CBCharacteristic, error: Error?) {
        guard characteristic.uuid == CarrierGatt.tx else { return }
        finishPrepare(error.map { BleError.connectFailed($0.localizedDescription) })
    }

    public func peripheral(_ peripheral: CBPeripheral, didUpdateValueFor characteristic: CBCharacteristic, error: Error?) {
        guard characteristic.uuid == CarrierGatt.tx, let value = characteristic.value, !value.isEmpty else { return }
        continuation.yield(value)
    }

    public func peripheralIsReady(toSendWriteWithoutResponse peripheral: CBPeripheral) {
        canWrite?.resume()
        canWrite = nil
    }
}
