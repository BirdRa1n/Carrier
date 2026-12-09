import CarrierCore
import CCodec2
import Foundation

/// Codec 2 encoding and decoding of voice content (PROTOCOL.md §5.5).
/// Audio is 8 kHz mono, signed 16-bit; one frame is 40 ms (320 samples).
public enum VoiceCodec {
    public static let sampleRate = VoiceMode.sampleRate

    /// Encodes speech into frames. The last partial frame is padded with silence; anything past
    /// `maxFrames` is dropped.
    public static func encode(_ samples: [Int16], mode: VoiceMode, maxFrames: Int = VoiceContent.maxFrames) -> VoiceContent? {
        guard !samples.isEmpty, let codec = codec2_create(Int32(mode.rawValue)) else { return nil }
        defer { codec2_destroy(codec) }
        let perFrame = Int(codec2_samples_per_frame(codec))
        let bytes = Int(codec2_bytes_per_frame(codec))
        let spareBits = bytes * 8 - Int(codec2_bits_per_frame(codec))
        precondition(perFrame == VoiceMode.samplesPerFrame && bytes == mode.bytesPerFrame)

        let count = min((samples.count + perFrame - 1) / perFrame, maxFrames)
        var frames = Data(capacity: count * bytes)
        var input = [Int16](repeating: 0, count: perFrame)
        var output = [UInt8](repeating: 0, count: bytes)
        for f in 0..<count {
            let start = f * perFrame
            let end = min(start + perFrame, samples.count)
            for i in 0..<perFrame { input[i] = start + i < end ? samples[start + i] : 0 }
            input.withUnsafeMutableBufferPointer { inp in
                output.withUnsafeMutableBufferPointer { out in codec2_encode(codec, out.baseAddress, inp.baseAddress) }
            }
            if spareBits > 0 { output[bytes - 1] &= UInt8(truncatingIfNeeded: 0xFF << spareBits) }
            frames.append(contentsOf: output)
        }
        return VoiceContent(mode: mode, frames: frames)
    }

    /// Decodes voice content back into 8 kHz speech.
    public static func decode(_ voice: VoiceContent) -> [Int16] {
        guard let codec = codec2_create(Int32(voice.mode.rawValue)) else { return [] }
        defer { codec2_destroy(codec) }
        let perFrame = Int(codec2_samples_per_frame(codec))
        let bytes = voice.mode.bytesPerFrame
        var samples = [Int16](repeating: 0, count: voice.frameCount * perFrame)
        let frames = [UInt8](voice.frames)
        samples.withUnsafeMutableBufferPointer { out in
            frames.withUnsafeBufferPointer { inp in
                for f in 0..<voice.frameCount {
                    codec2_decode(codec, out.baseAddress! + f * perFrame, inp.baseAddress! + f * bytes)
                }
            }
        }
        return samples
    }

    /// A 16-bit PCM WAV file, for players that need a file.
    public static func wav(_ samples: [Int16], sampleRate: Int = VoiceCodec.sampleRate) -> Data {
        var d = Data()
        func u32(_ v: UInt32) { withUnsafeBytes(of: v.littleEndian) { d.append(contentsOf: $0) } }
        func u16(_ v: UInt16) { withUnsafeBytes(of: v.littleEndian) { d.append(contentsOf: $0) } }
        let dataBytes = UInt32(samples.count * 2)
        d.append(contentsOf: Array("RIFF".utf8)); u32(36 + dataBytes)
        d.append(contentsOf: Array("WAVEfmt ".utf8)); u32(16); u16(1); u16(1)
        u32(UInt32(sampleRate)); u32(UInt32(sampleRate * 2)); u16(2); u16(16)
        d.append(contentsOf: Array("data".utf8)); u32(dataBytes)
        samples.withUnsafeBytes { raw in
            for chunk in raw.bindMemory(to: Int16.self) { withUnsafeBytes(of: chunk.littleEndian) { d.append(contentsOf: $0) } }
        }
        return d
    }

    /// Relative level of each frame (0…1), for drawing a waveform.
    public static func levels(_ samples: [Int16], bars: Int) -> [Float] {
        guard !samples.isEmpty, bars > 0 else { return [] }
        let step = max(1, samples.count / bars)
        var out: [Float] = []
        var i = 0
        while i < samples.count && out.count < bars {
            let end = min(i + step, samples.count)
            var sum: Float = 0
            for s in samples[i..<end] { sum += Float(s) * Float(s) }
            out.append(sqrt(sum / Float(end - i)) / 32768)
            i = end
        }
        let peak = max(out.max() ?? 1, 0.0001)
        return out.map { min(1, $0 / peak) }
    }
}
