import CarrierCore
import CarrierTransport
import SwiftUI

/// Bluetooth connection, radio settings and the mesh. On iPhone the device is reached over BLE
/// only, so it must be an ESP32 board (PROTOCOL.md §3.1).
struct DeviceTab: View {
    @EnvironmentObject private var model: AppModel
    @State private var draft = RadioConfig.default
    @State private var frequencyText = ""
    @FocusState private var frequencyFocused: Bool
    /// Scan only while this tab is on screen: TabView keeps the view alive on other tabs.
    @State private var visible = false

    var body: some View {
        NavigationStack {
            Form {
                statusSection
                if !model.isConnected { nearbySection }
                radioSection
                networkSection
            }
            .navigationTitle("Dispositivo")
            .toolbar {
                ToolbarItemGroup(placement: .keyboard) {
                    Spacer()
                    Button("OK") { frequencyFocused = false }
                }
            }
            .onAppear {
                visible = true
                syncDraft()
                if !model.isConnected { model.startBleScan() }
            }
            .onDisappear {
                visible = false
                model.stopBleScan()
            }
            .onChange(of: model.isConnected) { _, connected in
                if connected { model.stopBleScan() } else if visible { model.startBleScan() }
            }
            .onChange(of: model.radio) { _, _ in syncDraft() }
        }
    }

    private func syncDraft() {
        draft = model.radio
        frequencyText = Formats.decimal(Double(model.radio.frequencyHz) / 1_000_000, digits: 3)
    }

    private var statusSection: some View {
        let s = DeviceSummary(model)
        return Section {
            HStack(spacing: 12) {
                Image(systemName: model.isConnected ? "antenna.radiowaves.left.and.right" : "antenna.radiowaves.left.and.right.slash")
                    .font(.title2)
                    .foregroundStyle(.white)
                    .frame(width: 48, height: 48)
                    .background(s.color.gradient, in: RoundedRectangle(cornerRadius: 12, style: .continuous))
                    .accessibilityHidden(true)
                VStack(alignment: .leading, spacing: 2) {
                    Text(model.isConnected ? (model.linkName ?? s.title) : s.title).font(.headline)
                    Text(model.isConnected ? deviceLine : s.detail).font(.caption).foregroundStyle(.secondary)
                }
            }
            .padding(.vertical, 4)
            if case .connecting = model.deviceState {
                HStack { ProgressView(); Text("Conectando…").foregroundStyle(.secondary) }
            }
            if model.isConnected {
                VStack(alignment: .leading, spacing: 6) {
                    ProgressView(value: model.airtimeShare)
                        .tint(model.airtimeShare > 0.8 ? CarrierColor.warning : .accentColor)
                    Text("Tempo de ar: \(Int((model.airtimeShare * 100).rounded())) % do limite da última hora")
                        .font(.caption).foregroundStyle(.secondary)
                }
                Button("Desconectar", role: .destructive) { model.disconnect() }
            }
        } header: {
            Text("Conexão")
        }
    }

    private var deviceLine: String {
        guard let info = model.deviceInfo else { return "" }
        return "\(info.hardware.name) · nó \(info.nodeId.addressText) · firmware \(info.firmwareVersion)"
    }

    private var nearbySection: some View {
        Section {
            if let why = model.bleAvailability {
                Label(why, systemImage: "exclamationmark.triangle").foregroundStyle(CarrierColor.warning)
            }
            ForEach(model.bleDevices.sorted { $0.rssi > $1.rssi }) { device in
                Button {
                    model.connectBle(device.id, name: device.name)
                } label: {
                    HStack {
                        Image(systemName: "dot.radiowaves.left.and.right").foregroundStyle(Color.accentColor)
                        VStack(alignment: .leading, spacing: 2) {
                            Text(device.name).fontWeight(.medium).foregroundStyle(.primary)
                            Text("BLE · \(Formats.dbm(device.rssi))").font(.caption.monospaced()).foregroundStyle(.secondary)
                        }
                        Spacer()
                        Text("Conectar").foregroundStyle(Color.accentColor)
                    }
                }
                .disabled(isConnecting)
            }
            HStack(spacing: 10) {
                ProgressView()
                Text("Procurando dispositivos Carrier por perto…").font(.subheadline).foregroundStyle(.secondary)
            }
        } header: {
            Text("Dispositivos por perto")
        } footer: {
            Text("O iPhone conecta só por Bluetooth, então a placa precisa ser uma ESP32. Placas ESP8266 funcionam pelo cabo USB no Mac ou no Windows.")
        }
    }

    private var isConnecting: Bool {
        if case .connecting = model.deviceState { return true }
        return false
    }

    private var radioSection: some View {
        Section {
            LabeledContent("Frequência") {
                HStack(spacing: 4) {
                    TextField("Frequência", text: $frequencyText)
                        .keyboardType(.decimalPad)
                        .multilineTextAlignment(.trailing)
                        .focused($frequencyFocused)
                        .frame(maxWidth: 120)
                    Text("MHz").foregroundStyle(.secondary)
                }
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
                .font(.subheadline)
                .foregroundStyle(CarrierColor.warning)
            Button("Aplicar no dispositivo") {
                frequencyFocused = false
                var config = draft
                if let mhz = Double(frequencyText.replacingOccurrences(of: ",", with: ".")) { config.frequencyHz = UInt32((mhz * 1_000_000).rounded()) }
                model.applyRadio(config)
            }
            .disabled(!model.isConnected)
        } header: {
            Text("Rádio")
        } footer: {
            Text("Confira as regras da Anatel antes de mudar a frequência ou aumentar a potência.")
        }
    }

    private var networkSection: some View {
        Section {
            Toggle(isOn: Binding(get: { model.relayEnabled }, set: { model.setRelay($0) })) {
                VStack(alignment: .leading, spacing: 2) {
                    Text("Retransmitir mensagens de outros")
                    Text("O dispositivo repassa pacotes cifrados; ele nunca tem as chaves.").font(.caption).foregroundStyle(.secondary)
                }
            }
            LabeledContent("Limite de tempo de ar", value: "10 % por hora")
            if let s = model.stats {
                LabeledContent("Recebidos", value: "\(s.received)").monospacedDigit()
                LabeledContent("Enviados", value: "\(s.transmitted)").monospacedDigit()
                LabeledContent("Retransmitidos", value: "\(s.relayed)").monospacedDigit()
            }
            if model.isConnected {
                if model.neighbors.isEmpty {
                    Text("Nenhum vizinho ouvido ainda.").foregroundStyle(.secondary)
                }
                ForEach(model.neighbors) { n in
                    LabeledContent {
                        Text("\(Formats.dbm(Int(n.rssi))) · \(Formats.decimal(n.snr)) dB")
                            .foregroundStyle(n.rssi < -115 ? CarrierColor.danger : .secondary)
                    } label: {
                        Label(n.nodeId.addressText, systemImage: "point.3.connected.trianglepath.dotted")
                    }
                    .font(.callout.monospaced())
                }
            }
        } header: {
            Text("Rede")
        }
    }
}
