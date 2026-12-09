import CarrierCore
import SwiftUI

/// The "Detalhes" inspector: path, security and network of the open conversation.
struct DetailsView: View {
    @EnvironmentObject private var model: AppModel
    @State private var showVerify = false

    var body: some View {
        if let address = model.selected, let contact = model.contact(address) {
            Form {
                Section("Caminho") {
                    if let last = model.lastReceived(address), let hops = last.hops {
                        LabeledContent("Última mensagem", value: Formats.hops(hops))
                        if let rssi = last.rssi { LabeledContent("RSSI", value: Formats.dbm(rssi)).monospacedDigit() }
                        if let snr = last.snr { LabeledContent("SNR", value: Formats.decimal(snr) + " dB").monospacedDigit() }
                        LabeledContent("Recebida às", value: Formats.time.string(from: last.date))
                    } else {
                        Text("Nada recebido de \(contact.name) ainda.").foregroundStyle(.secondary)
                    }
                }
                Section("Segurança") {
                    LabeledContent("Endereço") { Text(contact.address.addressText).font(.body.monospaced()).textSelection(.enabled) }
                    let groups = model.safetyNumber(contact)
                    VStack(alignment: .leading, spacing: 2) {
                        Text("Número de segurança").font(.caption).foregroundStyle(.secondary)
                        Text(groups.prefix(4).joined(separator: " ") + "\n" + groups.suffix(4).joined(separator: " "))
                            .font(.callout.monospaced())
                            .textSelection(.enabled)
                    }
                    Label(contact.verified ? "Verificado" : "Chave não verificada",
                          systemImage: contact.verified ? "checkmark.shield.fill" : "exclamationmark.shield")
                        .foregroundStyle(contact.verified ? CarrierColor.success : CarrierColor.warning)
                    Button(contact.verified ? "Remover verificação…" : "Verificar chave…") { showVerify = true }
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
            .formStyle(.grouped)
            .sheet(isPresented: $showVerify) { VerifyKeySheet(contact: contact) }
        } else {
            Text("Nenhuma conversa aberta").foregroundStyle(.secondary).frame(maxWidth: .infinity, maxHeight: .infinity)
        }
    }
}
