import CarrierCore
import SwiftUI

/// My code, adding a contact and the safety numbers (docs/design/THEMES.md, "Contacts screen").
struct ContactsView: View {
    @EnvironmentObject private var model: AppModel
    @State private var name = ""
    @State private var code = ""
    @State private var result: (ok: Bool, text: String)?

    var body: some View {
        Form {
            Section {
                Text("Troque códigos por um canal confiável (pessoalmente, por QR). Depois confira se o número de segurança é igual nos dois aparelhos.")
                    .foregroundStyle(.secondary)
            }
            Section("Meu código") {
                if let identity = model.identity {
                    MyCodeView(identity: identity.publicIdentity)
                } else {
                    HStack {
                        Text("Você ainda não tem uma identidade.")
                        Spacer()
                        Button("Criar identidade") { model.createIdentity() }.carrierProminentButton()
                    }
                }
            }
            Section("Adicionar contato") {
                TextField("Nome", text: $name)
                TextField("Código", text: $code, prompt: Text("carrier:v0:…"), axis: .vertical)
                    .font(.body.monospaced())
                    .lineLimit(2...4)
                HStack {
                    if let result {
                        Label(result.text, systemImage: result.ok ? "checkmark.circle.fill" : "xmark.octagon.fill")
                            .foregroundStyle(result.ok ? CarrierColor.success : CarrierColor.danger)
                    }
                    Spacer()
                    Button("Adicionar") {
                        if let error = model.addContact(name: name, code: code) {
                            result = (false, error)
                        } else {
                            result = (true, "\(name) foi adicionado.")
                            name = ""
                            code = ""
                        }
                    }
                    .carrierProminentButton()
                    .disabled(model.identity == nil || code.isEmpty)
                }
            }
            Section("Meus contatos") {
                if model.contacts.isEmpty {
                    Text("Nenhum contato ainda.").foregroundStyle(.secondary)
                }
                ForEach(model.contacts) { contact in
                    HStack(alignment: .top, spacing: 12) {
                        Avatar(contact: contact, size: 36)
                        VStack(alignment: .leading, spacing: 3) {
                            HStack {
                                Text(contact.name).fontWeight(.semibold)
                                Text(contact.address.addressText).font(.caption.monospaced()).foregroundStyle(.secondary)
                            }
                            Text(model.safetyNumber(contact).joined(separator: " "))
                                .font(.caption.monospaced())
                                .textSelection(.enabled)
                            Label(contact.verified ? "Verificado" : "Não verificado", systemImage: contact.verified ? "checkmark.shield.fill" : "exclamationmark.shield")
                                .font(.caption)
                                .foregroundStyle(contact.verified ? CarrierColor.success : CarrierColor.warning)
                        }
                        Spacer()
                        Button(contact.verified ? "Remover verificação" : "Os números são iguais") { model.setVerified(contact.address, !contact.verified) }
                    }
                    .padding(.vertical, 2)
                }
            }
        }
        .formStyle(.grouped)
        .navigationTitle("Contatos")
    }
}
