import CarrierCore
import SwiftUI
import UIKit
import VisionKit

/// My code, adding a contact (typed, pasted or scanned) and the safety numbers.
struct ContactsTab: View {
    @EnvironmentObject private var model: AppModel
    @EnvironmentObject private var navigation: Navigation
    @State private var name = ""
    @State private var code = ""
    @State private var result: (ok: Bool, text: String)?
    @State private var scanning = false
    @State private var verifying: Contact?
    @State private var deleting: Contact?
    @State private var copied = false
    @FocusState private var nameFocused: Bool

    private var canScan: Bool { DataScannerViewController.isSupported }

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    Text("Troque códigos por um canal confiável (pessoalmente, por QR code). Depois confira se o número de segurança é igual nos dois aparelhos.")
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                }
                if let identity = model.identity { myCode(identity.publicIdentity) }
                addSection
                contactsSection
            }
            .navigationTitle("Contatos")
            .sheet(isPresented: $scanning) {
                QRScannerSheet { scanned in
                    code = scanned
                    scanning = false
                    result = nil
                    nameFocused = true
                }
            }
            .sheet(item: $verifying) { VerifyKeySheet(contact: $0) }
            .confirmationDialog("Apagar \(deleting?.name ?? "")?", isPresented: Binding(get: { deleting != nil }, set: { if !$0 { deleting = nil } }),
                                titleVisibility: .visible) {
                Button("Apagar conversa e contato", role: .destructive) {
                    if let c = deleting { model.removeContact(c.address) }
                    deleting = nil
                }
            } message: {
                Text("A conversa e o contato saem deste iPhone.")
            }
        }
    }

    private func myCode(_ identity: PublicIdentity) -> some View {
        Section {
            VStack(spacing: 14) {
                if let qr = QRCode.image(identity.contactCode) {
                    Image(uiImage: qr)
                        .interpolation(.none)
                        .resizable()
                        .frame(width: 200, height: 200)
                        .padding(12)
                        .background(Color.white, in: RoundedRectangle(cornerRadius: 16))
                        .accessibilityLabel("Código QR do meu contato")
                }
                VStack(spacing: 4) {
                    Text("Endereço").font(.caption).foregroundStyle(.secondary)
                    Text(identity.address.addressText).font(.title3.monospaced()).textSelection(.enabled)
                }
                Text(identity.contactCode)
                    .font(.caption.monospaced())
                    .foregroundStyle(.secondary)
                    .textSelection(.enabled)
                    .multilineTextAlignment(.center)
                    .fixedSize(horizontal: false, vertical: true)
                HStack(spacing: 12) {
                    Button {
                        UIPasteboard.general.string = identity.contactCode
                        copied = true
                        Task {
                            try? await Task.sleep(nanoseconds: 2_000_000_000)
                            copied = false
                        }
                    } label: {
                        Label(copied ? "Copiado" : "Copiar", systemImage: copied ? "checkmark" : "doc.on.doc")
                            .frame(maxWidth: .infinity)
                    }
                    .buttonStyle(.bordered)
                    ShareLink(item: identity.contactCode, subject: Text("Meu código Carrier"),
                              message: Text("Adicione meu código no Carrier e confira o número de segurança pessoalmente.")) {
                        Label("Compartilhar", systemImage: "square.and.arrow.up")
                            .frame(maxWidth: .infinity)
                    }
                    .buttonStyle(.bordered)
                }
            }
            .frame(maxWidth: .infinity)
            .padding(.vertical, 8)
        } header: {
            Text("Meu código")
        } footer: {
            Text("Mostre este QR code para quem vai adicionar você. O código é público; a chave privada nunca sai deste iPhone.")
        }
    }

    private var addSection: some View {
        Section {
            if canScan {
                Button {
                    scanning = true
                } label: {
                    Label("Ler QR code", systemImage: "qrcode.viewfinder")
                }
            }
            TextField("Código (carrier:v0:…)", text: $code, axis: .vertical)
                .font(.body.monospaced())
                .lineLimit(2...4)
                .textInputAutocapitalization(.never)
                .autocorrectionDisabled()
            TextField("Nome do contato", text: $name)
                .textContentType(.name)
                .focused($nameFocused)
                .submitLabel(.done)
                .onSubmit(add)
            HStack {
                Button {
                    if let text = UIPasteboard.general.string { code = text.trimmingCharacters(in: .whitespacesAndNewlines) }
                } label: {
                    Label("Colar código", systemImage: "doc.on.clipboard")
                }
                .buttonStyle(.borderless)
                Spacer()
                Button("Adicionar", action: add)
                    .carrierProminentButton()
                    .disabled(code.isEmpty)
            }
            if let result {
                Label(result.text, systemImage: result.ok ? "checkmark.circle.fill" : "xmark.octagon.fill")
                    .foregroundStyle(result.ok ? CarrierColor.success : CarrierColor.danger)
            }
        } header: {
            Text("Adicionar contato")
        }
    }

    private var contactsSection: some View {
        Section("Meus contatos") {
            if model.contacts.isEmpty {
                Text("Nenhum contato ainda.").foregroundStyle(.secondary)
            }
            ForEach(model.contacts) { contact in
                Button {
                    verifying = contact
                } label: {
                    HStack(alignment: .top, spacing: 12) {
                        Avatar(contact: contact, size: 40)
                        VStack(alignment: .leading, spacing: 3) {
                            HStack {
                                Text(contact.name).fontWeight(.semibold).foregroundStyle(.primary)
                                Text(contact.address.addressText).font(.caption.monospaced()).foregroundStyle(.secondary)
                            }
                            Text(model.safetyNumber(contact).joined(separator: " "))
                                .font(.caption.monospaced())
                                .foregroundStyle(.primary)
                            Label(contact.verified ? "Verificado" : "Não verificado — toque para conferir",
                                  systemImage: contact.verified ? "checkmark.shield.fill" : "exclamationmark.shield")
                                .font(.caption)
                                .foregroundStyle(contact.verified ? CarrierColor.success : CarrierColor.warning)
                        }
                    }
                    .padding(.vertical, 2)
                }
                .swipeActions {
                    Button(role: .destructive) {
                        deleting = contact
                    } label: {
                        Label("Apagar", systemImage: "trash")
                    }
                }
                .contextMenu {
                    Button {
                        model.selected = contact.address
                    } label: {
                        Label("Abrir conversa", systemImage: "bubble.left")
                    }
                    Button(role: .destructive) {
                        deleting = contact
                    } label: {
                        Label("Apagar", systemImage: "trash")
                    }
                }
            }
        }
    }

    private func add() {
        let added = name.trimmingCharacters(in: .whitespaces)
        if let error = model.addContact(name: name, code: code.trimmingCharacters(in: .whitespacesAndNewlines)) {
            result = (false, error)
        } else {
            result = (true, "\(added) foi adicionado. Confira o número de segurança.")
            name = ""
            code = ""
            nameFocused = false
        }
    }
}

// MARK: QR scanner

/// Scans a contact (or link) QR code with the camera (VisionKit).
struct QRScannerSheet: View {
    @Environment(\.dismiss) private var dismiss
    /// Only codes that start with this are accepted.
    var prefix = PublicIdentity.contactCodePrefix
    var hint = "Aponte para o QR code do contato"
    var onCode: (String) -> Void

    var body: some View {
        NavigationStack {
            Group {
                if DataScannerViewController.isAvailable {
                    QRScannerView(prefix: prefix, onCode: onCode).ignoresSafeArea()
                } else {
                    ContentUnavailableView("Câmera indisponível",
                                           systemImage: "camera.fill",
                                           description: Text("Libere a câmera em Ajustes → Carrier, ou cole o código."))
                }
            }
            .overlay(alignment: .bottom) {
                Text(hint)
                    .font(.subheadline.weight(.medium))
                    .padding(.horizontal, 16)
                    .padding(.vertical, 10)
                    .carrierGlass(in: Capsule())
                    .padding(.bottom, 32)
            }
            .navigationTitle("Ler QR code")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Cancelar") { dismiss() } }
            }
        }
    }
}

struct QRScannerView: UIViewControllerRepresentable {
    var prefix: String
    var onCode: (String) -> Void

    func makeUIViewController(context: Context) -> DataScannerViewController {
        let scanner = DataScannerViewController(recognizedDataTypes: [.barcode(symbologies: [.qr])],
                                                qualityLevel: .balanced, recognizesMultipleItems: false,
                                                isHighFrameRateTrackingEnabled: false, isHighlightingEnabled: true)
        scanner.delegate = context.coordinator
        // Scanning can only start once the view is on screen.
        DispatchQueue.main.async { try? scanner.startScanning() }
        return scanner
    }

    func updateUIViewController(_ scanner: DataScannerViewController, context: Context) {
        if !scanner.isScanning { try? scanner.startScanning() }
    }

    static func dismantleUIViewController(_ scanner: DataScannerViewController, coordinator: Coordinator) {
        scanner.stopScanning()
    }

    func makeCoordinator() -> Coordinator { Coordinator(prefix: prefix, onCode: onCode) }

    final class Coordinator: NSObject, DataScannerViewControllerDelegate {
        let prefix: String
        let onCode: (String) -> Void
        private var done = false

        init(prefix: String, onCode: @escaping (String) -> Void) {
            self.prefix = prefix
            self.onCode = onCode
        }

        func dataScanner(_ dataScanner: DataScannerViewController, didAdd addedItems: [RecognizedItem], allItems: [RecognizedItem]) {
            for item in addedItems {
                guard !done, case let .barcode(barcode) = item, let text = barcode.payloadStringValue,
                      text.lowercased().hasPrefix(prefix) else { continue }
                done = true
                UINotificationFeedbackGenerator().notificationOccurred(.success)
                onCode(text)
            }
        }
    }
}
