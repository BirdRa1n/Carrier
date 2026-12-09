import Foundation

public enum MessageContentType: UInt8, Sendable, Codable {
    case text = 0x01, image = 0x02, groupInvite = 0x03, readReceipt = 0x04, voice = 0x05
}

public enum ImageMime: UInt8, Sendable, Codable {
    case jpeg = 1, webp = 2, avif = 3

    public var fileExtension: String {
        switch self {
        case .jpeg: "jpg"
        case .webp: "webp"
        case .avif: "avif"
        }
    }
}

/// Image content of §5.5: `mime u8`, `width u16`, `height u16`, then the file bytes.
public struct ImageContent: Sendable, Equatable {
    public static let maxDimension = 4096
    public static let headerLength = 5

    public var mime: ImageMime
    public var width: Int
    public var height: Int
    public var data: Data

    public init(mime: ImageMime, width: Int, height: Int, data: Data) {
        self.mime = mime
        self.width = width
        self.height = height
        self.data = data
    }

    public static func isValidSize(_ w: Int, _ h: Int) -> Bool { (1...maxDimension).contains(w) && (1...maxDimension).contains(h) }
}

/// Codec 2 modes allowed in voice content (PROTOCOL.md §5.5). The raw value is the Codec 2 mode number.
public enum VoiceMode: UInt8, Sendable, Codable, CaseIterable {
    case mode1200 = 5
    case mode700C = 8

    public var bytesPerFrame: Int { self == .mode1200 ? 6 : 4 }
    public static let frameMs = 40
    public static let samplesPerFrame = 320
    public static let sampleRate = 8000

    /// 1200 at SF7–SF10; 700C at SF11–SF12.
    public static func forSpreadingFactor(_ sf: UInt8) -> VoiceMode { sf >= 11 ? .mode700C : .mode1200 }
    /// 30 s, or 15 s at SF11–SF12.
    public static func maxSeconds(spreadingFactor sf: UInt8) -> Int { sf >= 11 ? 15 : 30 }
}

/// Voice content of §5.5: `codec u8` (1 = Codec 2), `mode u8`, `frame_count u16`, then the frames.
public struct VoiceContent: Sendable, Equatable {
    public static let codecCodec2: UInt8 = 1
    public static let headerLength = 4
    public static let maxFrames = 750

    public var codec: UInt8
    public var mode: VoiceMode
    public var frames: Data

    public init(codec: UInt8 = VoiceContent.codecCodec2, mode: VoiceMode, frames: Data) {
        self.codec = codec
        self.mode = mode
        self.frames = frames
    }

    public var frameCount: Int { frames.count / mode.bytesPerFrame }
    public var durationMs: Int { frameCount * VoiceMode.frameMs }

    /// Plaintext length of a voice message with `frames` frames (content type included).
    public static func contentLength(frames: Int, mode: VoiceMode) -> Int { 1 + headerLength + frames * mode.bytesPerFrame }
}

/// Decrypted content of a DATA message (PROTOCOL.md §5.5): `content_type u8` and its data.
public struct MessageContent: Sendable, Equatable {
    public var type: UInt8
    public var body: Data

    public init(type: UInt8, body: Data) {
        self.type = type
        self.body = body
    }

    public static func text(_ text: String) -> MessageContent { MessageContent(type: MessageContentType.text.rawValue, body: Data(text.utf8)) }

    public static func image(_ image: ImageContent) throws -> MessageContent {
        guard ImageContent.isValidSize(image.width, image.height) else { throw HostPayloadError(description: "Unsupported image size.") }
        var body = Data([image.mime.rawValue])
        body.appendLE(UInt16(image.width))
        body.appendLE(UInt16(image.height))
        body.append(image.data)
        return MessageContent(type: MessageContentType.image.rawValue, body: body)
    }

    public static func voice(_ voice: VoiceContent) throws -> MessageContent {
        let count = voice.frameCount
        guard voice.codec == VoiceContent.codecCodec2, (1...VoiceContent.maxFrames).contains(count),
              voice.frames.count == count * voice.mode.bytesPerFrame else { throw HostPayloadError(description: "Invalid voice content.") }
        var body = Data([voice.codec, voice.mode.rawValue])
        body.appendLE(UInt16(count))
        body.append(voice.frames)
        return MessageContent(type: MessageContentType.voice.rawValue, body: body)
    }

    /// `nil` when the codec or mode is unknown or the length does not match `frame_count`.
    public var voice: VoiceContent? {
        guard type == MessageContentType.voice.rawValue, body.count > VoiceContent.headerLength,
              body.byte(0) == VoiceContent.codecCodec2, let mode = VoiceMode(rawValue: body.byte(1)) else { return nil }
        let count = Int(body.readLE16(2))
        guard count > 0, body.count == VoiceContent.headerLength + count * mode.bytesPerFrame else { return nil }
        return VoiceContent(mode: mode, frames: body.sub(from: VoiceContent.headerLength))
    }

    public var text: String? { type == MessageContentType.text.rawValue ? String(decoding: body, as: UTF8.self) : nil }

    public var image: ImageContent? {
        guard type == MessageContentType.image.rawValue, body.count > ImageContent.headerLength,
              let mime = ImageMime(rawValue: body.byte(0)) else { return nil }
        let w = Int(body.readLE16(1))
        let h = Int(body.readLE16(3))
        guard ImageContent.isValidSize(w, h) else { return nil }
        return ImageContent(mime: mime, width: w, height: h, data: body.sub(from: ImageContent.headerLength))
    }

    public func encode() -> Data { Data([type]) + body }

    public static func decode(_ plaintext: Data) -> MessageContent? {
        plaintext.isEmpty ? nil : MessageContent(type: plaintext.byte(0), body: plaintext.sub(from: 1))
    }
}

/// Decrypted ACK (PROTOCOL.md §5.6, §5.7).
public struct AckPayload: Sendable, Equatable {
    public static let statusComplete: UInt8 = 0
    public static let statusPartial: UInt8 = 1
    public static let statusStreamNeed: UInt8 = 2

    public var ackedMessageId: UInt32
    public var status: UInt8
    public var data: Data

    public static func complete(_ id: UInt32) -> AckPayload { AckPayload(ackedMessageId: id, status: statusComplete, data: Data()) }
    public static func partial(_ id: UInt32, bitmap: Data) -> AckPayload { AckPayload(ackedMessageId: id, status: statusPartial, data: bitmap) }
    public static func streamNeed(_ id: UInt32, need: Data) -> AckPayload { AckPayload(ackedMessageId: id, status: statusStreamNeed, data: need) }

    public var isComplete: Bool { status == Self.statusComplete }
    public var need: Data { status == Self.statusStreamNeed ? data : Data() }

    /// Fragment `i` is bit `1 << (i % 8)` of byte `i / 8`.
    public static func bitmap(_ received: [Bool]) -> Data {
        var bytes = [UInt8](repeating: 0, count: (received.count + 7) / 8)
        for (i, got) in received.enumerated() where got { bytes[i / 8] |= UInt8(1 << (i % 8)) }
        return Data(bytes)
    }

    public func hasFragment(_ index: Int) -> Bool {
        isComplete || (status == Self.statusPartial && index / 8 < data.count && (data.byte(index / 8) & UInt8(1 << (index % 8))) != 0)
    }

    public func encode() -> Data {
        var d = Data()
        d.appendLE(ackedMessageId)
        d.append(status)
        if !isComplete { d.append(data) }
        return d
    }

    public static func decode(_ p: Data) -> AckPayload? {
        guard p.count >= 5, p.byte(4) <= statusStreamNeed else { return nil }
        let id = p.readLE32(0)
        switch p.byte(4) {
        case statusComplete: return .complete(id)
        case statusPartial: return .partial(id, bitmap: p.sub(from: 5))
        default: return p.count > 5 ? .streamNeed(id, need: p.sub(from: 5)) : nil
        }
    }
}
