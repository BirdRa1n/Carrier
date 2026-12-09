import Darwin
import Foundation

/// Linking stopped for a reason the user should see (as opposed to a stranger's failed attempt).
public enum LinkFailure: Error, Equatable {
    case refused(LinkRefusal)
    /// The port derived from this code is taken on this device: make a new code.
    case portInUse
}

/// What the linked device shares. Called on the link's background thread.
public protocol LinkSource: AnyObject, Sendable {
    var deviceName: String { get }

    /// The lowest device index never used by this identity, or `nil` if all 8 are taken.
    func freeDeviceIndex() -> Int?

    /// The private keys, the sync key (created if missing) and the given index. The index must be
    /// recorded as taken before this returns (PROTOCOL.md §7.4).
    func createIdentity(deviceIndex: Int) throws -> LinkIdentity

    func createSnapshot() -> LinkSnapshot

    /// The bytes of a media file named in the snapshot, or `nil` if it is gone.
    func readMedia(_ file: String) -> Data?
}

/// Everything the new device received, handed to the app to store before LINKED is sent.
public struct LinkPackage: Sendable {
    public let fromDevice: String
    public let identity: LinkIdentity
    public let snapshot: LinkSnapshot
    public let media: [String: Data]
}

/// The device that was linked, as the linked device records it.
public struct LinkedDevice: Sendable, Equatable {
    public let deviceIndex: Int
    public let name: String
}

/// Where announcements go and which address to listen on. Tests use the loopback address.
public struct LinkNetwork: Sendable {
    /// Every local IPv4 network.
    public static let localNetworks = LinkNetwork(announceTo: nil, listenAddress: 0)
    public static let loopback = LinkNetwork(announceTo: [loopbackAddress], listenAddress: loopbackAddress)

    private static let loopbackAddress = UInt32(0x7F00_0001).bigEndian

    /// Broadcast addresses in network byte order; `nil` means every local IPv4 network.
    var announceTo: [UInt32]?
    /// Network byte order.
    var listenAddress: UInt32
    public var announceInterval: TimeInterval = 2

    var broadcastAddresses: [in_addr] { announceTo.map { $0.map { in_addr(s_addr: $0) } } ?? LinkSocket.localBroadcasts() }
}

/// Both sides of device linking over the local network (PROTOCOL.md §7). Each call runs on a
/// thread of its own and stops when the calling task is cancelled.
public enum DeviceLinker {
    /// The linked device: listens and announces until a new device that knows the code links, the
    /// task is cancelled (the code expired) or an authenticated device refuses. Connections from
    /// anyone without the code are dropped silently and do not use up the code.
    public static func offer(secret: LinkSecret, source: LinkSource, network: LinkNetwork = .localNetworks) async throws -> LinkedDevice {
        try await runDetached { cancellation in try offer(secret: secret, source: source, network: network, cancellation: cancellation) }
    }

    /// The new device: waits for the linked device's announcement, connects and receives the
    /// identity, contacts and history. `store` must persist everything; LINKED is sent only after
    /// it returns. It runs on the link's thread.
    public static func join(secret: LinkSecret, deviceName: String, network: LinkNetwork = .localNetworks,
                            store: @escaping @Sendable (LinkPackage) throws -> Void) async throws -> LinkPackage {
        try await runDetached { cancellation in
            try join(secret: secret, deviceName: deviceName, network: network, cancellation: cancellation, store: store)
        }
    }

    // MARK: Linked device

    static func offer(secret: LinkSecret, source: LinkSource, network: LinkNetwork, cancellation: LinkCancellation) throws -> LinkedDevice {
        let listener = try LinkSocket.tcp(cancellation)
        listener.setOption(SO_REUSEADDR)
        do {
            try listener.bind(in_addr(s_addr: network.listenAddress), port: secret.port)
            try listener.listen()
        } catch {
            throw LinkFailure.portInUse
        }

        let announcing = LinkCancellation(parent: cancellation)
        let announcer = Thread { announce(secret: secret, network: network, cancellation: announcing) }
        announcer.start()
        defer { announcing.cancel() }

        while true {
            let client = try listener.accept()
            let channel: SecureChannel
            let hello: Data
            do {
                channel = try SecureChannel.respond(client, secret: secret)
                hello = try channel.receive()
            } catch is LinkSessionError {
                continue // Not someone with the code: drop it and keep waiting.
            } catch is LinkNetworkError {
                continue
            }
            announcing.cancel()
            return try give(channel, hello: hello, source: source)
        }
    }

    private static func announce(secret: LinkSecret, network: LinkNetwork, cancellation: LinkCancellation) {
        guard let socket = try? LinkSocket.udp(cancellation) else { return }
        socket.setOption(SO_BROADCAST)
        while !cancellation.isCancelled {
            let announcement = secret.createAnnouncement()
            // An interface without a route fails on its own; the others may still work.
            for address in network.broadcastAddresses { socket.send(announcement, to: address, port: secret.port) }
            let wake = Date().addingTimeInterval(network.announceInterval)
            while !cancellation.isCancelled, Date() < wake { Thread.sleep(forTimeInterval: 0.05) }
        }
    }

    private static func give(_ channel: SecureChannel, hello: Data, source: LinkSource) throws -> LinkedDevice {
        let (version, role, name) = try LinkMessages.readHello(hello)
        guard version == LinkMessages.version, role == .newDevice else {
            try channel.send(LinkMessages.refused(.wrongRoleOrVersion))
            throw LinkFailure.refused(.wrongRoleOrVersion)
        }
        try channel.send(LinkMessages.hello(.linkedDevice, name: source.deviceName))

        guard let index = source.freeDeviceIndex() else {
            try channel.send(LinkMessages.refused(.noFreeDeviceIndex))
            throw LinkFailure.refused(.noFreeDeviceIndex)
        }
        try channel.send(LinkMessages.identity(try source.createIdentity(deviceIndex: index)))

        let snapshot = source.createSnapshot()
        try channel.send(LinkMessages.snapshot(snapshot))
        for file in snapshot.mediaFiles {
            if let bytes = source.readMedia(file), bytes.count <= SecureChannel.maxPlaintext - 300 {
                try channel.send(LinkMessages.media(file, bytes))
            }
        }
        try channel.send(LinkMessages.done())

        // The new device stores the whole history before it answers, which may take a while.
        let reply = try channel.receive(timeout: 5 * 60)
        switch try LinkMessages.type(of: reply) {
        case .linked: return LinkedDevice(deviceIndex: index, name: name)
        case .refused: throw LinkFailure.refused(try LinkMessages.readRefused(reply))
        default: throw LinkSessionError("Unexpected reply.")
        }
    }

    // MARK: New device

    static func join(secret: LinkSecret, deviceName: String, network: LinkNetwork, cancellation: LinkCancellation,
                     store: (LinkPackage) throws -> Void) throws -> LinkPackage {
        let udp = try LinkSocket.udp(cancellation)
        udp.setOption(SO_REUSEADDR)
        udp.setOption(SO_REUSEPORT)
        try udp.bind(in_addr(s_addr: network.listenAddress), port: secret.port)

        while true {
            guard let datagram = try udp.receiveFrom(until: nil), secret.isAnnouncement(datagram.0) else { continue }
            let client: LinkSocket
            do {
                client = try LinkSocket.connect(to: datagram.1, port: secret.port, timeout: 5, cancellation)
            } catch is LinkNetworkError {
                continue // A stale or replayed announcement; wait for the next one.
            }
            let channel = try SecureChannel.initiate(client, secret: secret)
            return try receive(channel, deviceName: deviceName, store: store)
        }
    }

    private static func receive(_ channel: SecureChannel, deviceName: String, store: (LinkPackage) throws -> Void) throws -> LinkPackage {
        try channel.send(LinkMessages.hello(.newDevice, name: deviceName))

        var message = try channel.receive()
        if try LinkMessages.type(of: message) == .refused { throw LinkFailure.refused(try LinkMessages.readRefused(message)) }
        let (version, role, fromDevice) = try LinkMessages.readHello(message)
        guard version == LinkMessages.version, role == .linkedDevice else {
            try channel.send(LinkMessages.refused(.wrongRoleOrVersion))
            throw LinkFailure.refused(.wrongRoleOrVersion)
        }

        message = try channel.receive()
        if try LinkMessages.type(of: message) == .refused { throw LinkFailure.refused(try LinkMessages.readRefused(message)) }
        let identity = try LinkMessages.readIdentity(message)
        let snapshot = try LinkMessages.readSnapshot(try channel.receive())

        let wanted = Set(snapshot.mediaFiles)
        var media: [String: Data] = [:]
        while true {
            message = try channel.receive()
            if try LinkMessages.type(of: message) == .done { break }
            let (file, bytes) = try LinkMessages.readMedia(message)
            if wanted.contains(file) { media[file] = bytes }
        }

        let package = LinkPackage(fromDevice: fromDevice, identity: identity, snapshot: snapshot, media: media)
        try store(package)
        try channel.send(LinkMessages.linked())
        return package
    }

    // MARK: Threads

    /// Runs blocking socket work on a thread of its own; cancelling the task cancels the work.
    private static func runDetached<T: Sendable>(_ work: @escaping @Sendable (LinkCancellation) throws -> T) async throws -> T {
        let cancellation = LinkCancellation()
        return try await withTaskCancellationHandler {
            try await withCheckedThrowingContinuation { continuation in
                let thread = Thread {
                    do { continuation.resume(returning: try work(cancellation)) } catch { continuation.resume(throwing: error) }
                }
                thread.name = "Carrier device link"
                thread.start()
            }
        } onCancel: {
            cancellation.cancel()
        }
    }
}
