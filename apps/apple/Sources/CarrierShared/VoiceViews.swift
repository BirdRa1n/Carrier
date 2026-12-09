import CarrierCore
import CarrierVoice
import SwiftUI

// Voice message views shared by the macOS and iOS apps.

/// Live input level while recording.
struct LevelMeter: View {
    var level: Float

    var body: some View {
        HStack(spacing: 2) {
            ForEach(0..<12, id: \.self) { i in
                Capsule()
                    .fill(Float(i) / 12 < level ? Color.accentColor : Color.secondary.opacity(0.3))
                    .frame(width: 3, height: 6 + CGFloat(i % 4) * 3)
            }
        }
        .accessibilityHidden(true)
    }
}

/// Play button, waveform and duration of a voice message.
struct VoiceBubble: View {
    @EnvironmentObject private var model: AppModel
    @ObservedObject private var player = VoicePlayer.shared
    var message: ChatMessage

    @State private var levels: [Float] = []

    private var isPlaying: Bool { player.playing == message.id }
    private var foreground: Color { message.outgoing ? .white : .primary }

    var body: some View {
        HStack(spacing: 10) {
            Button {
                if let voice = model.voice(of: message) { player.toggle(message.id, voice: voice) }
            } label: {
                Image(systemName: isPlaying ? "pause.fill" : "play.fill")
                    .font(.title3)
                    .frame(width: 28, height: 28)
            }
            .buttonStyle(.plain)
            .foregroundStyle(foreground)
            .accessibilityLabel(isPlaying ? "Pausar" : "Ouvir mensagem de voz")
            HStack(alignment: .center, spacing: 2) {
                ForEach(Array(levels.enumerated()), id: \.offset) { i, level in
                    let played = isPlaying && Double(i) / Double(max(levels.count, 1)) < player.progress
                    Capsule()
                        .fill(foreground.opacity(played ? 1 : 0.45))
                        .frame(width: 3, height: 4 + CGFloat(level) * 20)
                }
            }
            .frame(height: 26)
            .accessibilityHidden(true)
            Text(Formats.duration(message.voiceMs ?? 0))
                .font(.callout.monospacedDigit())
                .foregroundStyle(foreground.opacity(0.85))
        }
        .padding(.horizontal, 10)
        .padding(.vertical, 6)
        .background(message.outgoing ? AnyShapeStyle(Color.accentColor) : AnyShapeStyle(.quaternary), in: RoundedRectangle(cornerRadius: 18))
        .accessibilityElement(children: .combine)
        .accessibilityLabel("Mensagem de voz de \(Formats.duration(message.voiceMs ?? 0))")
        .task(id: message.voiceFile) {
            guard levels.isEmpty, let voice = model.voice(of: message) else { return }
            let bars = min(40, max(12, voice.durationMs / 500))
            levels = VoiceCodec.levels(VoiceCodec.decode(voice), bars: bars)
        }
    }
}
