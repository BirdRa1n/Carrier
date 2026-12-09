import AppKit
import CarrierCore
import CarrierVoice
import SwiftUI
import UniformTypeIdentifiers

struct ConversationView: View {
    @EnvironmentObject private var model: AppModel
    @Environment(\.openSettings) private var openSettings
    var contact: Contact

    @State private var draft = ""
    @State private var showVerify = false
    @State private var photo: CGImage?
    @State private var viewing: ChatMessage?
    @FocusState private var composerFocused: Bool
    @StateObject private var recorder = VoiceRecorder()

    private var history: [ChatMessage] { model.messages[contact.address] ?? [] }

    var body: some View {
        ScrollViewReader { proxy in
            ScrollView {
                LazyVStack(spacing: 10) {
                    ForEach(history) { message in
                        MessageBubble(message: message) { viewing = message }
                            .id(message.id)
                    }
                    if let p = model.incoming[contact.address] {
                        Text("Recebendo de \(contact.name): pedaço \(p.received) de \(p.count)…")
                            .font(.caption).foregroundStyle(.secondary)
                            .frame(maxWidth: .infinity, alignment: .leading)
                    }
                }
                .padding(.horizontal, 24)
                .padding(.vertical, 16)
            }
            .defaultScrollAnchor(.bottom)
            .onChange(of: history.count) { _, _ in
                if let last = history.last { withAnimation { proxy.scrollTo(last.id, anchor: .bottom) } }
            }
        }
        .safeAreaInset(edge: .top, spacing: 0) {
            if !model.isConnected { noDeviceBanner }
        }
        .safeAreaInset(edge: .bottom, spacing: 0) {
            if recorder.isRecording { recordingBar } else { composer }
        }
        .onDisappear { recorder.cancel() }
        .navigationTitle(contact.name)
        .navigationSubtitle(contact.verified ? "Criptografado de ponta a ponta" : "Chave não verificada")
        .toolbar {
            ToolbarItemGroup {
                Button {
                    showVerify = true
                } label: {
                    Label("Verificar chave", systemImage: contact.verified ? "checkmark.shield.fill" : "exclamationmark.shield")
                        .foregroundStyle(contact.verified ? CarrierColor.success : CarrierColor.warning)
                }
                .help(contact.verified ? "Chave verificada" : "Verificar chave")
                Button {
                    pickPhoto()
                } label: {
                    Label("Enviar foto", systemImage: "photo")
                }
                .help("Enviar foto")
            }
        }
        .sheet(isPresented: $showVerify) { VerifyKeySheet(contact: contact) }
        .sheet(isPresented: Binding(get: { photo != nil }, set: { if !$0 { photo = nil } })) {
            if let photo { PhotoSendSheet(contact: contact, image: photo) }
        }
        .sheet(item: $viewing) { PhotoViewer(message: $0, contact: contact) }
        .onAppear {
            composerFocused = true
            model.unread.remove(contact.address)
        }
    }

    private var noDeviceBanner: some View {
        HStack(spacing: 10) {
            Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(CarrierColor.warning)
            Text("Nenhum dispositivo conectado").fontWeight(.medium)
            Spacer()
            Button("Conectar…") { openSettings() }
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 8)
        .carrierGlass(in: Capsule())
        .padding(.horizontal, 18)
        .padding(.top, 8)
    }

    private var plaintextBytes: Int { PacketBudget.textPlaintextLength(draft) }
    private var packets: Int { PacketBudget.packetsFor(plaintextBytes) }

    private var composer: some View {
        HStack(spacing: 8) {
            TextField("Mensagem para \(contact.name.split(separator: " ").first.map(String.init) ?? contact.name)", text: $draft, axis: .vertical)
                .textFieldStyle(.plain)
                .lineLimit(1...6)
                .focused($composerFocused)
                .onSubmit(send)
                .accessibilityLabel("Mensagem")
            Text(packets == 1 ? "\(plaintextBytes)/\(PacketBudget.singlePacketPayload) B" : "\(plaintextBytes) B · \(packets) pacotes")
                .font(.caption.monospacedDigit())
                .foregroundStyle(packets > 1 ? CarrierColor.warning : .secondary)
                .help("Bytes da mensagem e pacotes de rádio necessários")
            if draft.isEmpty {
                Button(action: startRecording) {
                    Image(systemName: "mic.fill")
                        .font(.body)
                        .frame(width: 28, height: 28)
                        .contentShape(Rectangle())
                }
                .buttonStyle(.borderless)
                .help("Gravar mensagem de voz")
                .accessibilityLabel("Gravar mensagem de voz")
            }
            Button(action: send) {
                Image(systemName: "arrow.up")
                    .fontWeight(.bold)
                    .frame(width: 22, height: 22)
            }
            .carrierProminentButton()
            .buttonBorderShape(.circle)
            .keyboardShortcut(.return, modifiers: [])
            .disabled(draft.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty || packets > PacketBudget.maxFragments)
            .accessibilityLabel("Enviar")
        }
        .padding(.leading, 16)
        .padding(.trailing, 6)
        .padding(.vertical, 6)
        .carrierGlass(in: RoundedRectangle(cornerRadius: 22))
        .padding(.horizontal, 18)
        .padding(.bottom, 14)
        .padding(.top, 6)
    }

    // MARK: Voice

    private var voiceMode: VoiceMode { VoiceMode.forSpreadingFactor(model.radio.spreadingFactor) }
    private var voiceLimit: Int { VoiceMode.maxSeconds(spreadingFactor: model.radio.spreadingFactor) }

    /// Content length and packets of what has been recorded so far.
    private var recordedPackets: (bytes: Int, packets: Int) {
        let frames = max(1, Int(recorder.elapsed * 1000) / VoiceMode.frameMs)
        let bytes = VoiceContent.contentLength(frames: min(frames, voiceLimit * 1000 / VoiceMode.frameMs), mode: voiceMode)
        return (bytes, PacketBudget.packetsFor(bytes))
    }

    private var recordingBar: some View {
        let cost = recordedPackets
        return HStack(spacing: 10) {
            Button(action: recorder.cancel) {
                Image(systemName: "xmark")
                    .frame(width: 28, height: 28)
                    .contentShape(Rectangle())
            }
            .buttonStyle(.borderless)
            .help("Descartar gravação")
            .accessibilityLabel("Descartar gravação")
            Circle().fill(CarrierColor.danger).frame(width: 9, height: 9)
                .opacity(Int(recorder.elapsed * 2) % 2 == 0 ? 1 : 0.35)
            Text("\(Formats.duration(Int(recorder.elapsed * 1000))) / \(Formats.duration(voiceLimit * 1000))")
                .font(.body.monospacedDigit())
            LevelMeter(level: recorder.level)
            Spacer()
            Text("\(Formats.bytes(cost.bytes)) · \(cost.packets) \(cost.packets == 1 ? "pacote" : "pacotes")")
                .font(.caption.monospacedDigit())
                .foregroundStyle(cost.packets > 7 ? CarrierColor.warning : .secondary)
                .help(voiceMode == .mode1200 ? "Codec 2 a 1200 bit/s" : "Codec 2 a 700 bit/s (SF11–SF12)")
            Button(action: finishRecording) {
                Image(systemName: "arrow.up")
                    .fontWeight(.bold)
                    .frame(width: 22, height: 22)
            }
            .carrierProminentButton()
            .buttonBorderShape(.circle)
            .keyboardShortcut(.return, modifiers: [])
            .accessibilityLabel("Enviar mensagem de voz")
        }
        .padding(.leading, 10)
        .padding(.trailing, 6)
        .padding(.vertical, 6)
        .carrierGlass(in: RoundedRectangle(cornerRadius: 22))
        .padding(.horizontal, 18)
        .padding(.bottom, 14)
        .padding(.top, 6)
    }

    private func startRecording() {
        VoicePlayer.shared.stop()
        Task {
            if let error = await recorder.start(maxSeconds: voiceLimit, onLimit: finishRecording) {
                model.lastError = error
            }
        }
    }

    private func finishRecording() {
        let samples = recorder.stop()
        // Under half a second is almost always an accidental click.
        guard samples.count >= VoiceCodec.sampleRate / 2 else { return }
        model.sendVoice(samples, to: contact.address)
    }

    private func send() {
        guard !draft.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return }
        model.sendText(draft, to: contact.address)
        draft = ""
    }

    private func pickPhoto() {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.image]
        panel.allowsMultipleSelection = false
        panel.message = "Escolha uma foto para enviar a \(contact.name)"
        guard panel.runModal() == .OK, let url = panel.url else { return }
        if let image = ImageCodec.load(url) { photo = image } else { model.lastError = "Não foi possível abrir essa imagem." }
    }
}

struct MessageBubble: View {
    var message: ChatMessage
    var openPhoto: () -> Void

    private var failed: Bool { message.outgoing && (message.state == .failed || message.state == .notConfirmed) }

    var body: some View {
        VStack(alignment: message.outgoing ? .trailing : .leading, spacing: 3) {
            Group {
                if let file = message.imageFile {
                    photoBubble(file)
                } else if message.voiceFile != nil {
                    VoiceBubble(message: message)
                } else {
                    Text(message.text ?? "")
                        .textSelection(.enabled)
                        .padding(.horizontal, 12)
                        .padding(.vertical, 8)
                        .foregroundStyle(message.outgoing ? Color.white : Color.primary)
                        .background(message.outgoing ? AnyShapeStyle(Color.accentColor) : AnyShapeStyle(.quaternary), in: RoundedRectangle(cornerRadius: 18))
                }
            }
            .frame(maxWidth: 440, alignment: message.outgoing ? .trailing : .leading)
            Text(Formats.caption(message))
                .font(.caption)
                .foregroundStyle(failed ? CarrierColor.danger : .secondary)
                .padding(.horizontal, 6)
        }
        .frame(maxWidth: .infinity, alignment: message.outgoing ? .trailing : .leading)
        .accessibilityElement(children: .combine)
    }

    @ViewBuilder
    private func photoBubble(_ file: String) -> some View {
        let image = NSImage(contentsOf: AppPaths.media.appendingPathComponent(file))
        let w = CGFloat(message.imageWidth ?? 160), h = CGFloat(message.imageHeight ?? 120)
        let width = min(288, w * 2)
        VStack(spacing: 4) {
            Button(action: openPhoto) {
                Group {
                    if let image {
                        Image(nsImage: image).resizable().interpolation(.high)
                    } else {
                        Rectangle().fill(.quaternary)
                    }
                }
                .aspectRatio(w / h, contentMode: .fit)
                .frame(width: width)
                .clipShape(RoundedRectangle(cornerRadius: 14))
            }
            .buttonStyle(.plain)
            .accessibilityLabel("Foto de \(Int(w)) × \(Int(h)) pixels, \(Formats.bytes(message.imageBytes ?? 0))")
            if message.outgoing, message.state == .sending, message.fragmentsToSend > 1 {
                ProgressView(value: Double(message.fragmentsSent), total: Double(message.fragmentsToSend))
                    .tint(.white)
                    .padding(.horizontal, 6)
            }
        }
        .padding(4)
        .background(message.outgoing ? AnyShapeStyle(Color.accentColor) : AnyShapeStyle(.quaternary), in: RoundedRectangle(cornerRadius: 18))
    }
}

struct VerifyKeySheet: View {
    @EnvironmentObject private var model: AppModel
    @Environment(\.dismiss) private var dismiss
    var contact: Contact

    var body: some View {
        let groups = model.safetyNumber(contact)
        VStack(alignment: .leading, spacing: 16) {
            Text("Verificar chave de \(contact.name)").font(.title2).fontWeight(.semibold)
            Text("Compare este número com o que aparece no aparelho de \(contact.name), pessoalmente ou por um canal confiável. Se forem iguais, ninguém está no meio da conversa.")
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            VStack(alignment: .leading, spacing: 6) {
                Text(groups.prefix(4).joined(separator: "  "))
                Text(groups.suffix(4).joined(separator: "  "))
            }
            .font(.system(.title3, design: .monospaced))
            .textSelection(.enabled)
            .padding(14)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(.quaternary, in: RoundedRectangle(cornerRadius: 10))
            HStack {
                Spacer()
                Button("Cancelar", role: .cancel) { dismiss() }.keyboardShortcut(.cancelAction)
                if contact.verified {
                    Button("Remover verificação") {
                        model.setVerified(contact.address, false)
                        dismiss()
                    }
                } else {
                    Button("Os números são iguais") {
                        model.setVerified(contact.address, true)
                        dismiss()
                    }
                    .carrierProminentButton()
                    .keyboardShortcut(.defaultAction)
                }
            }
        }
        .padding(24)
        .frame(width: 460)
    }
}

struct PhotoSendSheet: View {
    @EnvironmentObject private var model: AppModel
    @Environment(\.dismiss) private var dismiss
    var contact: Contact
    var image: CGImage

    @State private var quality = ImageCodec.Quality.guaranteed
    @State private var options: [ImageCodec.Quality: ImageCodec.Prepared] = [:]
    @State private var preparing = true

    private var hdAllowed: Bool { model.radio.spreadingFactor < 12 && ImageCodec.canWriteAvif }

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            Text("Enviar foto para \(contact.name)?").font(.title2).fontWeight(.semibold)
            HStack(alignment: .top, spacing: 16) {
                Image(decorative: image, scale: 1)
                    .resizable()
                    .aspectRatio(contentMode: .fit)
                    .frame(width: 180, height: 140)
                    .clipShape(RoundedRectangle(cornerRadius: 10))
                VStack(alignment: .leading, spacing: 8) {
                    Text("Qualidade").font(.headline)
                    if preparing {
                        ProgressView().controlSize(.small)
                    }
                    ForEach(ImageCodec.Quality.allCases) { q in
                        let p = options[q]
                        let enabled = p != nil && (q == .guaranteed || hdAllowed)
                        Button {
                            quality = q
                        } label: {
                            HStack(alignment: .firstTextBaseline) {
                                Image(systemName: quality == q ? "largecircle.fill.circle" : "circle")
                                VStack(alignment: .leading, spacing: 1) {
                                    Text(q.title).fontWeight(.medium)
                                    Text(p.map { "\($0.top.width) × \($0.top.height) · \(Formats.bytes($0.layers.reduce(0) { $0 + $1.data.count })) · \($0.packets) pacotes · \(Formats.decimal($0.airtime)) s de ar" } ?? q.detail)
                                        .font(.caption).foregroundStyle(.secondary)
                                }
                            }
                        }
                        .buttonStyle(.plain)
                        .disabled(!enabled)
                        .opacity(enabled ? 1 : 0.45)
                    }
                    if !hdAllowed {
                        Text(model.radio.spreadingFactor >= 12 ? "HD fica desligado em SF12, pelo tempo de ar." : "Este macOS não grava AVIF; só a qualidade Garantida está disponível.")
                            .font(.caption).foregroundStyle(.secondary)
                    }
                }
            }
            Text("A foto é recodificada sem metadados (local, data, câmera).").font(.caption).foregroundStyle(.secondary)
            HStack {
                Spacer()
                Button("Cancelar", role: .cancel) { dismiss() }.keyboardShortcut(.cancelAction)
                Button("Enviar") {
                    if let p = options[quality] { model.sendPhoto(p, to: contact.address) }
                    dismiss()
                }
                .carrierProminentButton()
                .keyboardShortcut(.defaultAction)
                .disabled(options[quality] == nil)
            }
        }
        .padding(24)
        .frame(width: 560)
        .task {
            let radio = model.radio
            let image = image
            let result = await Task.detached(priority: .userInitiated) {
                var out: [ImageCodec.Quality: ImageCodec.Prepared] = [:]
                for q in ImageCodec.Quality.allCases { out[q] = ImageCodec.prepare(image, quality: q, radio: radio) }
                return out
            }.value
            options = result
            preparing = false
        }
    }
}

struct PhotoViewer: View {
    @Environment(\.dismiss) private var dismiss
    var message: ChatMessage
    var contact: Contact

    var body: some View {
        let url = message.imageFile.map { AppPaths.media.appendingPathComponent($0) }
        VStack(spacing: 0) {
            HStack {
                VStack(alignment: .leading) {
                    Text(message.outgoing ? "Você" : contact.name).fontWeight(.semibold)
                    Text("\(Formats.shortDay.string(from: message.date)) \(Formats.time.string(from: message.date)) · \(message.imageWidth ?? 0) × \(message.imageHeight ?? 0) · \(Formats.bytes(message.imageBytes ?? 0))")
                        .font(.caption).opacity(0.8)
                }
                Spacer()
                Button {
                    save(url)
                } label: {
                    Label("Salvar como…", systemImage: "square.and.arrow.down")
                }
                .help("Salvar como…")
                .keyboardShortcut("s")
                Button {
                    dismiss()
                } label: {
                    Label("Fechar", systemImage: "xmark")
                }
                .help("Fechar")
                .keyboardShortcut(.cancelAction)
            }
            .labelStyle(.iconOnly)
            .padding(12)
            if let url, let image = NSImage(contentsOf: url) {
                Image(nsImage: image)
                    .resizable()
                    .interpolation(.high)
                    .aspectRatio(contentMode: .fit)
                    .frame(maxWidth: min(CGFloat(message.imageWidth ?? 800), 1100), maxHeight: min(CGFloat(message.imageHeight ?? 600), 800))
                    .padding(16)
            }
        }
        .foregroundStyle(.white)
        .background(Color(white: 0.04))
        .environment(\.colorScheme, .dark)
        .frame(minWidth: 420, minHeight: 320)
    }

    private func save(_ url: URL?) {
        guard let url else { return }
        let panel = NSSavePanel()
        panel.nameFieldStringValue = "Carrier-foto." + url.pathExtension
        if panel.runModal() == .OK, let target = panel.url {
            try? FileManager.default.copyItem(at: url, to: target)
        }
    }
}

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
