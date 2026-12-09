import CarrierCore
import CoreImage.CIFilterBuiltins
import SwiftUI
import UIKit

extension View {
    /// Liquid Glass on iOS 26+; a translucent material with a hairline on older systems.
    @ViewBuilder
    func carrierGlass<S: Shape>(in shape: S, interactive: Bool = false) -> some View {
        if #available(iOS 26, *) {
            self.glassEffect(interactive ? .regular.interactive() : .regular, in: shape)
        } else {
            self.background(.regularMaterial, in: shape)
                .overlay(shape.stroke(Color(uiColor: .separator).opacity(0.6), lineWidth: 0.5))
        }
    }

    /// Prominent glass button on iOS 26+, bordered prominent before.
    @ViewBuilder
    func carrierProminentButton() -> some View {
        if #available(iOS 26, *) {
            self.buttonStyle(.glassProminent)
        } else {
            self.buttonStyle(.borderedProminent)
        }
    }
}

enum QRCode {
    /// A sharp QR code image of `text`.
    static func image(_ text: String) -> UIImage? {
        let filter = CIFilter.qrCodeGenerator()
        filter.message = Data(text.utf8)
        filter.correctionLevel = "M"
        guard let output = filter.outputImage?.transformed(by: CGAffineTransform(scaleX: 8, y: 8)),
              let cg = CIContext().createCGImage(output, from: output.extent) else { return nil }
        return UIImage(cgImage: cg)
    }
}

/// The device's state in one row, for the top of "Conversas".
struct DeviceStatusRow: View {
    @EnvironmentObject private var model: AppModel
    @EnvironmentObject private var navigation: Navigation

    var body: some View {
        let s = DeviceSummary(model)
        Button {
            navigation.tab = .device
        } label: {
            VStack(alignment: .leading, spacing: 6) {
                HStack(spacing: 8) {
                    Circle().fill(s.color).frame(width: 9, height: 9)
                    Text(s.title).fontWeight(.semibold).lineLimit(1)
                    Spacer()
                    if model.isConnected {
                        Image(systemName: "dot.radiowaves.left.and.right").foregroundStyle(.secondary)
                            .accessibilityLabel("Bluetooth")
                    } else {
                        Text("Conectar").foregroundStyle(Color.accentColor)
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
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityHint("Abre os ajustes do dispositivo")
    }
}

/// The safety number in two rows of four groups (PROTOCOL.md, docs/SECURITY.md).
struct SafetyNumberText: View {
    var groups: [String]
    var font: Font = .system(.title3, design: .monospaced)

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(groups.prefix(4).joined(separator: "  "))
            Text(groups.suffix(4).joined(separator: "  "))
        }
        .font(font)
        .textSelection(.enabled)
        .accessibilityElement(children: .combine)
        .accessibilityLabel("Número de segurança: " + groups.joined(separator: ", "))
    }
}

/// Compare the safety number and mark the contact as verified.
struct VerifyKeySheet: View {
    @EnvironmentObject private var model: AppModel
    @Environment(\.dismiss) private var dismiss
    var contact: Contact

    var body: some View {
        let contact = model.contact(contact.address) ?? contact
        NavigationStack {
            ScrollView {
                VStack(alignment: .leading, spacing: 20) {
                    HStack(spacing: 12) {
                        Avatar(contact: contact, size: 48)
                        VStack(alignment: .leading, spacing: 2) {
                            Text(contact.name).font(.title3.bold())
                            Text(contact.address.addressText).font(.callout.monospaced()).foregroundStyle(.secondary)
                        }
                    }
                    Text("Compare este número com o que aparece no aparelho de \(contact.name), pessoalmente ou por um canal confiável. Se forem iguais, ninguém está no meio da conversa.")
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                    SafetyNumberText(groups: model.safetyNumber(contact))
                        .padding(16)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .background(Color(uiColor: .secondarySystemBackground), in: RoundedRectangle(cornerRadius: 14))
                    Label(contact.verified ? "Verificado" : "Chave não verificada",
                          systemImage: contact.verified ? "checkmark.shield.fill" : "exclamationmark.shield")
                        .foregroundStyle(contact.verified ? CarrierColor.success : CarrierColor.warning)
                    if contact.verified {
                        Button("Remover verificação", role: .destructive) {
                            model.setVerified(contact.address, false)
                            dismiss()
                        }
                        .frame(maxWidth: .infinity)
                    } else {
                        Button {
                            model.setVerified(contact.address, true)
                            dismiss()
                        } label: {
                            Text("Os números são iguais").font(.headline).frame(maxWidth: .infinity).padding(.vertical, 4)
                        }
                        .carrierProminentButton()
                        .controlSize(.large)
                    }
                }
                .padding(20)
            }
            .navigationTitle("Verificar chave")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Fechar") { dismiss() } }
            }
        }
        .presentationDetents([.medium, .large])
    }
}

/// The app's version from the bundle, such as `0.1.0 (1)`.
enum AppVersion {
    static var text: String {
        let info = Bundle.main.infoDictionary
        let short = info?["CFBundleShortVersionString"] as? String ?? "—"
        let build = info?["CFBundleVersion"] as? String ?? ""
        return build.isEmpty ? short : "\(short) (\(build))"
    }
}
