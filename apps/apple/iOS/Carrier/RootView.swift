import CarrierCore
import SwiftUI

/// Four tabs: Conversas, Contatos, Dispositivo, Ajustes (docs/design/IOS.md).
struct RootView: View {
    @EnvironmentObject private var model: AppModel
    @EnvironmentObject private var navigation: Navigation

    var body: some View {
        Group {
            if model.identity == nil {
                WelcomeView()
            } else {
                tabs
            }
        }
        .sheet(isPresented: $navigation.joiningLink) { LinkJoinSheet() }
        .alert("Carrier", isPresented: Binding(get: { model.lastError != nil }, set: { if !$0 { model.lastError = nil } })) {
            Button("OK", role: .cancel) {}
        } message: {
            Text(model.lastError ?? "")
        }
        // A tap on a notification selects the conversation; show it.
        .onChange(of: model.selected) { _, new in
            if new != nil { navigation.tab = .conversations }
        }
    }

    private var tabs: some View {
        TabView(selection: $navigation.tab) {
            ConversationsTab()
                .tabItem { Label("Conversas", systemImage: "bubble.left.and.bubble.right") }
                .tag(RootTab.conversations)
                .badge(model.unread.count)
            ContactsTab()
                .tabItem { Label("Contatos", systemImage: "person.2") }
                .tag(RootTab.contacts)
            DeviceTab()
                .tabItem { Label("Dispositivo", systemImage: "antenna.radiowaves.left.and.right") }
                .tag(RootTab.device)
                .badge(model.isConnected ? nil : Text("!"))
            SettingsTab()
                .tabItem { Label("Ajustes", systemImage: "gearshape") }
                .tag(RootTab.settings)
        }
    }
}

/// First launch: create the identity, or receive it from another device with a link code.
struct WelcomeView: View {
    @EnvironmentObject private var model: AppModel
    @EnvironmentObject private var navigation: Navigation

    var body: some View {
        VStack(spacing: 24) {
            Spacer()
            Image(systemName: "antenna.radiowaves.left.and.right")
                .font(.system(size: 56, weight: .semibold))
                .foregroundStyle(.white)
                .frame(width: 112, height: 112)
                .background(LinearGradient(colors: [Color(red: 0.16, green: 0.55, blue: 0.95), Color(red: 0, green: 0.33, blue: 0.68)],
                                           startPoint: .top, endPoint: .bottom),
                            in: RoundedRectangle(cornerRadius: 26, style: .continuous))
                .accessibilityHidden(true)
            VStack(spacing: 10) {
                Text("Bem-vindo ao Carrier").font(.largeTitle.bold()).multilineTextAlignment(.center)
                Text("Mensagens cifradas de ponta a ponta pelo rádio LoRa, sem internet e sem operadora.")
                    .font(.title3)
                    .foregroundStyle(.secondary)
                    .multilineTextAlignment(.center)
            }
            VStack(alignment: .leading, spacing: 14) {
                Feature(icon: "key.fill", text: "Suas chaves são criadas e guardadas neste iPhone. O dispositivo LoRa nunca as vê.")
                Feature(icon: "antenna.radiowaves.left.and.right", text: "Conecte uma placa ESP32 com Ra-01 por Bluetooth.")
                Feature(icon: "qrcode", text: "Troque códigos com seus contatos pessoalmente, por QR code.")
            }
            .padding(.top, 8)
            Spacer()
            Button {
                model.createIdentity()
            } label: {
                Text("Criar identidade").font(.headline).frame(maxWidth: .infinity).padding(.vertical, 6)
            }
            .carrierProminentButton()
            .controlSize(.large)
            Button("Já uso o Carrier em outro dispositivo") { navigation.joiningLink = true }
                .font(.subheadline.weight(.medium))
        }
        .padding(28)
        .frame(maxWidth: 520)
    }

    private struct Feature: View {
        var icon: String
        var text: String
        var body: some View {
            HStack(alignment: .top, spacing: 14) {
                Image(systemName: icon).font(.title3).foregroundStyle(Color.accentColor).frame(width: 28)
                Text(text).fixedSize(horizontal: false, vertical: true)
            }
        }
    }
}
