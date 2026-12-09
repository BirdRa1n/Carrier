import CarrierCore
@testable import CarrierVoice
import XCTest

final class VoiceCodecTests: XCTestCase {
    /// A voiced test signal: 140 Hz fundamental with harmonics, varying amplitude.
    private func speechLike(seconds: Double) -> [Int16] {
        let n = Int(seconds * Double(VoiceCodec.sampleRate))
        return (0..<n).map { i in
            let t = Double(i) / Double(VoiceCodec.sampleRate)
            let envelope = 0.5 + 0.5 * sin(2 * .pi * 2 * t)
            var v = 0.0
            for h in 1...8 { v += sin(2 * .pi * 140 * Double(h) * t) / Double(h) }
            return Int16(max(-32767, min(32767, v * 6000 * envelope)))
        }
    }

    func testFrameCountsAndSizes() throws {
        let samples = speechLike(seconds: 10)
        for mode in VoiceMode.allCases {
            let voice = try XCTUnwrap(VoiceCodec.encode(samples, mode: mode))
            XCTAssertEqual(voice.frameCount, 250)
            XCTAssertEqual(voice.durationMs, 10_000)
            XCTAssertEqual(voice.frames.count, 250 * mode.bytesPerFrame)
            let content = try MessageContent.voice(voice)
            XCTAssertEqual(MessageContent.decode(content.encode())?.voice, voice)
            XCTAssertEqual(PacketBudget.packetsFor(content.encode().count), mode == .mode1200 ? 7 : 5)
        }
    }

    func test700CSpareBitsAreZero() throws {
        let voice = try XCTUnwrap(VoiceCodec.encode(speechLike(seconds: 2), mode: .mode700C))
        for f in 0..<voice.frameCount { XCTAssertEqual(voice.frames[f * 4 + 3] & 0x0F, 0) }
    }

    func testRoundTripKeepsTheSignal() throws {
        let samples = speechLike(seconds: 2)
        for mode in VoiceMode.allCases {
            let voice = try XCTUnwrap(VoiceCodec.encode(samples, mode: mode))
            let decoded = VoiceCodec.decode(voice)
            XCTAssertEqual(decoded.count, voice.frameCount * VoiceMode.samplesPerFrame)
            let rms = sqrt(decoded.map { Double($0) * Double($0) }.reduce(0, +) / Double(decoded.count))
            XCTAssertGreaterThan(rms, 500, "decoded audio should not be silence (\(mode))")
        }
    }

    func testTruncatesAtMaxFrames() throws {
        let voice = try XCTUnwrap(VoiceCodec.encode(speechLike(seconds: 31), mode: .mode1200))
        XCTAssertEqual(voice.frameCount, VoiceContent.maxFrames)
    }

    func testWavHeader() {
        let wav = VoiceCodec.wav([0, 1, -1])
        XCTAssertEqual(wav.count, 44 + 6)
        XCTAssertEqual(String(decoding: wav.prefix(4), as: UTF8.self), "RIFF")
    }
}
