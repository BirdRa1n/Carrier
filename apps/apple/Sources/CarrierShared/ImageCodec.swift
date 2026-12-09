import CarrierCore
import CoreGraphics
import Foundation
import ImageIO
import UniformTypeIdentifiers

/// Re-encodes photos from their pixels, without metadata (PROTOCOL.md §5.5, docs/SECURITY.md).
enum ImageCodec {
    static let avif = UTType("public.avif") ?? UTType(importedAs: "public.avif")

    enum Quality: String, CaseIterable, Identifiable {
        case guaranteed, hd720, fullHd
        var id: String { rawValue }

        var title: String {
            switch self {
            case .guaranteed: "Garantida"
            case .hd720: "HD 720p"
            case .fullHd: "Full HD"
            }
        }

        var detail: String {
            switch self {
            case .guaranteed: "JPEG pequeno, entrega confirmada"
            case .hd720, .fullHd: "AVIF em camadas, com prévia"
            }
        }

        /// Longest side and byte target of the top layer.
        var limits: (side: Int, bytes: Int) {
            switch self {
            case .guaranteed: (192, 3_000)
            case .hd720: (1280, 17_000)
            case .fullHd: (1920, 31_000)
            }
        }
    }

    struct Prepared {
        var quality: Quality
        /// One layer for JPEG; preview + HD for AVIF.
        var layers: [ImageContent]
        var packets: Int
        var airtime: TimeInterval
        var top: ImageContent { layers[layers.count - 1] }
    }

    static var canWriteAvif: Bool {
        ((CGImageDestinationCopyTypeIdentifiers() as NSArray) as? [String] ?? []).contains(avif.identifier)
    }

    static func load(_ url: URL) -> CGImage? {
        guard let source = CGImageSourceCreateWithURL(url as CFURL, nil) else { return nil }
        return thumbnail(source)
    }

    /// A photo picked from the library (iOS), as raw file bytes.
    static func load(data: Data) -> CGImage? {
        guard let source = CGImageSourceCreateWithData(data as CFData, nil) else { return nil }
        return thumbnail(source)
    }

    private static func thumbnail(_ source: CGImageSource) -> CGImage? {
        // Applies the EXIF orientation, then the pixels are all we keep.
        let options: [CFString: Any] = [kCGImageSourceCreateThumbnailFromImageAlways: true, kCGImageSourceCreateThumbnailWithTransform: true,
                                        kCGImageSourceThumbnailMaxPixelSize: 4096]
        return CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary)
    }

    static func prepare(_ image: CGImage, quality: Quality, radio: RadioConfig) -> Prepared? {
        let layers: [ImageContent]
        switch quality {
        case .guaranteed:
            guard let top = encode(image, type: .jpeg, mime: .jpeg, limits: quality.limits) else { return nil }
            layers = [top]
        case .hd720, .fullHd:
            guard canWriteAvif,
                  let preview = encode(image, type: avif, mime: .avif, limits: (320, 2_000)),
                  let top = encode(image, type: avif, mime: .avif, limits: quality.limits) else { return nil }
            layers = [preview, top]
        }
        let packets: Int
        if layers.count == 1 {
            packets = PacketBudget.packetsFor(1 + ImageContent.headerLength + layers[0].data.count)
        } else {
            // Source symbols plus repair (§5.7: 50 % for the preview, 25 % for HD).
            packets = zip(layers, [0.5, 0.25]).reduce(0) { sum, pair in
                let k = CauchyCode.sourceCount(1 + ImageContent.headerLength + pair.0.data.count)
                return sum + k + Int((Double(k) * pair.1).rounded(.up))
            }
        }
        let airtime = Double(packets) * LoRaAirtime.estimate(radio, payloadLength: PacketBudget.maxPacketLength)
        return Prepared(quality: quality, layers: layers, packets: packets, airtime: airtime)
    }

    /// Scales to the longest side, then lowers the quality (and the size) until it fits the byte target.
    private static func encode(_ image: CGImage, type: UTType, mime: ImageMime, limits: (side: Int, bytes: Int)) -> ImageContent? {
        var side = min(limits.side, max(image.width, image.height))
        for _ in 0..<8 {
            guard let scaled = scale(image, longest: side) else { return nil }
            for q in stride(from: 0.8, through: 0.1, by: -0.1) {
                if let data = write(scaled, type: type, quality: q), data.count <= limits.bytes {
                    return ImageContent(mime: mime, width: scaled.width, height: scaled.height, data: data)
                }
            }
            side = side * 3 / 4
            if side < 16 { return nil }
        }
        return nil
    }

    private static func scale(_ image: CGImage, longest: Int) -> CGImage? {
        let ratio = Double(longest) / Double(max(image.width, image.height))
        let w = max(1, Int((Double(image.width) * min(ratio, 1)).rounded()))
        let h = max(1, Int((Double(image.height) * min(ratio, 1)).rounded()))
        guard let ctx = CGContext(data: nil, width: w, height: h, bitsPerComponent: 8, bytesPerRow: 0,
                                  space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue) else { return nil }
        ctx.interpolationQuality = .high
        ctx.draw(image, in: CGRect(x: 0, y: 0, width: w, height: h))
        return ctx.makeImage()
    }

    private static func write(_ image: CGImage, type: UTType, quality: Double) -> Data? {
        let data = NSMutableData()
        guard let dest = CGImageDestinationCreateWithData(data, type.identifier as CFString, 1, nil) else { return nil }
        CGImageDestinationAddImage(dest, image, [kCGImageDestinationLossyCompressionQuality: quality] as CFDictionary)
        return CGImageDestinationFinalize(dest) ? data as Data : nil
    }

    /// Decodes received bytes strictly as the declared type, refusing anything over 4096 px.
    static func decode(_ content: ImageContent) -> CGImage? {
        let hint: UTType = switch content.mime {
        case .jpeg: .jpeg
        case .webp: .webP
        case .avif: avif
        }
        guard let source = CGImageSourceCreateWithData(content.data as CFData, [kCGImageSourceTypeIdentifierHint: hint.identifier] as CFDictionary),
              CGImageSourceGetType(source) as String? == hint.identifier,
              let props = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any],
              let w = props[kCGImagePropertyPixelWidth] as? Int, let h = props[kCGImagePropertyPixelHeight] as? Int,
              ImageContent.isValidSize(w, h) else { return nil }
        return CGImageSourceCreateImageAtIndex(source, 0, nil)
    }
}
