import Darwin
import Foundation

/// Cancels a link that runs on a background thread. Blocking waits check it every 250 ms.
public final class LinkCancellation: @unchecked Sendable {
    private let lock = NSLock()
    private var cancelled = false
    private let parent: LinkCancellation?

    public init(parent: LinkCancellation? = nil) { self.parent = parent }

    public func cancel() { lock.withLock { cancelled = true } }

    public var isCancelled: Bool { lock.withLock { cancelled } || (parent?.isCancelled ?? false) }

    func check() throws { if isCancelled { throw CancellationError() } }
}

/// A socket call failed (`errno`).
public struct LinkNetworkError: Error, Equatable {
    public let code: Int32
    init(_ code: Int32 = errno) { self.code = code }
}

/// What `SecureChannel` reads from and writes to: one TCP connection.
protocol LinkStream: AnyObject {
    func readExactly(_ count: Int, timeout: TimeInterval) throws -> Data
    func write(_ data: Data) throws
}

/// A thin wrapper over a BSD IPv4 socket, with waits that honour a `LinkCancellation`.
/// Linking runs on its own thread, so blocking here is fine (PROTOCOL.md §7.2, §7.3).
final class LinkSocket: LinkStream {
    let fd: Int32
    private let cancellation: LinkCancellation

    private init(fd: Int32, cancellation: LinkCancellation) {
        self.fd = fd
        self.cancellation = cancellation
        setOption(SO_NOSIGPIPE)
    }

    deinit { Darwin.close(fd) }

    static func tcp(_ cancellation: LinkCancellation) throws -> LinkSocket { try make(SOCK_STREAM, IPPROTO_TCP, cancellation) }

    static func udp(_ cancellation: LinkCancellation) throws -> LinkSocket { try make(SOCK_DGRAM, IPPROTO_UDP, cancellation) }

    private static func make(_ type: Int32, _ proto: Int32, _ cancellation: LinkCancellation) throws -> LinkSocket {
        let fd = socket(AF_INET, type, proto)
        guard fd >= 0 else { throw LinkNetworkError() }
        return LinkSocket(fd: fd, cancellation: cancellation)
    }

    func setOption(_ name: Int32, _ value: Int32 = 1) {
        var value = value
        setsockopt(fd, SOL_SOCKET, name, &value, socklen_t(MemoryLayout<Int32>.size))
    }

    func bind(_ address: in_addr, port: UInt16) throws {
        var sa = Self.socketAddress(address, port)
        let result = withUnsafePointer(to: &sa) {
            $0.withMemoryRebound(to: Darwin.sockaddr.self, capacity: 1) { Darwin.bind(fd, $0, socklen_t(MemoryLayout<sockaddr_in>.size)) }
        }
        guard result == 0 else { throw LinkNetworkError() }
    }

    func listen() throws {
        guard Darwin.listen(fd, 4) == 0 else { throw LinkNetworkError() }
    }

    /// Waits for `events`. Returns `false` when `deadline` passes first; throws when cancelled.
    @discardableResult
    func wait(_ events: Int32, until deadline: Date?) throws -> Bool {
        while true {
            try cancellation.check()
            var slice: Int32 = 250
            if let deadline {
                let left = deadline.timeIntervalSinceNow * 1000
                if left <= 0 { return false }
                slice = Int32(min(250, left.rounded(.up)))
            }
            var p = pollfd(fd: fd, events: Int16(events), revents: 0)
            let ready = poll(&p, 1, slice)
            if ready > 0 { return true }
            if ready < 0, errno != EINTR { throw LinkNetworkError() }
        }
    }

    func accept() throws -> LinkSocket {
        while true {
            try wait(POLLIN, until: nil)
            let client = Darwin.accept(fd, nil, nil)
            if client >= 0 { return LinkSocket(fd: client, cancellation: cancellation) }
            if errno != EINTR, errno != EAGAIN, errno != ECONNABORTED { throw LinkNetworkError() }
        }
    }

    static func connect(to address: in_addr, port: UInt16, timeout: TimeInterval, _ cancellation: LinkCancellation) throws -> LinkSocket {
        let socket = try tcp(cancellation)
        let flags = fcntl(socket.fd, F_GETFL)
        _ = fcntl(socket.fd, F_SETFL, flags | O_NONBLOCK)
        var sa = socketAddress(address, port)
        let result = withUnsafePointer(to: &sa) {
            $0.withMemoryRebound(to: Darwin.sockaddr.self, capacity: 1) { Darwin.connect(socket.fd, $0, socklen_t(MemoryLayout<sockaddr_in>.size)) }
        }
        if result != 0 {
            guard errno == EINPROGRESS else { throw LinkNetworkError() }
            guard try socket.wait(POLLOUT, until: Date().addingTimeInterval(timeout)) else { throw LinkNetworkError(ETIMEDOUT) }
            var error: Int32 = 0
            var length = socklen_t(MemoryLayout<Int32>.size)
            getsockopt(socket.fd, SOL_SOCKET, SO_ERROR, &error, &length)
            guard error == 0 else { throw LinkNetworkError(error) }
        }
        _ = fcntl(socket.fd, F_SETFL, flags)
        return socket
    }

    func readExactly(_ count: Int, timeout: TimeInterval) throws -> Data {
        let deadline = Date().addingTimeInterval(timeout)
        var out = Data(count: count)
        var got = 0
        while got < count {
            guard try wait(POLLIN, until: deadline) else { throw LinkSessionError("The other device stopped answering.") }
            let n = out.withUnsafeMutableBytes { recv(fd, $0.baseAddress! + got, count - got, 0) }
            if n == 0 { throw LinkSessionError("The other device closed the connection.") }
            if n < 0 {
                if errno == EINTR || errno == EAGAIN { continue }
                throw LinkSessionError("The connection failed (\(errno)).")
            }
            got += n
        }
        return out
    }

    func write(_ data: Data) throws {
        var sent = 0
        while sent < data.count {
            try cancellation.check()
            let n = data.withUnsafeBytes { Darwin.send(fd, $0.baseAddress! + sent, data.count - sent, 0) }
            if n < 0 {
                if errno == EINTR || errno == EAGAIN { continue }
                throw LinkSessionError("The connection failed (\(errno)).")
            }
            sent += n
        }
    }

    /// One datagram and the address it came from, or `nil` if `deadline` passed.
    func receiveFrom(until deadline: Date?) throws -> (Data, in_addr)? {
        guard try wait(POLLIN, until: deadline) else { return nil }
        var buffer = [UInt8](repeating: 0, count: 512)
        var from = sockaddr_in()
        var length = socklen_t(MemoryLayout<sockaddr_in>.size)
        let n = withUnsafeMutablePointer(to: &from) {
            $0.withMemoryRebound(to: Darwin.sockaddr.self, capacity: 1) { recvfrom(fd, &buffer, buffer.count, 0, $0, &length) }
        }
        guard n >= 0 else {
            if errno == EINTR || errno == EAGAIN { return (Data(), in_addr()) }
            throw LinkNetworkError()
        }
        return (Data(buffer[0..<n]), from.sin_addr)
    }

    func send(_ data: Data, to address: in_addr, port: UInt16) {
        var sa = Self.socketAddress(address, port)
        _ = data.withUnsafeBytes { bytes in
            withUnsafePointer(to: &sa) {
                $0.withMemoryRebound(to: Darwin.sockaddr.self, capacity: 1) {
                    sendto(fd, bytes.baseAddress, data.count, 0, $0, socklen_t(MemoryLayout<sockaddr_in>.size))
                }
            }
        }
    }

    static func socketAddress(_ address: in_addr, _ port: UInt16) -> sockaddr_in {
        var sa = sockaddr_in()
        sa.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        sa.sin_family = sa_family_t(AF_INET)
        sa.sin_port = port.bigEndian
        sa.sin_addr = address
        return sa
    }

    /// 255.255.255.255 and the directed broadcast address of every IPv4 interface that is up.
    static func localBroadcasts() -> [in_addr] {
        var result = [in_addr(s_addr: 0xFFFF_FFFF)]
        var list: UnsafeMutablePointer<ifaddrs>?
        guard getifaddrs(&list) == 0, let first = list else { return result }
        defer { freeifaddrs(list) }
        for entry in sequence(first: first, next: { $0.pointee.ifa_next }) {
            let flags = Int32(entry.pointee.ifa_flags)
            guard flags & IFF_UP != 0, flags & IFF_LOOPBACK == 0, flags & IFF_BROADCAST != 0,
                  let addr = entry.pointee.ifa_addr, addr.pointee.sa_family == sa_family_t(AF_INET),
                  let mask = entry.pointee.ifa_netmask else { continue }
            let ip = addr.withMemoryRebound(to: sockaddr_in.self, capacity: 1) { $0.pointee.sin_addr.s_addr }
            let netmask = mask.withMemoryRebound(to: sockaddr_in.self, capacity: 1) { $0.pointee.sin_addr.s_addr }
            let broadcast = in_addr(s_addr: ip | ~netmask)
            if !result.contains(where: { $0.s_addr == broadcast.s_addr }) { result.append(broadcast) }
        }
        return result
    }
}
