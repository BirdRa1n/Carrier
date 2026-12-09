import CarrierCore
import CarrierVoice
import PhotosUI
import SwiftUI
import UIKit

struct ConversationScreen: View {
    @EnvironmentObject private var model: AppModel
    @EnvironmentObject private var navigation: Navigation
    var contact: Contact

    @State private var draft = ""
    @State private var showVerify = false
    @State private var showDetails = false
    @State private var pickerItem: PhotosPickerItem?
    @State private var photo: PickedPhoto?
    @State private var viewing: ChatMessage?
    @FocusState private var composerFocused: Bool
    @StateObject private var recorder = VoiceRecorder()

    private var history: [ChatMessage] { model.messages[contact.address] ?? [] }
    /// The contact as saved now (verification can change while the screen is open).
    private var live: Contact { model.contact(contact.address) ?? contact }

    var body: some View {
        ScrollViewReader { proxy in
            ScrollView {
                LazyVStack(spacing: 10) {
                    Label(live.verified ? "Criptografado de ponta a ponta. Chave verificada." : "Criptografado de ponta a ponta. Toque para verificar a chave.",
                          systemImage: live.verified ? "lock.fill" : "lock")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .multilineTextAlignment(.center)
                        .padding(.horizontal, 12)
                        .padding(.vertical, 6)
                        .background(Color(uiColor: .secondarySystemBackground), in: Capsule())
                        .onTapGesture { showVerify = true }
                        .padding(.bottom, 6)
                    ForEach(history) { message in
                        MessageBubble(message: message) { viewing = message }
                            .id(message.id)
                    }
                    if let p = model.incoming[contact.address] {
                        HStack(spacing: 8) {
                            ProgressView(value: Double(p.received), total: Double(max(p.count, 1))).frame(width: 80)
                            Text("Recebendo: pedaço \(p.received) de \(p.count)…")
                        }
                        .font(.caption).foregroundStyle(.secondary)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .id("incoming")
                    }
                }
                .padding(.horizontal, 12)
                .padding(.vertical, 12)
            }
            .defaultScrollAnchor(.bottom)
            .scrollDismissesKeyboard(.interactively)
            .onChange(of: history.count) { _, _ in
                if let last = history.last { withAnimation { proxy.scrollTo(last.id, anchor: .bottom) } }
            }
            .onChange(of: composerFocused) { _, focused in
                if focused, let last = history.last {
                    DispatchQueue.main.asyncAfter(deadline: .now() + 0.3) { withAnimation { proxy.scrollTo(last.id, anchor: .bottom) } }
                }
            }
        }
        .safeAreaInset(edge: .top, spacing: 0) {
            if !model.isConnected { noDeviceBanner }
        }
        .safeAreaInset(edge: .bottom, spacing: 0) {
            if recorder.isRecording { recordingBar } else { composer }
        }
        .navigationBarTitleDisplayMode(.inline)
        .toolbar {
            ToolbarItem(placement: .principal) {
                Button {
                    showDetails = true
                } label: {
                    VStack(spacing: 0) {
                        Text(contact.name).font(.headline).lineLimit(1)
                        HStack(spacing: 3) {
                            Image(systemName: live.verified ? "checkmark.shield.fill" : "exclamationmark.shield")
                            Text(live.verified ? "Verificado" : "Chave não verificada")
                        }
                        .font(.caption2)
                        .foregroundStyle(live.verified ? CarrierColor.success : CarrierColor.warning)
                    }
                }
                .buttonStyle(.plain)
                .accessibilityHint("Mostra os detalhes da conversa")
            }
            ToolbarItem(placement: .topBarTrailing) {
                Button {
                    showDetails = true
                } label: {
                    Label("Detalhes", systemImage: "info.circle")
                }
            }
        }
        .sheet(isPresented: $showVerify) { VerifyKeySheet(contact: contact) }
        .sheet(isPresented: $showDetails) { DetailsSheet(contact: contact) }
        .sheet(item: $photo) { PhotoSendSheet(contact: contact, image: $0.image) }
        .fullScreenCover(item: $viewing) { PhotoViewer(message: $0, contact: contact) }
        .onChange(of: pickerItem) { _, item in
            guard let item else { return }
            pickerItem = nil
            Task {
                guard let data = try? await item.loadTransferable(type: Data.self),
                      let image = await Task.detached(priority: .userInitiated, operation: { ImageCodec.load(data: data) }).value else {
                    model.lastError = "Não foi possível abrir essa imagem."
                    return
                }
                photo = PickedPhoto(image: image)
            }
        }
        .onAppear {
            model.selected = contact.address
            model.unread.remove(contact.address)
        }
        .onDisappear {
            recorder.cancel()
            VoicePlayer.shared.stop()
            if model.selected == contact.address { model.selected = nil }
        }
    }

    private var noDeviceBanner: some View {
        HStack(spacing: 10) {
            Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(CarrierColor.warning)
            Text("Nenhum dispositivo conectado").font(.subheadline.weight(.medium))
            Spacer()
            Button("Conectar") { navigation.tab = .device }.font(.subheadline.weight(.semibold))
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 10)
        .carrierGlass(in: Capsule())
        .padding(.horizontal, 12)
        .padding(.top, 6)
    }

    // MARK: Composer

    private var plaintextBytes: Int { PacketBudget.textPlaintextLength(draft) }
    private var packets: Int { PacketBudget.packetsFor(plaintextBytes) }
    private var canSend: Bool { !draft.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty && packets <= PacketBudget.maxFragments }

    private var composer: some View {
        VStack(alignment: .trailing, spacing: 4) {
            if !draft.isEmpty {
                Text(packets == 1 ? "\(plaintextBytes)/\(PacketBudget.singlePacketPayload) B" : "\(plaintextBytes) B · \(packets) pacotes")
                    .font(.caption2.monospacedDigit())
                    .foregroundStyle(packets > PacketBudget.maxFragments ? CarrierColor.danger : packets > 1 ? CarrierColor.warning : .secondary)
                    .padding(.horizontal, 10)
                    .padding(.vertical, 3)
                    .carrierGlass(in: Capsule())
                    .accessibilityLabel("\(plaintextBytes) bytes, \(packets) \(packets == 1 ? "pacote" : "pacotes") de rádio")
            }
            HStack(alignment: .bottom, spacing: 8) {
                PhotosPicker(selection: $pickerItem, matching: .images, photoLibrary: .shared()) {
                    Image(systemName: "photo")
                        .font(.title3)
                        .frame(width: 44, height: 44)
                        .contentShape(Circle())
                }
                .carrierGlass(in: Circle(), interactive: true)
                .accessibilityLabel("Enviar foto")
                TextField("Mensagem", text: $draft, axis: .vertical)
                    .lineLimit(1...6)
                    .focused($composerFocused)
                    .padding(.horizontal, 16)
                    .padding(.vertical, 11)
                    .frame(minHeight: 44)
                    .carrierGlass(in: RoundedRectangle(cornerRadius: 22, style: .continuous))
                    .accessibilityLabel("Mensagem para \(contact.name)")
                if draft.isEmpty {
                    Button(action: startRecording) {
                        Image(systemName: "mic.fill")
                            .font(.title3)
                            .frame(width: 44, height: 44)
                            .contentShape(Circle())
                    }
                    .buttonStyle(.plain)
                    .carrierGlass(in: Circle(), interactive: true)
                    .accessibilityLabel("Gravar mensagem de voz")
                } else {
                    Button(action: send) {
                        Image(systemName: "arrow.up")
                            .font(.title3.weight(.bold))
                            .foregroundStyle(.white)
                            .frame(width: 44, height: 44)
                            .background(canSend ? Color.accentColor : Color.gray, in: Circle())
                    }
                    .buttonStyle(.plain)
                    .disabled(!canSend)
                    .accessibilityLabel("Enviar")
                }
            }
        }
        .padding(.horizontal, 12)
        .padding(.bottom, 8)
        .padding(.top, 6)
    }

    // MARK: Voice

    private var voiceMode: VoiceMode { VoiceMode.forSpreadingFactor(model.radio.spreadingFactor) }
    private var voiceLimit: Int { VoiceMode.maxSeconds(spreadingFactor: model.radio.spreadingFactor) }

    private var recordedPackets: (bytes: Int, packets: Int) {
        let frames = max(1, Int(recorder.elapsed * 1000) / VoiceMode.frameMs)
        let bytes = VoiceContent.contentLength(frames: min(frames, voiceLimit * 1000 / VoiceMode.frameMs), mode: voiceMode)
        return (bytes, PacketBudget.packetsFor(bytes))
    }

    private var recordingBar: some View {
        let cost = recordedPackets
        return HStack(spacing: 10) {
            Button(action: recorder.cancel) {
                Image(systemName: "trash")
                    .font(.title3)
                    .foregroundStyle(CarrierColor.danger)
                    .frame(width: 44, height: 44)
                    .contentShape(Circle())
            }
            .buttonStyle(.plain)
            .accessibilityLabel("Descartar gravação")
            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 6) {
                    Circle().fill(CarrierColor.danger).frame(width: 9, height: 9)
                        .opacity(Int(recorder.elapsed * 2) % 2 == 0 ? 1 : 0.35)
                    Text("\(Formats.duration(Int(recorder.elapsed * 1000))) / \(Formats.duration(voiceLimit * 1000))")
                        .font(.body.monospacedDigit())
                    LevelMeter(level: recorder.level)
                }
                Text("\(Formats.bytes(cost.bytes)) · \(cost.packets) \(cost.packets == 1 ? "pacote" : "pacotes") · Codec 2 \(voiceMode == .mode1200 ? "1200" : "700") bit/s")
                    .font(.caption2.monospacedDigit())
                    .foregroundStyle(cost.packets > 7 ? CarrierColor.warning : .secondary)
            }
            Spacer()
            Button(action: finishRecording) {
                Image(systemName: "arrow.up")
                    .font(.title3.weight(.bold))
                    .foregroundStyle(.white)
                    .frame(width: 44, height: 44)
                    .background(Color.accentColor, in: Circle())
            }
            .buttonStyle(.plain)
            .accessibilityLabel("Enviar mensagem de voz")
        }
        .padding(.leading, 6)
        .padding(.trailing, 6)
        .padding(.vertical, 6)
        .carrierGlass(in: RoundedRectangle(cornerRadius: 28, style: .continuous))
        .padding(.horizontal, 12)
        .padding(.bottom, 8)
        .padding(.top, 6)
    }

    private func startRecording() {
        VoicePlayer.shared.stop()
        composerFocused = false
        Task {
            if let error = await recorder.start(maxSeconds: voiceLimit, onLimit: finishRecording) {
                model.lastError = error
            } else {
                UIImpactFeedbackGenerator(style: .medium).impactOccurred()
            }
        }
    }

    private func finishRecording() {
        let samples = recorder.stop()
        // Under half a second is almost always an accidental tap.
        guard samples.count >= VoiceCodec.sampleRate / 2 else { return }
        model.sendVoice(samples, to: contact.address)
    }

    private func send() {
        guard canSend else { return }
        model.sendText(draft, to: contact.address)
        draft = ""
    }
}

struct PickedPhoto: Identifiable {
    let id = UUID()
    var image: CGImage
}

// MARK: Bubbles

struct MessageBubble: View {
    var message: ChatMessage
    var openPhoto: () -> Void

    private var failed: Bool { message.outgoing && (message.state == .failed || message.state == .notConfirmed) }

    var body: some View {
        HStack {
            if message.outgoing { Spacer(minLength: 56) }
            VStack(alignment: message.outgoing ? .trailing : .leading, spacing: 3) {
                Group {
                    if let file = message.imageFile {
                        photoBubble(file)
                    } else if message.voiceFile != nil {
                        VoiceBubble(message: message)
                    } else {
                        Text(message.text ?? "")
                            .padding(.horizontal, 14)
                            .padding(.vertical, 9)
                            .foregroundStyle(message.outgoing ? Color.white : Color.primary)
                            .background(message.outgoing ? AnyShapeStyle(Color.accentColor) : AnyShapeStyle(Color(uiColor: .secondarySystemBackground)),
                                        in: RoundedRectangle(cornerRadius: 20, style: .continuous))
                            .contextMenu {
                                Button {
                                    UIPasteboard.general.string = message.text
                                } label: {
                                    Label("Copiar", systemImage: "doc.on.doc")
                                }
                            }
                    }
                }
                Text(Formats.caption(message))
                    .font(.caption2)
                    .foregroundStyle(failed ? CarrierColor.danger : .secondary)
                    .multilineTextAlignment(message.outgoing ? .trailing : .leading)
                    .padding(.horizontal, 6)
            }
            if !message.outgoing { Spacer(minLength: 56) }
        }
        .accessibilityElement(children: .combine)
    }

    @ViewBuilder
    private func photoBubble(_ file: String) -> some View {
        let image = UIImage(contentsOfFile: AppPaths.media.appendingPathComponent(file).path)
        let w = CGFloat(message.imageWidth ?? 160), h = CGFloat(message.imageHeight ?? 120)
        let width = min(240, w * 2)
        VStack(spacing: 4) {
            Button(action: openPhoto) {
                Group {
                    if let image {
                        Image(uiImage: image).resizable().interpolation(.high)
                    } else {
                        Rectangle().fill(.quaternary)
                    }
                }
                .aspectRatio(w / h, contentMode: .fit)
                .frame(width: width)
                .clipShape(RoundedRectangle(cornerRadius: 16, style: .continuous))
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
        .background(message.outgoing ? AnyShapeStyle(Color.accentColor) : AnyShapeStyle(Color(uiColor: .secondarySystemBackground)),
                    in: RoundedRectangle(cornerRadius: 20, style: .continuous))
    }
}

// MARK: Photos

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
        NavigationStack {
            Form {
                Section {
                    Image(decorative: image, scale: 1)
                        .resizable()
                        .aspectRatio(contentMode: .fit)
                        .frame(maxWidth: .infinity, maxHeight: 220)
                        .clipShape(RoundedRectangle(cornerRadius: 12))
                        .listRowInsets(EdgeInsets(top: 8, leading: 8, bottom: 8, trailing: 8))
                }
                Section {
                    if preparing {
                        HStack {
                            ProgressView()
                            Text("Preparando…").foregroundStyle(.secondary)
                        }
                    }
                    ForEach(ImageCodec.Quality.allCases) { q in
                        let p = options[q]
                        let enabled = p != nil && (q == .guaranteed || hdAllowed)
                        Button {
                            quality = q
                        } label: {
                            HStack {
                                VStack(alignment: .leading, spacing: 2) {
                                    Text(q.title).foregroundStyle(.primary)
                                    Text(p.map { "\($0.top.width) × \($0.top.height) · \(Formats.bytes($0.layers.reduce(0) { $0 + $1.data.count })) · \($0.packets) pacotes · \(Formats.decimal($0.airtime)) s de ar" } ?? q.detail)
                                        .font(.caption).foregroundStyle(.secondary)
                                }
                                Spacer()
                                if quality == q { Image(systemName: "checkmark").foregroundStyle(Color.accentColor) }
                            }
                        }
                        .disabled(!enabled)
                        .opacity(enabled ? 1 : 0.45)
                    }
                } header: {
                    Text("Qualidade")
                } footer: {
                    VStack(alignment: .leading, spacing: 4) {
                        if !hdAllowed {
                            Text(model.radio.spreadingFactor >= 12 ? "HD fica desligado em SF12, pelo tempo de ar." : "Este iOS não grava AVIF; só a qualidade Garantida está disponível.")
                        }
                        Text("A foto é recodificada sem metadados (local, data, câmera).")
                    }
                }
            }
            .navigationTitle("Enviar para \(contact.name)")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Cancelar") { dismiss() } }
                ToolbarItem(placement: .confirmationAction) {
                    Button("Enviar") {
                        if let p = options[quality] { model.sendPhoto(p, to: contact.address) }
                        dismiss()
                    }
                    .disabled(options[quality] == nil)
                }
            }
        }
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

    @State private var scale: CGFloat = 1
    @GestureState private var pinch: CGFloat = 1

    var body: some View {
        let url = message.imageFile.map { AppPaths.media.appendingPathComponent($0) }
        NavigationStack {
            ZStack {
                Color.black.ignoresSafeArea()
                if let url, let image = UIImage(contentsOfFile: url.path) {
                    Image(uiImage: image)
                        .resizable()
                        .interpolation(.high)
                        .aspectRatio(contentMode: .fit)
                        .scaleEffect(scale * pinch)
                        .gesture(MagnificationGesture()
                            .updating($pinch) { value, state, _ in state = value }
                            .onEnded { scale = min(max(scale * $0, 1), 5) })
                        .onTapGesture(count: 2) { withAnimation { scale = scale > 1 ? 1 : 2.5 } }
                        .accessibilityLabel("Foto")
                }
            }
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button {
                        dismiss()
                    } label: {
                        Label("Fechar", systemImage: "xmark")
                    }
                }
                ToolbarItem(placement: .principal) {
                    VStack(spacing: 0) {
                        Text(message.outgoing ? "Você" : contact.name).font(.headline)
                        Text("\(Formats.shortDay.string(from: message.date)) \(Formats.time.string(from: message.date)) · \(message.imageWidth ?? 0) × \(message.imageHeight ?? 0) · \(Formats.bytes(message.imageBytes ?? 0))")
                            .font(.caption2).opacity(0.8)
                    }
                }
                if let url {
                    ToolbarItem(placement: .primaryAction) {
                        ShareLink(item: url) { Label("Compartilhar", systemImage: "square.and.arrow.up") }
                    }
                }
            }
            .toolbarBackground(.visible, for: .navigationBar)
        }
        .environment(\.colorScheme, .dark)
    }
}

// MARK: Details

/// Path, security and network of a conversation (the Mac's "Detalhes" panel).
struct DetailsSheet: View {
    @EnvironmentObject private var model: AppModel
    @Environment(\.dismiss) private var dismiss
    var contact: Contact
    @State private var showVerify = false
    private var live: Contact { model.contact(contact.address) ?? contact }

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    HStack(spacing: 14) {
                        Avatar(contact: contact, size: 56)
                        VStack(alignment: .leading, spacing: 2) {
                            Text(contact.name).font(.title3.bold())
                            Text(contact.address.addressText).font(.callout.monospaced()).foregroundStyle(.secondary).textSelection(.enabled)
                        }
                    }
                }
                Section("Caminho") {
                    if let last = model.lastReceived(contact.address), let hops = last.hops {
                        LabeledContent("Última mensagem", value: Formats.hops(hops))
                        if let rssi = last.rssi { LabeledContent("RSSI", value: Formats.dbm(rssi)).monospacedDigit() }
                        if let snr = last.snr { LabeledContent("SNR", value: Formats.decimal(snr) + " dB").monospacedDigit() }
                        LabeledContent("Recebida às", value: Formats.time.string(from: last.date))
                    } else {
                        Text("Nada recebido de \(contact.name) ainda.").foregroundStyle(.secondary)
                    }
                }
                Section("Segurança") {
                    VStack(alignment: .leading, spacing: 6) {
                        Text("Número de segurança").font(.caption).foregroundStyle(.secondary)
                        SafetyNumberText(groups: model.safetyNumber(contact), font: .callout.monospaced())
                    }
                    Label(live.verified ? "Verificado" : "Chave não verificada",
                          systemImage: live.verified ? "checkmark.shield.fill" : "exclamationmark.shield")
                        .foregroundStyle(live.verified ? CarrierColor.success : CarrierColor.warning)
                    Button(live.verified ? "Remover verificação…" : "Verificar chave…") { showVerify = true }
                }
                Section("Rede") {
                    if model.isConnected {
                        LabeledContent("Rádio", value: model.radio.summary)
                        LabeledContent("Vizinhos", value: "\(model.neighbors.count)")
                        ForEach(model.neighbors) { n in
                            LabeledContent(n.nodeId.addressText) {
                                Text("\(Formats.dbm(Int(n.rssi))) · \(Formats.decimal(n.snr)) dB")
                                    .foregroundStyle(n.rssi < -115 ? CarrierColor.danger : .secondary)
                            }
                            .font(.caption.monospaced())
                        }
                        LabeledContent("Tempo de ar", value: "\(Int((model.airtimeShare * 100).rounded())) %")
                    } else {
                        Text("Nenhum dispositivo conectado").foregroundStyle(.secondary)
                    }
                }
            }
            .navigationTitle("Detalhes")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) { Button("OK") { dismiss() } }
            }
            .sheet(isPresented: $showVerify) { VerifyKeySheet(contact: model.contact(contact.address) ?? contact) }
        }
    }
}
