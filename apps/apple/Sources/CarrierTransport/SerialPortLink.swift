#if os(macOS)
import CarrierCore
import Darwin
import Foundation
import IOKit
import IOKit.serial

/// A USB serial port (`/dev/cu.*`) at 115200 8N1, raw (PROTOCOL.md §3.1).
public final class SerialPortLink: ByteLink, @unchecked Sendable {
    // _IO/_IOW macros are not imported into Swift.
    private static let tiocexcl: UInt = 0x2000_740D // _IO('t', 13)
    private static let tiocmbic: UInt = 0x8004_746B // _IOW('t', 107, int)
    private static let tiocmDtr: CInt = 0x002
    private static let tiocmRts: CInt = 0x004

    public let name: String
    public let incoming: AsyncThrowingStream<Data, Error>
    private let continuation: AsyncThrowingStream<Data, Error>.Continuation
    private let fd: CInt
    private let queue = DispatchQueue(label: "carrier.serial")
    private var source: DispatchSourceRead?
    private var closed = false

    public init(path: String, displayName: String? = nil) throws {
        fd = open(path, O_RDWR | O_NOCTTY | O_NONBLOCK)
        guard fd >= 0 else { throw SerialPortError.open(path, errno) }
        name = displayName ?? path
        (incoming, continuation) = AsyncThrowingStream.makeStream()
        do {
            try configure()
        } catch {
            Darwin.close(fd)
            throw error
        }
        let source = DispatchSource.makeReadSource(fileDescriptor: fd, queue: queue)
        source.setEventHandler { [weak self] in self?.readAvailable() }
        source.setCancelHandler { [fd] in Darwin.close(fd) }
        self.source = source
        source.resume()
    }

    private func configure() throws {
        // Only one program at a time may use the port.
        _ = ioctl(fd, Self.tiocexcl)
        var options = termios()
        guard tcgetattr(fd, &options) == 0 else { throw SerialPortError.configure(errno) }
        cfmakeraw(&options)
        cfsetspeed(&options, speed_t(B115200))
        options.c_cflag |= tcflag_t(CS8 | CLOCAL | CREAD)
        options.c_cflag &= ~tcflag_t(PARENB | CSTOPB | CRTSCTS | HUPCL)
        options.c_iflag &= ~tcflag_t(IXON | IXOFF | IXANY)
        guard tcsetattr(fd, TCSANOW, &options) == 0 else { throw SerialPortError.configure(errno) }
        // DTR/RTS off: on most ESP boards they drive EN/IO0, and holding them resets the chip.
        var bits = Self.tiocmDtr | Self.tiocmRts
        _ = ioctl(fd, Self.tiocmbic, &bits)
        tcflush(fd, TCIOFLUSH)
    }

    private func readAvailable() {
        var buffer = [UInt8](repeating: 0, count: 1024)
        let count = read(fd, &buffer, buffer.count)
        if count > 0 {
            continuation.yield(Data(buffer[0..<count]))
        } else if count == 0 || (errno != EAGAIN && errno != EINTR) {
            // Unplugged: the port reads EOF or ENXIO.
            finish(count == 0 ? nil : SerialPortError.unplugged)
        }
    }

    public func write(_ data: Data) async throws {
        try await withCheckedThrowingContinuation { (c: CheckedContinuation<Void, Error>) in
            queue.async { [self] in
                guard !closed else { return c.resume(throwing: HostLinkError.closed) }
                var offset = 0
                let bytes = [UInt8](data)
                while offset < bytes.count {
                    let n = bytes.withUnsafeBufferPointer { Darwin.write(fd, $0.baseAddress! + offset, bytes.count - offset) }
                    if n > 0 {
                        offset += n
                    } else if errno == EAGAIN || errno == EINTR {
                        var pfd = pollfd(fd: fd, events: Int16(POLLOUT), revents: 0)
                        _ = poll(&pfd, 1, 200)
                    } else {
                        return c.resume(throwing: SerialPortError.unplugged)
                    }
                }
                c.resume()
            }
        }
    }

    public func close() {
        queue.async { [self] in finish(nil) }
    }

    private func finish(_ error: Error?) {
        guard !closed else { return }
        closed = true
        source?.cancel()
        continuation.finish(throwing: error)
    }
}

public enum SerialPortError: Error, LocalizedError {
    case open(String, CInt)
    case configure(CInt)
    case unplugged

    public var errorDescription: String? {
        switch self {
        case .open(let path, let code) where code == EBUSY:
            "A porta \(path) está em uso. Feche o monitor serial (PlatformIO, Arduino IDE) e tente de novo."
        case .open(let path, let code): "Não foi possível abrir \(path): \(String(cString: strerror(code)))."
        case .configure(let code): "Não foi possível configurar a porta: \(String(cString: strerror(code)))."
        case .unplugged: "O dispositivo foi desconectado."
        }
    }
}

/// A serial port found on this Mac.
public struct SerialPortInfo: Identifiable, Hashable, Sendable {
    public var path: String
    /// USB product name when known, such as "USB Serial" (CH340) or "CP2102 USB to UART Bridge Controller".
    public var product: String?
    public var id: String { path }

    public var displayName: String { product.map { "\($0) (\(path))" } ?? path }

    /// CH340, CP210x and FTDI adapters, the usual chips on ESP boards.
    public var isLikelyEsp: Bool {
        let p = path.lowercased()
        return ["usbserial", "wchusbserial", "slab_usbtouart", "usbmodem"].contains { p.contains($0) }
    }
}

public enum SerialPortCatalog {
    /// Callout devices (`/dev/cu.*`), likely ESP adapters first. Bluetooth and debug ports are left out.
    public static func ports() -> [SerialPortInfo] {
        var result: [SerialPortInfo] = []
        let matching = IOServiceMatching(kIOSerialBSDServiceValue)
        var iterator: io_iterator_t = 0
        guard IOServiceGetMatchingServices(kIOMainPortDefault, matching, &iterator) == KERN_SUCCESS else { return [] }
        defer { IOObjectRelease(iterator) }
        while case let service = IOIteratorNext(iterator), service != 0 {
            defer { IOObjectRelease(service) }
            guard let path = IORegistryEntryCreateCFProperty(service, kIOCalloutDeviceKey as CFString, kCFAllocatorDefault, 0)?
                .takeRetainedValue() as? String else { continue }
            if path.contains("Bluetooth") || path.contains("debug-console") { continue }
            let product = IORegistryEntrySearchCFProperty(service, kIOServicePlane, "USB Product Name" as CFString, kCFAllocatorDefault,
                                                          IOOptionBits(kIORegistryIterateRecursively | kIORegistryIterateParents)) as? String
            result.append(SerialPortInfo(path: path, product: product))
        }
        return result.sorted { ($0.isLikelyEsp ? 0 : 1, $0.path) < ($1.isLikelyEsp ? 0 : 1, $1.path) }
    }
}
#endif
