import AVFoundation
import CarrierCore
import CarrierVoice
import Foundation

/// Records the microphone as 8 kHz mono 16-bit PCM, the input Codec 2 expects (PROTOCOL.md §5.5).
@MainActor
final class VoiceRecorder: ObservableObject {
    @Published private(set) var isRecording = false
    @Published private(set) var elapsed: TimeInterval = 0
    @Published private(set) var level: Float = 0

    private let engine = AVAudioEngine()
    private var samples: [Int16] = []
    private var maxSeconds = 30
    private var started = Date()
    private var timer: Timer?
    private var onLimit: (() -> Void)?

    /// Asks for microphone access the first time. Returns an error message in Portuguese, or nil.
    func start(maxSeconds: Int, onLimit: @escaping () -> Void) async -> String? {
        guard !isRecording else { return nil }
        #if os(iOS)
        switch AVAudioApplication.shared.recordPermission {
        case .granted: break
        case .undetermined:
            guard await AVAudioApplication.requestRecordPermission() else { return Self.deniedMessage }
        default: return Self.deniedMessage
        }
        do {
            try AudioSession.activate(recording: true)
        } catch {
            return "Não foi possível usar o microfone: \(error.localizedDescription)"
        }
        #else
        switch AVCaptureDevice.authorizationStatus(for: .audio) {
        case .authorized: break
        case .notDetermined:
            guard await AVCaptureDevice.requestAccess(for: .audio) else { return Self.deniedMessage }
        default: return Self.deniedMessage
        }
        #endif

        let input = engine.inputNode
        let source = input.outputFormat(forBus: 0)
        guard source.sampleRate > 0,
              let target = AVAudioFormat(commonFormat: .pcmFormatInt16, sampleRate: Double(VoiceCodec.sampleRate), channels: 1, interleaved: true),
              let converter = AVAudioConverter(from: source, to: target) else {
            return "Nenhum microfone disponível."
        }
        samples = []
        samples.reserveCapacity(maxSeconds * VoiceCodec.sampleRate)
        self.maxSeconds = maxSeconds
        self.onLimit = onLimit

        input.installTap(onBus: 0, bufferSize: 4096, format: source) { [weak self] buffer, _ in
            let ratio = target.sampleRate / source.sampleRate
            let capacity = AVAudioFrameCount(Double(buffer.frameLength) * ratio) + 32
            guard let out = AVAudioPCMBuffer(pcmFormat: target, frameCapacity: capacity) else { return }
            var fed = false
            var error: NSError?
            converter.convert(to: out, error: &error) { _, status in
                if fed { status.pointee = .noDataNow; return nil }
                fed = true
                status.pointee = .haveData
                return buffer
            }
            guard error == nil, let data = out.int16ChannelData else { return }
            let chunk = Array(UnsafeBufferPointer(start: data[0], count: Int(out.frameLength)))
            Task { @MainActor in self?.append(chunk) }
        }
        do {
            engine.prepare()
            try engine.start()
        } catch {
            input.removeTap(onBus: 0)
            return "Não foi possível usar o microfone: \(error.localizedDescription)"
        }
        started = Date()
        elapsed = 0
        isRecording = true
        timer = Timer.scheduledTimer(withTimeInterval: 0.1, repeats: true) { _ in
            Task { @MainActor in self.tick() }
        }
        return nil
    }

    /// Stops and returns the recording.
    func stop() -> [Int16] {
        guard isRecording else { return [] }
        engine.inputNode.removeTap(onBus: 0)
        engine.stop()
        timer?.invalidate()
        timer = nil
        isRecording = false
        level = 0
        #if os(iOS)
        AudioSession.deactivate()
        #endif
        let result = Array(samples.prefix(maxSeconds * VoiceCodec.sampleRate))
        samples = []
        return result
    }

    func cancel() { _ = stop() }

    private func append(_ chunk: [Int16]) {
        guard isRecording else { return }
        samples += chunk
        var sum: Float = 0
        for s in chunk { sum += Float(s) * Float(s) }
        level = chunk.isEmpty ? 0 : min(1, sqrt(sum / Float(chunk.count)) / 8000)
    }

    private func tick() {
        elapsed = Date().timeIntervalSince(started)
        if elapsed >= Double(maxSeconds) { onLimit?() }
    }

    #if os(iOS)
    private static let deniedMessage = "O Carrier não tem acesso ao microfone. Libere em Ajustes → Carrier → Microfone."
    #else
    private static let deniedMessage = "O Carrier não tem acesso ao microfone. Libere em Ajustes do Sistema → Privacidade e Segurança → Microfone."
    #endif
}

/// Plays voice messages; one at a time.
@MainActor
final class VoicePlayer: NSObject, ObservableObject, AVAudioPlayerDelegate {
    static let shared = VoicePlayer()

    @Published private(set) var playing: UUID?
    @Published private(set) var progress: Double = 0

    private var player: AVAudioPlayer?
    private var timer: Timer?

    func toggle(_ id: UUID, voice: VoiceContent) {
        if playing == id {
            stop()
            return
        }
        stop()
        #if os(iOS)
        try? AudioSession.activate(recording: false)
        #endif
        guard let player = try? AVAudioPlayer(data: VoiceCodec.wav(VoiceCodec.decode(voice))) else { return }
        player.delegate = self
        player.play()
        self.player = player
        playing = id
        timer = Timer.scheduledTimer(withTimeInterval: 0.05, repeats: true) { _ in
            Task { @MainActor in
                guard let p = VoicePlayer.shared.player, p.duration > 0 else { return }
                VoicePlayer.shared.progress = p.currentTime / p.duration
            }
        }
    }

    func stop() {
        player?.stop()
        player = nil
        timer?.invalidate()
        timer = nil
        playing = nil
        progress = 0
    }

    nonisolated func audioPlayerDidFinishPlaying(_ player: AVAudioPlayer, successfully flag: Bool) {
        Task { @MainActor in self.stop() }
    }
}

#if os(iOS)
/// The iPhone audio session: voice messages play on the loudspeaker even in silent mode, like
/// other messaging apps, and recording uses the built-in microphone.
enum AudioSession {
    static func activate(recording: Bool) throws {
        let session = AVAudioSession.sharedInstance()
        if recording {
            try session.setCategory(.playAndRecord, mode: .default, options: [.defaultToSpeaker])
        } else {
            try session.setCategory(.playback, mode: .spokenAudio)
        }
        try session.setActive(true)
    }

    static func deactivate() {
        try? AVAudioSession.sharedInstance().setActive(false, options: .notifyOthersOnDeactivation)
    }
}
#endif
