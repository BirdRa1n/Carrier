import AppKit
import CarrierCore
import SwiftUI

/// The menu bar extra: device status, recent messages and a quick reply. Works with the window closed.
struct MenuBarView: View {
    @EnvironmentObject private var model: AppModel
    @Environment(\.openWindow) private var openWindow
    @Environment(\.openSettings) private var openSettings
    @State private var reply = ""

    private var recent: [ChatMessage] {
        Array(model.messages.values.compactMap(\.last).sorted { $0.date > $1.date }.prefix(3))
    }

    /// The contact who wrote last; the quick reply goes to them.
    private var replyTarget: Contact? {
        model.messages.values.compactMap { $0.last { !$0.outgoing } }.max { $0.date < $1.date }.flatMap { model.contact($0.contact) }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            header
            if model.isConnected { tiles }
            if !recent.isEmpty {
                Text("Recentes").font(.caption).fontWeight(.semibold).foregroundStyle(.secondary)
                ForEach(recent) { m in
                    if let c = model.contact(m.contact) {
                        Button {
                            open(c.address)
                        } label: {
                            HStack(spacing: 10) {
                                Avatar(contact: c, size: 30)
                                VStack(alignment: .leading, spacing: 1) {
                                    HStack {
                                        Text(c.name).fontWeight(.semibold)
                                        Spacer()
                                        Text(Formats.listTime(m.date)).font(.caption).foregroundStyle(.secondary)
                                    }
                                    Text((m.outgoing ? "Você: " : "") + (m.text ?? "Foto")).font(.callout).foregroundStyle(.secondary).lineLimit(1)
                                }
                            }
                            .contentShape(Rectangle())
                        }
                        .buttonStyle(.plain)
                    }
                }
            }
            if let target = replyTarget { quickReply(target) }
            Divider()
            HStack {
                Button("Abrir Carrier") { open(nil) }
                Spacer()
                Button("Ajustes…") {
                    NSApp.activate(ignoringOtherApps: true)
                    openSettings()
                }
                Button("Sair") { NSApp.terminate(nil) }
            }
            .buttonStyle(.borderless)
        }
        .padding(14)
        .frame(width: 340)
    }

    private var header: some View {
        let s = DeviceSummary(model)
        return HStack(spacing: 10) {
            Circle().fill(s.color).frame(width: 10, height: 10)
            VStack(alignment: .leading, spacing: 1) {
                Text(s.title).fontWeight(.semibold)
                Text(s.detail).font(.caption).foregroundStyle(.secondary).lineLimit(2)
            }
            Spacer()
            if model.isConnected {
                Toggle("Relé", isOn: Binding(get: { model.relayEnabled }, set: { model.setRelay($0) }))
                    .toggleStyle(.switch)
                    .labelsHidden()
                    .help("Retransmitir mensagens de outros")
            }
        }
    }

    private var tiles: some View {
        HStack(spacing: 6) {
            tile("Melhor sinal", model.neighbors.map(\.rssi).max().map { Formats.dbm(Int($0)) } ?? "—")
            tile("Tempo de ar", "\(Int((model.airtimeShare * 100).rounded())) %")
            tile("Vizinhos", "\(model.neighbors.count)")
        }
    }

    private func tile(_ title: String, _ value: String) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            Text(title).font(.caption2).foregroundStyle(.secondary)
            Text(value).font(.callout.monospacedDigit()).fontWeight(.medium)
        }
        .padding(8)
        .frame(maxWidth: .infinity, alignment: .leading)
        .carrierGlass(in: RoundedRectangle(cornerRadius: 10))
    }

    private func quickReply(_ target: Contact) -> some View {
        HStack(spacing: 6) {
            TextField("Responder a \(target.name.split(separator: " ").first.map(String.init) ?? target.name)…", text: $reply)
                .textFieldStyle(.plain)
                .onSubmit { send(target) }
            Button {
                send(target)
            } label: {
                Image(systemName: "arrow.up").fontWeight(.bold)
            }
            .carrierProminentButton()
            .buttonBorderShape(.circle)
            .disabled(reply.trimmingCharacters(in: .whitespaces).isEmpty)
            .accessibilityLabel("Enviar")
        }
        .padding(.leading, 12)
        .padding(4)
        .carrierGlass(in: Capsule())
    }

    private func send(_ target: Contact) {
        model.sendText(reply, to: target.address)
        reply = ""
    }

    private func open(_ address: UInt32?) {
        if let address { model.selected = address }
        NSApp.activate(ignoringOtherApps: true)
        openWindow(id: "main")
    }
}
