import CarrierCore
import SwiftUI

/// Proposal A: conversations on the left, the conversation in the centre, "Detalhes" on the right.
struct MainView: View {
    @EnvironmentObject private var model: AppModel
    @AppStorage("inspector.visible") private var showInspector = false
    @State private var joining = false

    var body: some View {
        NavigationSplitView {
            SidebarView()
                .navigationSplitViewColumnWidth(min: 240, ideal: 280, max: 360)
        } detail: {
            detail
                .safeAreaInset(edge: .top, spacing: 0) { UpdateBanner() }
        }
        .inspector(isPresented: $showInspector) {
            DetailsView()
                .inspectorColumnWidth(min: 240, ideal: 260, max: 340)
        }
        .toolbar {
            ToolbarItem(placement: .primaryAction) {
                Button {
                    showInspector.toggle()
                } label: {
                    Label("Detalhes", systemImage: "sidebar.right")
                }
                .help("Detalhes")
                .disabled(model.selected == nil)
            }
        }
        .sheet(isPresented: $joining) { LinkJoinSheet() }
        .alert("Carrier", isPresented: Binding(get: { model.lastError != nil }, set: { if !$0 { model.lastError = nil } })) {
            Button("OK", role: .cancel) {}
        } message: {
            Text(model.lastError ?? "")
        }
    }

    @ViewBuilder
    private var detail: some View {
        if model.identity == nil {
            EmptyStateView(icon: "person.crop.circle.badge.plus", title: "Crie sua identidade",
                           message: "Ela gera suas chaves neste Mac. Nada sai daqui sem estar cifrado. Se você já usa o Carrier em outro dispositivo, receba a identidade dele com um código de vínculo.") {
                HStack {
                    Button("Usar código de vínculo…") { joining = true }
                    Button("Criar identidade") { model.createIdentity() }.carrierProminentButton()
                }
            }
        } else if model.contacts.isEmpty {
            EmptyStateView(icon: "person.2", title: "Nenhum contato ainda",
                           message: "Troque códigos com alguém por um canal confiável para começar a conversar.") {
                OpenContactsButton(title: "Adicionar contato")
            }
        } else if let address = model.selected, let contact = model.contact(address) {
            ConversationView(contact: contact)
                .id(address)
        } else {
            EmptyStateView(icon: "bubble.left.and.bubble.right", title: "Escolha uma conversa", message: "Suas conversas ficam à esquerda.") { EmptyView() }
        }
    }
}

struct EmptyStateView<Actions: View>: View {
    var icon: String
    var title: String
    var message: String
    @ViewBuilder var actions: Actions

    var body: some View {
        if #available(macOS 14, *) {
            ContentUnavailableView {
                Label(title, systemImage: icon)
            } description: {
                Text(message)
            } actions: {
                actions
            }
        }
    }
}

struct OpenContactsButton: View {
    @Environment(\.openWindow) private var openWindow
    var title: String

    var body: some View {
        Button(title) { openWindow(id: "contacts") }.carrierProminentButton()
    }
}

// MARK: Sidebar

struct SidebarView: View {
    @EnvironmentObject private var model: AppModel
    @Environment(\.openWindow) private var openWindow
    @State private var search = ""

    private var filtered: [Contact] {
        let list = model.contacts.sorted { (model.lastMessage($0.address)?.date ?? $0.addedAt) > (model.lastMessage($1.address)?.date ?? $1.addedAt) }
        guard !search.isEmpty else { return list }
        return list.filter { $0.name.localizedCaseInsensitiveContains(search) || $0.address.addressText.localizedCaseInsensitiveContains(search) }
    }

    var body: some View {
        List(selection: $model.selected) {
            Section("Conversas") {
                ForEach(filtered) { contact in
                    ConversationRow(contact: contact)
                        .tag(contact.address)
                        .contextMenu {
                            Button(contact.verified ? "Remover verificação" : "Marcar como verificado") { model.setVerified(contact.address, !contact.verified) }
                            Divider()
                            Button("Apagar conversa e contato", role: .destructive) { model.removeContact(contact.address) }
                        }
                }
            }
        }
        .listStyle(.sidebar)
        .searchable(text: $search, placement: .sidebar, prompt: "Buscar")
        .onChange(of: model.selected) { _, new in
            if let new { model.unread.remove(new) }
        }
        .safeAreaInset(edge: .bottom) {
            DeviceCard()
                .padding(10)
        }
        .toolbar {
            ToolbarItem {
                Button {
                    openWindow(id: "contacts")
                } label: {
                    Label("Contatos", systemImage: "person.badge.plus")
                }
                .help("Contatos e meu código")
            }
        }
    }
}

struct ConversationRow: View {
    @EnvironmentObject private var model: AppModel
    var contact: Contact

    var body: some View {
        let last = model.lastMessage(contact.address)
        HStack(spacing: 10) {
            Avatar(contact: contact)
            VStack(alignment: .leading, spacing: 2) {
                HStack {
                    Text(contact.name).fontWeight(.semibold).lineLimit(1)
                    Spacer()
                    if let last { Text(Formats.listTime(last.date)).font(.caption).foregroundStyle(.secondary) }
                }
                HStack {
                    Text(preview(last)).font(.callout).foregroundStyle(.secondary).lineLimit(1)
                    Spacer()
                    if model.unread.contains(contact.address) {
                        Circle().fill(Color.accentColor).frame(width: 8, height: 8).accessibilityLabel("Não lida")
                    }
                }
            }
        }
        .padding(.vertical, 3)
    }

    private func preview(_ m: ChatMessage?) -> String {
        if let p = model.incoming[contact.address] { return "Recebendo: pedaço \(p.received) de \(p.count)…" }
        guard let m else { return contact.address.addressText }
        let body = m.summary
        return m.outgoing ? "Você: \(body)" : body
    }
}

struct DeviceCard: View {
    @EnvironmentObject private var model: AppModel
    @Environment(\.openSettings) private var openSettings

    var body: some View {
        let s = DeviceSummary(model)
        Button {
            openSettings()
        } label: {
            VStack(alignment: .leading, spacing: 6) {
                HStack(spacing: 8) {
                    Circle().fill(s.color).frame(width: 8, height: 8)
                    Text(s.title).fontWeight(.semibold).lineLimit(1)
                    Spacer()
                    if model.isConnected {
                        Image(systemName: model.linkKind == .bluetooth ? "dot.radiowaves.left.and.right" : "cable.connector")
                            .accessibilityLabel(model.linkKind == .bluetooth ? "Bluetooth" : "USB")
                    }
                }
                Text(s.detail).font(.caption).foregroundStyle(.secondary).lineLimit(2)
                if model.isConnected {
                    ProgressView(value: model.airtimeShare)
                        .tint(model.airtimeShare > 0.8 ? CarrierColor.warning : .accentColor)
                    Text("Tempo de ar: \(Int((model.airtimeShare * 100).rounded())) % do limite da última hora")
                        .font(.caption2).foregroundStyle(.secondary)
                }
            }
            .padding(12)
            .frame(maxWidth: .infinity, alignment: .leading)
            .contentShape(RoundedRectangle(cornerRadius: 14))
        }
        .buttonStyle(.plain)
        .carrierGlass(in: RoundedRectangle(cornerRadius: 14), interactive: true)
        .help("Ajustes do dispositivo")
    }
}

/// "Atualização pronta" banner, shown when an update has been downloaded (docs/UPDATES.md).
struct UpdateBanner: View {
    @ObservedObject private var updater = Updater.shared
    @State private var dismissed: String?

    var body: some View {
        if case let .ready(version) = updater.state, dismissed != version {
            HStack(spacing: 10) {
                Image(systemName: "arrow.down.circle.fill").foregroundStyle(Color.accentColor)
                VStack(alignment: .leading, spacing: 1) {
                    Text("Atualização pronta").fontWeight(.medium)
                    Text("Carrier \(version) será instalado quando você reiniciar ou sair do app.")
                        .font(.caption).foregroundStyle(.secondary)
                }
                Spacer()
                Link("Novidades", destination: updater.releasePage(version))
                Button("Depois") { dismissed = version }
                Button("Reiniciar e atualizar") { updater.applyAndRestart() }
                    .carrierProminentButton()
            }
            .padding(.horizontal, 14)
            .padding(.vertical, 8)
            .carrierGlass(in: RoundedRectangle(cornerRadius: 14))
            .padding(.horizontal, 18)
            .padding(.top, 8)
        }
    }
}
