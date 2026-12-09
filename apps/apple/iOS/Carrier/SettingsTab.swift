import CarrierCore
import SwiftUI
import UIKit

/// Account, notifications and "Sobre".
struct SettingsTab: View {
    @EnvironmentObject private var model: AppModel
    @EnvironmentObject private var navigation: Navigation
    @State private var confirmDelete = false
    @State private var offering = false

    var body: some View {
        NavigationStack {
            Form {
                if let identity = model.identity {
                    Section {
                        LabeledContent("Endereço") {
                            Text(identity.address.addressText).font(.body.monospaced()).textSelection(.enabled)
                        }
                        Button {
                            navigation.tab = .contacts
                        } label: {
                            Label("Mostrar meu código", systemImage: "qrcode")
                        }
                    } header: {
                        Text("Identidade")
                    } footer: {
                        Text("Suas chaves ficam no Keychain deste iPhone e não entram em backups. Só vão para outro aparelho seu se você o vincular.")
                    }
                    Section {
                        ForEach(model.linkedDevices) { LinkedDeviceRow(device: $0) }
                        Button {
                            offering = true
                        } label: {
                            Label("Vincular novo dispositivo", systemImage: "plus.circle")
                        }
                    } header: {
                        Text("Dispositivos vinculados")
                    } footer: {
                        Text(model.devicesSummary + " O outro aparelho recebe a identidade, os contatos e as conversas pela mesma rede Wi-Fi.")
                    }
                }
                Section {
                    Button {
                        if let url = URL(string: UIApplication.openNotificationSettingsURLString) { UIApplication.shared.open(url) }
                    } label: {
                        Label("Notificações", systemImage: "bell.badge")
                    }
                    Button {
                        if let url = URL(string: UIApplication.openSettingsURLString) { UIApplication.shared.open(url) }
                    } label: {
                        Label("Permissões (Bluetooth, microfone, câmera)", systemImage: "hand.raised")
                    }
                } header: {
                    Text("Sistema")
                } footer: {
                    Text("Com o Bluetooth ligado, o Carrier continua recebendo mensagens em segundo plano e avisa por notificação.")
                }
                Section {
                    LabeledContent("App", value: AppVersion.text)
                    LabeledContent("Firmware", value: model.deviceInfo?.firmwareVersion ?? "—")
                    LabeledContent("Protocolo", value: "v\(HostLinkClient.supportedProtocolVersion)")
                    LabeledContent("Visual", value: Self.glassAvailable ? "Liquid Glass" : "Clássico (iOS anterior ao 26)")
                } header: {
                    Text("Sobre")
                } footer: {
                    Text("Carrier é software beta e ainda não passou por auditoria independente. As mensagens de voz usam o Codec 2 (LGPL-2.1), de David Rowe e colaboradores.")
                }
                Section {
                    Button("Apagar identidade…", role: .destructive) { confirmDelete = true }
                } footer: {
                    Text("Apagar a identidade impede ler mensagens novas dos seus contatos e obriga a trocar códigos de novo.")
                }
            }
            .navigationTitle("Ajustes")
            .sheet(isPresented: $offering) { LinkOfferSheet().presentationDetents([.large]) }
            .confirmationDialog("Apagar a identidade deste iPhone?", isPresented: $confirmDelete, titleVisibility: .visible) {
                Button("Apagar identidade", role: .destructive) { model.deleteIdentity() }
            } message: {
                Text("Isso não pode ser desfeito.")
            }
        }
    }

    static var glassAvailable: Bool {
        if #available(iOS 26, *) { return true }
        return false
    }
}
