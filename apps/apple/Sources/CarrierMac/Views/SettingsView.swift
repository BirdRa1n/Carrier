import AppKit
import CarrierCore
import CarrierTransport
import CoreImage.CIFilterBuiltins
import SwiftUI

struct SettingsView: View {
    var body: some View {
        TabView {
            DeviceSettings()
                .tabItem { Label("Dispositivo", systemImage: "antenna.radiowaves.left.and.right") }
            AccountSettings()
                .tabItem { Label("Conta", systemImage: "person.crop.circle") }
            UpdateSettings()
                .tabItem { Label("Atualizações", systemImage: "arrow.down.circle") }
            AboutSettings()
                .tabItem { Label("Sobre", systemImage: "info.circle") }
        }
        .frame(width: 600)
    }
}

struct DeviceSettings: View {
    @EnvironmentObject private var model: AppModel
    @State private var kind: ConnectionKind = .bluetooth
    @State private var draft = RadioConfig.default
    @State private var frequencyText = ""

    var body: some View {
        Form {
            Section("Conexão") {
                Picker("Tipo de conexão", selection: $kind) {
                    ForEach(ConnectionKind.allCases) { Text($0.title).tag($0) }
                }
                .pickerStyle(.segmented)
                status
                if kind == .usb { usbList } else { bleList }
            }
            Section {
                LabeledContent("Frequência") {
                    TextField("Frequência", text: $frequencyText)
                        .labelsHidden()
                        .frame(width: 110)
                        .multilineTextAlignment(.trailing)
                    Text("MHz").foregroundStyle(.secondary)
                }
                Picker("Fator de espalhamento", selection: $draft.spreadingFactor) {
                    ForEach(7...12, id: \.self) { Text("SF\($0)").tag(UInt8($0)) }
                }
                Picker("Largura de banda", selection: $draft.bandwidthHz) {
                    ForEach([62_500, 125_000, 250_000, 500_000] as [UInt32], id: \.self) { Text("\(Formats.decimal(Double($0) / 1000)) kHz").tag($0) }
                }
                Stepper(value: $draft.txPowerDbm, in: 2...20) {
                    LabeledContent("Potência", value: "\(draft.txPowerDbm) dBm")
                }
                Label("Todos os nós precisam usar a mesma configuração.", systemImage: "exclamationmark.triangle")
                    .foregroundStyle(CarrierColor.warning)
                HStack {
                    Spacer()
                    Button("Aplicar no dispositivo") {
                        var config = draft
                        if let mhz = Double(frequencyText.replacingOccurrences(of: ",", with: ".")) { config.frequencyHz = UInt32((mhz * 1_000_000).rounded()) }
                        model.applyRadio(config)
                    }
                    .disabled(!model.isConnected)
                }
            } header: {
                Text("Rádio")
            } footer: {
                Text("Confira as regras da Anatel antes de mudar a frequência ou aumentar a potência.").font(.caption)
            }
            Section("Rede") {
                Toggle(isOn: Binding(get: { model.relayEnabled }, set: { model.setRelay($0) })) {
                    Text("Retransmitir mensagens de outros (relé)")
                    Text("O dispositivo repassa pacotes cifrados; ele nunca tem as chaves.")
                }
                LabeledContent("Limite de tempo de ar", value: "10 % por hora (definido no firmware)")
                if let s = model.stats {
                    LabeledContent("Pacotes", value: "\(s.received) recebidos · \(s.transmitted) enviados · \(s.relayed) retransmitidos").monospacedDigit()
                }
            }
        }
        .formStyle(.grouped)
        .frame(minHeight: 560)
        .onAppear {
            kind = model.linkKind ?? .bluetooth
            syncDraft()
            if kind == .bluetooth { model.startBleScan() } else { model.refreshSerialPorts() }
        }
        .onDisappear { model.stopBleScan() }
        .onChange(of: kind) { _, new in
            if new == .bluetooth { model.startBleScan() } else { model.stopBleScan(); model.refreshSerialPorts() }
        }
        .onChange(of: model.radio) { _, _ in syncDraft() }
    }

    private func syncDraft() {
        draft = model.radio
        frequencyText = Formats.decimal(Double(model.radio.frequencyHz) / 1_000_000, digits: 3)
    }

    @ViewBuilder
    private var status: some View {
        let s = DeviceSummary(model)
        HStack(spacing: 10) {
            Circle().fill(s.color).frame(width: 9, height: 9)
            VStack(alignment: .leading, spacing: 2) {
                Text(model.isConnected ? (model.linkName ?? s.title) : s.title).fontWeight(.medium)
                Text(model.isConnected ? deviceLine : s.detail).font(.caption).foregroundStyle(.secondary)
            }
            Spacer()
            if model.isConnected { Button("Desconectar") { model.disconnect() } }
        }
    }

    private var deviceLine: String {
        guard let info = model.deviceInfo else { return "" }
        return "\(info.hardware.name) · nó \(info.nodeId.addressText) · firmware \(info.firmwareVersion)"
    }

    @ViewBuilder
    private var usbList: some View {
        if model.serialPorts.isEmpty {
            Text("Nenhuma porta serial encontrada. Conecte a placa pelo cabo USB.").foregroundStyle(.secondary)
        }
        ForEach(model.serialPorts) { port in
            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text(port.product ?? "Porta serial").fontWeight(.medium)
                    Text("\(port.path) · 115200").font(.caption.monospaced()).foregroundStyle(.secondary)
                }
                Spacer()
                Button(model.linkName == (port.product ?? port.path) && model.isConnected ? "Conectado" : "Conectar") { model.connectSerial(port) }
                    .disabled(model.isConnected && model.linkKind == .usb)
            }
        }
        HStack {
            Text("Feche o monitor serial (PlatformIO, Arduino IDE) antes de conectar: a porta aceita um programa por vez.")
                .font(.caption).foregroundStyle(.secondary)
            Spacer()
            Button("Atualizar lista") { model.refreshSerialPorts() }
        }
    }

    @ViewBuilder
    private var bleList: some View {
        if let why = model.bleAvailability {
            Label(why, systemImage: "exclamationmark.triangle").foregroundStyle(CarrierColor.warning)
        }
        ForEach(model.bleDevices) { device in
            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text(device.name).fontWeight(.medium)
                    Text("BLE · \(Formats.dbm(device.rssi))").font(.caption.monospaced()).foregroundStyle(.secondary)
                }
                Spacer()
                Button("Conectar") { model.connectBle(device.id, name: device.name) }
                    .disabled(model.isConnected && model.linkKind == .bluetooth)
            }
        }
        HStack(spacing: 8) {
            ProgressView().controlSize(.small)
            Text("Procurando dispositivos Carrier por perto… Apenas placas ESP32 têm Bluetooth.").font(.caption).foregroundStyle(.secondary)
        }
    }
}

struct AccountSettings: View {
    @EnvironmentObject private var model: AppModel
    @State private var confirmDelete = false
    @State private var offering = false
    @State private var joining = false

    var body: some View {
        Form {
            if let identity = model.identity {
                Section("Meu código") {
                    MyCodeView(identity: identity.publicIdentity)
                }
            } else {
                Section("Identidade") {
                    Text("Você ainda não tem uma identidade neste Mac.")
                    HStack {
                        Button("Usar código de vínculo…") { joining = true }
                        Button("Criar identidade") { model.createIdentity() }.carrierProminentButton()
                    }
                }
            }
            Section {
                ForEach(model.linkedDevices) { LinkedDeviceRow(device: $0) }
                HStack {
                    Spacer()
                    Button("Vincular novo dispositivo…") { offering = true }
                        .disabled(model.identity == nil)
                        .help("Copia esta identidade, os contatos e as conversas para outro computador ou celular seu, pela mesma rede Wi-Fi.")
                }
            } header: {
                Text("Dispositivos vinculados")
            } footer: {
                Text(model.devicesSummary).font(.caption)
            }
            if model.identity != nil {
                Section {
                    Button("Apagar identidade…", role: .destructive) { confirmDelete = true }
                } footer: {
                    Text("Suas chaves ficam no Keychain deste Mac. Apagar a identidade impede ler mensagens antigas e obriga a trocar códigos de novo.").font(.caption)
                }
            }
        }
        .formStyle(.grouped)
        .frame(minHeight: 420)
        .confirmationDialog("Apagar a identidade deste Mac?", isPresented: $confirmDelete) {
            Button("Apagar identidade", role: .destructive) { model.deleteIdentity() }
        } message: {
            Text("Isso não pode ser desfeito.")
        }
        .sheet(isPresented: $offering) { LinkOfferSheet() }
        .sheet(isPresented: $joining) { LinkJoinSheet() }
    }
}

/// Address, contact code with a copy button, and a QR code.
struct MyCodeView: View {
    var identity: PublicIdentity

    var body: some View {
        HStack(alignment: .top, spacing: 16) {
            if let qr = Self.qr(identity.contactCode) {
                Image(nsImage: qr).interpolation(.none).resizable().frame(width: 132, height: 132)
                    .accessibilityLabel("Código QR do meu contato")
            }
            VStack(alignment: .leading, spacing: 8) {
                LabeledContent("Endereço") { Text(identity.address.addressText).font(.body.monospaced()).textSelection(.enabled) }
                Text(identity.contactCode)
                    .font(.caption.monospaced())
                    .textSelection(.enabled)
                    .fixedSize(horizontal: false, vertical: true)
                Button("Copiar") {
                    NSPasteboard.general.clearContents()
                    NSPasteboard.general.setString(identity.contactCode, forType: .string)
                }
            }
        }
    }

    static func qr(_ text: String) -> NSImage? {
        let filter = CIFilter.qrCodeGenerator()
        filter.message = Data(text.utf8)
        filter.correctionLevel = "M"
        guard let output = filter.outputImage?.transformed(by: CGAffineTransform(scaleX: 6, y: 6)) else { return nil }
        let rep = NSCIImageRep(ciImage: output)
        let image = NSImage(size: rep.size)
        image.addRepresentation(rep)
        return image
    }
}

struct AboutSettings: View {
    @EnvironmentObject private var model: AppModel

    var body: some View {
        Form {
            Section {
                LabeledContent("App", value: Updater.shared.currentVersion)
                LabeledContent("Firmware", value: model.deviceInfo?.firmwareVersion ?? "—")
                LabeledContent("Protocolo", value: "v\(HostLinkClient.supportedProtocolVersion)")
                LabeledContent("Processador", value: Self.architecture)
                LabeledContent("Visual", value: Self.glassAvailable ? "Liquid Glass" : "Clássico (macOS anterior ao 26)")
            } footer: {
                Text("Carrier é software beta e ainda não passou por auditoria independente. As mensagens de voz usam o Codec 2 (LGPL-2.1), de David Rowe e colaboradores.").font(.caption)
            }
        }
        .formStyle(.grouped)
        .frame(minHeight: 300)
    }

    static var architecture: String {
        #if arch(arm64)
        "Apple silicon"
        #else
        "Intel"
        #endif
    }

    static var glassAvailable: Bool {
        if #available(macOS 26, *) { return true }
        return false
    }
}

struct UpdateSettings: View {
    @ObservedObject private var updater = Updater.shared

    var body: some View {
        Form {
            Section {
                LabeledContent("Versão instalada", value: updater.currentVersion)
                HStack(spacing: 10) {
                    statusIcon
                    Text(statusText).foregroundStyle(.secondary)
                    Spacer()
                    if case let .ready(version) = updater.state {
                        Link("Novidades", destination: updater.releasePage(version))
                        Button("Reiniciar e atualizar") { updater.applyAndRestart() }.carrierProminentButton()
                    } else {
                        Button("Procurar atualizações") { Task { await updater.check() } }
                            .disabled(updater.install == nil || updater.state == .checking || isDownloading)
                    }
                }
                Toggle(isOn: $updater.automatic) {
                    Text("Atualizar automaticamente")
                    Text("Procura novas versões no GitHub ao abrir o app e a cada 6 horas, e baixa em segundo plano.")
                }
                .disabled(updater.install == nil)
            } footer: {
                Text("O Carrier está em beta e segue as versões beta. A atualização é instalada quando você reinicia pelo aviso ou sai do app; ele nunca reinicia sozinho, porque uma foto pode estar no meio do envio pelo rádio.")
                    .font(.caption)
            }
        }
        .formStyle(.grouped)
        .frame(minHeight: 300)
    }

    private var isDownloading: Bool {
        if case .downloading = updater.state { return true }
        return false
    }

    @ViewBuilder
    private var statusIcon: some View {
        switch updater.state {
        case .checking, .downloading: ProgressView().controlSize(.small)
        case .ready: Image(systemName: "arrow.down.circle.fill").foregroundStyle(Color.accentColor)
        case .upToDate: Image(systemName: "checkmark.circle.fill").foregroundStyle(CarrierColor.success)
        case .failed: Image(systemName: "wifi.slash").foregroundStyle(.secondary)
        case .unavailable, .idle: Image(systemName: "info.circle").foregroundStyle(.secondary)
        }
    }

    private var statusText: String {
        switch updater.state {
        case let .unavailable(why): why
        case .idle: "Ainda não verificado."
        case .checking: "Procurando…"
        case let .upToDate(date): "Você está na versão mais recente (verificado às \(Formats.time.string(from: date)))."
        case let .downloading(version): "Baixando a versão \(version)…"
        case let .ready(version): "Versão \(version) pronta para instalar."
        case .failed: "Não foi possível verificar agora. Sem internet é normal; o app tenta de novo depois."
        }
    }
}
