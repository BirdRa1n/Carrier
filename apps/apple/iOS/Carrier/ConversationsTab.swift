import CarrierCore
import SwiftUI

/// The conversation list, with the device's state on top.
struct ConversationsTab: View {
    @EnvironmentObject private var model: AppModel
    @EnvironmentObject private var navigation: Navigation
    @State private var path: [UInt32] = []
    @State private var search = ""
    @State private var deleting: Contact?

    private var sorted: [Contact] {
        let list = model.contacts.sorted { (model.lastMessage($0.address)?.date ?? $0.addedAt) > (model.lastMessage($1.address)?.date ?? $1.addedAt) }
        guard !search.isEmpty else { return list }
        return list.filter { $0.name.localizedCaseInsensitiveContains(search) || $0.address.addressText.localizedCaseInsensitiveContains(search) }
    }

    var body: some View {
        NavigationStack(path: $path) {
            Group {
                if model.contacts.isEmpty {
                    ContentUnavailableView {
                        Label("Nenhum contato ainda", systemImage: "person.2")
                    } description: {
                        Text("Troque códigos com alguém pessoalmente, por QR code, para começar a conversar.")
                    } actions: {
                        Button("Adicionar contato") { navigation.tab = .contacts }.carrierProminentButton()
                    }
                } else {
                    list
                }
            }
            .navigationTitle("Conversas")
            .navigationDestination(for: UInt32.self) { address in
                if let contact = model.contact(address) {
                    ConversationScreen(contact: contact)
                }
            }
            .toolbar {
                ToolbarItem(placement: .topBarTrailing) {
                    Button {
                        navigation.tab = .contacts
                    } label: {
                        Label("Adicionar contato", systemImage: "person.badge.plus")
                    }
                }
            }
        }
        .onChange(of: model.selected) { _, new in
            if let new, path.last != new { path = [new] }
        }
        .onAppear {
            if let open = model.selected, path.last != open { path = [open] }
        }
    }

    private var list: some View {
        List {
            Section {
                DeviceStatusRow()
            }
            Section {
                ForEach(sorted) { contact in
                    NavigationLink(value: contact.address) {
                        ConversationRow(contact: contact)
                    }
                    .swipeActions(edge: .trailing) {
                        Button(role: .destructive) {
                            deleting = contact
                        } label: {
                            Label("Apagar", systemImage: "trash")
                        }
                    }
                    .swipeActions(edge: .leading) {
                        if model.unread.contains(contact.address) {
                            Button {
                                model.unread.remove(contact.address)
                            } label: {
                                Label("Marcar como lida", systemImage: "envelope.open")
                            }
                            .tint(.accentColor)
                        }
                    }
                    .contextMenu {
                        Button {
                            model.setVerified(contact.address, !contact.verified)
                        } label: {
                            Label(contact.verified ? "Remover verificação" : "Marcar como verificado",
                                  systemImage: contact.verified ? "shield.slash" : "checkmark.shield")
                        }
                        Button(role: .destructive) {
                            deleting = contact
                        } label: {
                            Label("Apagar conversa e contato", systemImage: "trash")
                        }
                    }
                }
            }
        }
        .searchable(text: $search, prompt: "Buscar")
        .confirmationDialog("Apagar \(deleting?.name ?? "")?", isPresented: Binding(get: { deleting != nil }, set: { if !$0 { deleting = nil } }),
                            titleVisibility: .visible) {
            Button("Apagar conversa e contato", role: .destructive) {
                if let c = deleting { model.removeContact(c.address) }
                deleting = nil
            }
        } message: {
            Text("A conversa e o contato saem deste iPhone. Para conversar de novo, vocês terão que trocar códigos outra vez.")
        }
    }
}

struct ConversationRow: View {
    @EnvironmentObject private var model: AppModel
    var contact: Contact

    var body: some View {
        let last = model.lastMessage(contact.address)
        let unread = model.unread.contains(contact.address)
        HStack(spacing: 12) {
            Avatar(contact: contact, size: 46)
            VStack(alignment: .leading, spacing: 3) {
                HStack(spacing: 4) {
                    Text(contact.name).fontWeight(.semibold).lineLimit(1)
                    if contact.verified {
                        Image(systemName: "checkmark.shield.fill").font(.caption).foregroundStyle(CarrierColor.success)
                            .accessibilityLabel("Verificado")
                    }
                    Spacer()
                    if let last {
                        Text(Formats.listTime(last.date)).font(.caption)
                            .foregroundStyle(unread ? Color.accentColor : .secondary)
                    }
                }
                HStack(alignment: .top) {
                    Text(preview(last)).font(.subheadline).foregroundStyle(.secondary).lineLimit(2)
                    Spacer()
                    if unread {
                        Circle().fill(Color.accentColor).frame(width: 10, height: 10).padding(.top, 4)
                            .accessibilityLabel("Não lida")
                    }
                }
            }
        }
        .padding(.vertical, 2)
    }

    private func preview(_ m: ChatMessage?) -> String {
        if let p = model.incoming[contact.address] { return "Recebendo: pedaço \(p.received) de \(p.count)…" }
        guard let m else { return contact.address.addressText }
        return m.outgoing ? "Você: \(m.summary)" : m.summary
    }
}
