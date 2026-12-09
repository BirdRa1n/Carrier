import Foundation

/// Arithmetic in GF(2⁸) with the polynomial x⁸ + x⁴ + x³ + x² + 1 (0x11D).
public enum Gf256 {
    private static let tables: (exp: [UInt8], log: [UInt8]) = {
        var exp = [UInt8](repeating: 0, count: 512)
        var log = [UInt8](repeating: 0, count: 256)
        var x = 1
        for i in 0..<255 {
            exp[i] = UInt8(x)
            log[x] = UInt8(i)
            x <<= 1
            if x & 0x100 != 0 { x ^= 0x11D }
        }
        for i in 255..<512 { exp[i] = exp[i - 255] }
        return (exp, log)
    }()

    public static func mul(_ a: UInt8, _ b: UInt8) -> UInt8 {
        a == 0 || b == 0 ? 0 : tables.exp[Int(tables.log[Int(a)]) + Int(tables.log[Int(b)])]
    }

    public static func inv(_ a: UInt8) -> UInt8 {
        precondition(a != 0, "0 has no inverse in GF(2^8)")
        return tables.exp[255 - Int(tables.log[Int(a)])]
    }

    /// `target ^= factor · source`, byte by byte.
    static func mulAdd(_ target: inout [UInt8], _ source: [UInt8], _ factor: UInt8) {
        guard factor != 0 else { return }
        let exp = tables.exp, log = tables.log
        let lf = Int(log[Int(factor)])
        for i in 0..<target.count where source[i] != 0 {
            target[i] ^= exp[Int(log[Int(source[i])]) + lf]
        }
    }
}

/// Systematic Reed-Solomon with a Cauchy matrix over GF(2⁸) (PROTOCOL.md §5.7).
public enum CauchyCode {
    public static let symbolSize = 214
    public static let maxSymbols = 256
    public static let maxLayerLength = 255 * symbolSize

    public static func sourceCount(_ layerLength: Int) -> Int { (layerLength + symbolSize - 1) / symbolSize }

    /// The layer in K symbols, the last one padded with zeros.
    public static func sourceSymbols(_ layer: Data) -> [[UInt8]] {
        precondition((1...maxLayerLength).contains(layer.count))
        let bytes = [UInt8](layer)
        return (0..<sourceCount(bytes.count)).map { i in
            var s = [UInt8](repeating: 0, count: symbolSize)
            let chunk = bytes[(i * symbolSize)..<min(bytes.count, (i + 1) * symbolSize)]
            s.replaceSubrange(0..<chunk.count, with: chunk)
            return s
        }
    }

    public static func row(_ esi: Int, k: Int) -> [UInt8] {
        var row = [UInt8](repeating: 0, count: k)
        if esi < k {
            row[esi] = 1
            return row
        }
        for j in 0..<k { row[j] = Gf256.inv(UInt8(esi ^ j)) }
        return row
    }

    public static func symbol(_ source: [[UInt8]], esi: Int) -> [UInt8] {
        precondition((0..<maxSymbols).contains(esi))
        if esi < source.count { return source[esi] }
        let r = row(esi, k: source.count)
        var out = [UInt8](repeating: 0, count: symbolSize)
        for j in 0..<source.count { Gf256.mulAdd(&out, source[j], r[j]) }
        return out
    }
}

/// Collects symbols of one layer and rebuilds it once K distinct symbols arrived.
public final class CauchyDecoder {
    public let layerLength: Int
    public let k: Int
    private var symbols: [Int: [UInt8]] = [:]

    public init(layerLength: Int) {
        precondition((1...CauchyCode.maxLayerLength).contains(layerLength))
        self.layerLength = layerLength
        k = CauchyCode.sourceCount(layerLength)
    }

    public var count: Int { symbols.count }
    public var canDecode: Bool { symbols.count >= k }
    public var needed: Int { max(0, k - symbols.count) }

    /// `false` for a symbol already held, or once the layer is decodable.
    @discardableResult
    public func add(esi: Int, symbol: Data) -> Bool {
        guard !canDecode, (0..<CauchyCode.maxSymbols).contains(esi), symbol.count == CauchyCode.symbolSize, symbols[esi] == nil else { return false }
        symbols[esi] = [UInt8](symbol)
        return true
    }

    /// Gaussian elimination over GF(2⁸) on K of the symbols held.
    public func decode() -> Data {
        precondition(canDecode)
        let esis = symbols.keys.sorted().prefix(k)
        var coefficients = esis.map { CauchyCode.row($0, k: k) }
        var data = esis.map { symbols[$0]! }
        for col in 0..<k {
            var pivot = col
            while coefficients[pivot][col] == 0 { pivot += 1 }
            coefficients.swapAt(col, pivot)
            data.swapAt(col, pivot)
            let inv = Gf256.inv(coefficients[col][col])
            coefficients[col] = coefficients[col].map { Gf256.mul($0, inv) }
            data[col] = data[col].map { Gf256.mul($0, inv) }
            for r in 0..<k where r != col {
                let factor = coefficients[r][col]
                if factor != 0 {
                    Gf256.mulAdd(&coefficients[r], coefficients[col], factor)
                    Gf256.mulAdd(&data[r], data[col], factor)
                }
            }
        }
        var layer = Data(capacity: layerLength)
        for r in 0..<k {
            layer.append(contentsOf: data[r].prefix(min(CauchyCode.symbolSize, layerLength - r * CauchyCode.symbolSize)))
        }
        return layer
    }
}

/// Decrypted content of a STREAM packet (PROTOCOL.md §5.7), always 222 bytes.
public struct StreamSymbol: Sendable, Equatable {
    public static let headerLength = 8
    public static let length = headerLength + CauchyCode.symbolSize
    public static let maxLayers = 16

    public var streamId: UInt32
    public var layer: Int
    public var layerCount: Int
    public var esi: Int
    public var layerLength: Int
    public var symbol: Data

    public init(streamId: UInt32, layer: Int, layerCount: Int, esi: Int, layerLength: Int, symbol: Data) {
        self.streamId = streamId
        self.layer = layer
        self.layerCount = layerCount
        self.esi = esi
        self.layerLength = layerLength
        self.symbol = symbol
    }

    public func encode() -> Data {
        precondition(layer < layerCount && layerCount <= Self.maxLayers && (0...255).contains(esi) && symbol.count == CauchyCode.symbolSize)
        var d = Data()
        d.appendLE(streamId)
        d.append(UInt8(((layerCount - 1) << 4) | layer))
        d.append(UInt8(esi))
        d.appendLE(UInt16(layerLength))
        d.append(symbol)
        return d
    }

    public static func decode(_ p: Data) -> StreamSymbol? {
        guard p.count == length else { return nil }
        let layer = Int(p.byte(4) & 0x0F)
        let count = Int(p.byte(4) >> 4) + 1
        let len = Int(p.readLE16(6))
        guard layer < count, (1...CauchyCode.maxLayerLength).contains(len) else { return nil }
        return StreamSymbol(streamId: p.readLE32(0), layer: layer, layerCount: count, esi: Int(p.byte(5)), layerLength: len, symbol: p.sub(from: headerLength))
    }
}
