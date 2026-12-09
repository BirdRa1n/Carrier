import CarrierCore
import SwiftUI

// The two sheets of device linking (PROTOCOL.md §7, D-029, D-030), shared by the macOS and iOS apps.

enum LinkText {
    static let codeLifetime: TimeInterval = 5 * 60

    #if os(macOS)
    static let networkHint = "Se o macOS perguntar, permita o acesso do Carrier à rede local."
    #else
    static let networkHint = "Se o iPhone perguntar, permita o acesso do Carrier à rede local."
    #endif

    /// Where the other device shows the code: Settings differ between the Mac, the iPhone and Windows.
    static let offerPath = "Ajustes → Conta → Vincular novo dispositivo (Mac), Ajustes → Dispositivos vinculados (iPhone) ou Configurações → Conta e segurança (Windows)"

    static func describe(_ error: Error) -> String {
        switch error {
        case LinkFailure.refused(.noFreeDeviceIndex): "Esta identidade já está em 8 dispositivos, o máximo."
        case LinkFailure.refused(.hasIdentity): "O outro dispositivo já tem uma identidade."
        case LinkFailure.refused(.wrongRoleOrVersion): "O outro dispositivo usa uma versão incompatível do Carrier. Atualize os dois."
        case LinkFailure.portInUse: "A porta de rede deste código está ocupada. Crie outro código."
        case LinkJoinError.hasIdentity: "Este dispositivo já tem uma identidade."
        case let error as LinkNetworkError: "Não foi possível usar a rede (erro \(error.code)). \(networkHint)"
        default: "A conexão com o outro dispositivo falhou. Tente de novo com um código novo."
        }
    }

    static func countdown(_ left: TimeInterval) -> String {
        let seconds = max(0, Int(left.rounded(.up)))
        return String(format: "%d:%02d", seconds / 60, seconds % 60)
    }
}

/// On a device with an identity: shows a one-time code and waits for the new device.
struct LinkOfferSheet: View {
    @EnvironmentObject private var model: AppModel
    @Environment(\.dismiss) private var dismiss
    @State private var secret = LinkSecret.create()
    @State private var expires = Date().addingTimeInterval(LinkText.codeLifetime)
    @State private var result: (ok: Bool, text: String)?

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            Text("Vincular novo dispositivo").font(.title2.bold())
            if let result {
                Label(result.text, systemImage: result.ok ? "checkmark.circle.fill" : "exclamationmark.triangle.fill")
                    .foregroundStyle(result.ok ? CarrierColor.success : CarrierColor.warning)
                    .fixedSize(horizontal: false, vertical: true)
            } else {
                Text("No outro dispositivo, escolha “Usar código de vínculo” e digite este código ou leia o QR code. Os dois precisam estar na mesma rede Wi-Fi: o roteador de casa ou o hotspot do celular, sem precisar de internet.")
                    .fixedSize(horizontal: false, vertical: true)
                code
                TimelineView(.periodic(from: .now, by: 1)) { context in
                    HStack(alignment: .top, spacing: 8) {
                        ProgressView().controlSize(.small)
                        Text("Aguardando o outro dispositivo… O código vale por mais \(LinkText.countdown(expires.timeIntervalSince(context.date))).")
                            .monospacedDigit()
                            .fixedSize(horizontal: false, vertical: true)
                    }
                }
                Text("Quem tiver este código recebe sua identidade e suas conversas. Não o mostre a mais ninguém.")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            HStack {
                Spacer()
                Button(result == nil ? "Cancelar" : "Fechar") { dismiss() }
                    .keyboardShortcut(.cancelAction)
            }
        }
        .padding(24)
        #if os(macOS)
        .frame(width: 460)
        #endif
        .task { await offer() }
    }

    private var code: some View {
        VStack(spacing: 12) {
            if let qr = LinkQR.image(secret.code) {
                qr.interpolation(.none).resizable().frame(width: 168, height: 168)
                    .accessibilityLabel("QR code do vínculo")
            }
            // Selectable, but with no copy button: the code never reaches the clipboard (D-029).
            Text(secret.groupedCode)
                .font(.system(size: 24, weight: .medium, design: .monospaced))
                .textSelection(.enabled)
                .multilineTextAlignment(.center)
        }
        .frame(maxWidth: .infinity)
    }

    /// Runs until the other device links, the code expires or the sheet closes (which cancels this task).
    private func offer() async {
        let attempt = Task { try await model.offerLink(secret) }
        let expiry = Task {
            try? await Task.sleep(nanoseconds: UInt64(LinkText.codeLifetime * 1_000_000_000))
            attempt.cancel()
        }
        defer { expiry.cancel() }
        do {
            let device = try await withTaskCancellationHandler { try await attempt.value } onCancel: { attempt.cancel() }
            result = (true, "“\(device.displayName)” foi vinculado. A identidade, os contatos e as conversas já estão nele.")
        } catch is CancellationError {
            if Date() >= expires { result = (false, "O código expirou. Para tentar de novo, crie outro código.") }
        } catch {
            result = (false, LinkText.describe(error))
        }
    }
}

/// On a device without an identity: reads a code and receives the identity.
struct LinkJoinSheet: View {
    @EnvironmentObject private var model: AppModel
    @Environment(\.dismiss) private var dismiss
    @State private var code = ""
    @State private var status: String?
    @State private var busy = false
    @State private var linkedFrom: String?
    @State private var attempt: Task<Void, Never>?
    #if os(iOS)
    @State private var scanning = false
    #endif

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            Text("Usar código de vínculo").font(.title2.bold())
            Text("Este dispositivo recebe a identidade, os contatos e as conversas de outro dispositivo seu. No outro, abra \(LinkText.offerPath) para ver o código. Os dois precisam estar na mesma rede Wi-Fi.")
                .fixedSize(horizontal: false, vertical: true)
            if linkedFrom == nil {
                TextField("XXXX XXXX XXXX XXXX XXXX XXXX XX", text: $code, axis: .vertical)
                    .font(.body.monospaced())
                    .textFieldStyle(.roundedBorder)
                    .autocorrectionDisabled()
                    #if os(iOS)
                    .textInputAutocapitalization(.characters)
                    #endif
                    .disabled(busy)
                    .onSubmit(link)
                #if os(iOS)
                Button {
                    scanning = true
                } label: {
                    Label("Ler QR code", systemImage: "qrcode.viewfinder")
                }
                .disabled(busy)
                #endif
            }
            if let status {
                HStack(alignment: .top, spacing: 8) {
                    if busy { ProgressView().controlSize(.small) }
                    Text(status).fixedSize(horizontal: false, vertical: true)
                }
                .foregroundStyle(linkedFrom != nil ? CarrierColor.success : Color.primary)
            }
            HStack {
                Spacer()
                Button(linkedFrom == nil ? "Cancelar" : "Fechar") { dismiss() }
                    .keyboardShortcut(.cancelAction)
                if linkedFrom == nil {
                    Button("Vincular", action: link)
                        .keyboardShortcut(.defaultAction)
                        .carrierProminentButton()
                        .disabled(busy || code.isEmpty)
                }
            }
        }
        .padding(24)
        #if os(macOS)
        .frame(width: 460)
        #endif
        .onDisappear { attempt?.cancel() }
        #if os(iOS)
        .sheet(isPresented: $scanning) {
            QRScannerSheet(prefix: LinkSecret.prefix, hint: "Aponte para o QR code do vínculo") { scanned in
                code = scanned
                scanning = false
                link()
            }
        }
        #endif
    }

    private func link() {
        guard !busy, linkedFrom == nil else { return }
        guard let secret = LinkSecret(code: code) else {
            status = "Código inválido. Confira as 26 letras e números mostrados no outro dispositivo."
            return
        }
        busy = true
        status = "Procurando o outro dispositivo na rede… \(LinkText.networkHint)"
        attempt = Task {
            let join = Task { try await model.joinLink(secret) }
            let expiry = Task {
                try? await Task.sleep(nanoseconds: UInt64(LinkText.codeLifetime * 1_000_000_000))
                join.cancel()
            }
            defer {
                expiry.cancel()
                busy = false
            }
            do {
                let from = try await withTaskCancellationHandler { try await join.value } onCancel: { join.cancel() }
                linkedFrom = from
                status = "Pronto: a identidade, os contatos e as conversas de “\(from)” estão neste dispositivo."
            } catch is CancellationError {
                status = "O outro dispositivo não apareceu na rede. Confira se os dois estão no mesmo Wi-Fi e se o código ainda vale."
            } catch {
                status = LinkText.describe(error)
            }
        }
    }
}

/// "Dispositivos vinculados": this device and the others of the identity.
struct LinkedDeviceRow: View {
    var device: LinkedDeviceRecord

    var body: some View {
        Label {
            VStack(alignment: .leading, spacing: 2) {
                Text(device.displayName)
                Text(detail).font(.caption).foregroundStyle(.secondary)
            }
        } icon: {
            Image(systemName: "laptopcomputer.and.iphone")
        }
    }

    private var detail: String {
        guard let date = device.linkedAt else { return "Dispositivo nº \(device.index + 1)" }
        return "Dispositivo nº \(device.index + 1) · vinculado em \(date.formatted(.dateTime.day().month().year().locale(Locale(identifier: "pt_BR"))))"
    }
}

/// The QR code of a link code, drawn with the platform's image type.
enum LinkQR {
    static func image(_ text: String) -> Image? {
        #if os(macOS)
        MyCodeView.qr(text).map { Image(nsImage: $0) }
        #else
        QRCode.image(text).map { Image(uiImage: $0) }
        #endif
    }
}
