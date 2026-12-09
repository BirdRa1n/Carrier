import Foundation

/// BLAKE2b (RFC 7693), keyed or not, with 1 to 64 bytes of output: libsodium's
/// `crypto_generichash`. CryptoKit has no BLAKE2b, and device linking needs it for discovery only
/// (PROTOCOL.md §7.2, D-030). Checked against RFC 7693 Appendix A and the `link` vector.
enum Blake2b {
    static let blockLength = 128
    static let maxKeyLength = 64
    static let maxOutputLength = 64

    private static let iv: [UInt64] = [
        0x6a09_e667_f3bc_c908, 0xbb67_ae85_84ca_a73b, 0x3c6e_f372_fe94_f82b, 0xa54f_f53a_5f1d_36f1,
        0x510e_527f_ade6_82d1, 0x9b05_688c_2b3e_6c1f, 0x1f83_d9ab_fb41_bd6b, 0x5be0_cd19_137e_2179,
    ]

    private static let sigma: [[Int]] = [
        [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15],
        [14, 10, 4, 8, 9, 15, 13, 6, 1, 12, 0, 2, 11, 7, 5, 3],
        [11, 8, 12, 0, 5, 2, 15, 13, 10, 14, 3, 6, 7, 1, 9, 4],
        [7, 9, 3, 1, 13, 12, 11, 14, 2, 6, 5, 10, 4, 0, 15, 8],
        [9, 0, 5, 7, 2, 4, 10, 15, 14, 1, 11, 12, 6, 8, 3, 13],
        [2, 12, 6, 10, 0, 11, 8, 3, 4, 13, 7, 5, 15, 14, 1, 9],
        [12, 5, 1, 15, 14, 13, 4, 10, 0, 7, 6, 3, 9, 2, 8, 11],
        [13, 11, 7, 14, 12, 1, 3, 9, 5, 0, 15, 4, 8, 6, 2, 10],
        [6, 15, 14, 9, 11, 3, 0, 8, 12, 2, 13, 7, 1, 4, 10, 5],
        [10, 2, 8, 4, 7, 6, 1, 5, 15, 11, 9, 14, 3, 12, 13, 0],
    ]

    static func hash(_ data: Data, key: Data = Data(), outputLength: Int) -> Data {
        precondition((1...maxOutputLength).contains(outputLength) && key.count <= maxKeyLength, "BLAKE2b parameters out of range")

        var h = iv
        h[0] ^= 0x0101_0000 ^ (UInt64(key.count) << 8) ^ UInt64(outputLength)

        // A key is padded to one full block and processed before the data (RFC 7693 §3.3).
        var input = [UInt8]()
        if !key.isEmpty {
            input.append(contentsOf: key)
            input.append(contentsOf: [UInt8](repeating: 0, count: blockLength - key.count))
        }
        input.append(contentsOf: data)

        let blocks = max(1, (input.count + blockLength - 1) / blockLength)
        var counter: UInt64 = 0
        for block in 0..<blocks {
            let start = block * blockLength
            let end = min(start + blockLength, input.count)
            var m = [UInt64](repeating: 0, count: 16)
            for i in start..<end {
                m[(i - start) / 8] |= UInt64(input[i]) << UInt64(((i - start) % 8) * 8)
            }
            counter += UInt64(end - start)
            compress(&h, m, counter, last: block == blocks - 1)
        }

        var out = Data(capacity: outputLength)
        for i in 0..<outputLength {
            out.append(UInt8(truncatingIfNeeded: h[i / 8] >> UInt64((i % 8) * 8)))
        }
        return out
    }

    private static func compress(_ h: inout [UInt64], _ m: [UInt64], _ t: UInt64, last: Bool) {
        var v = h + iv
        v[12] ^= t // The high word of the 128-bit counter stays 0: inputs here are small.
        if last { v[14] = ~v[14] }

        func g(_ a: Int, _ b: Int, _ c: Int, _ d: Int, _ x: UInt64, _ y: UInt64) {
            v[a] = v[a] &+ v[b] &+ x
            v[d] = rotr(v[d] ^ v[a], 32)
            v[c] = v[c] &+ v[d]
            v[b] = rotr(v[b] ^ v[c], 24)
            v[a] = v[a] &+ v[b] &+ y
            v[d] = rotr(v[d] ^ v[a], 16)
            v[c] = v[c] &+ v[d]
            v[b] = rotr(v[b] ^ v[c], 63)
        }

        for round in 0..<12 {
            let s = sigma[round % 10]
            g(0, 4, 8, 12, m[s[0]], m[s[1]])
            g(1, 5, 9, 13, m[s[2]], m[s[3]])
            g(2, 6, 10, 14, m[s[4]], m[s[5]])
            g(3, 7, 11, 15, m[s[6]], m[s[7]])
            g(0, 5, 10, 15, m[s[8]], m[s[9]])
            g(1, 6, 11, 12, m[s[10]], m[s[11]])
            g(2, 7, 8, 13, m[s[12]], m[s[13]])
            g(3, 4, 9, 14, m[s[14]], m[s[15]])
        }

        for i in 0..<8 { h[i] ^= v[i] ^ v[i + 8] }
    }

    @inline(__always)
    private static func rotr(_ x: UInt64, _ n: UInt64) -> UInt64 { (x >> n) | (x << (64 - n)) }
}
