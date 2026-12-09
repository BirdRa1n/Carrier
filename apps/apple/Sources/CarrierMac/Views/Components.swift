import AppKit
import CarrierCore
import SwiftUI

extension View {
    /// Liquid Glass on macOS 26+; a translucent material with a hairline on older systems.
    @ViewBuilder
    func carrierGlass<S: Shape>(in shape: S, interactive: Bool = false) -> some View {
        if #available(macOS 26, *) {
            self.glassEffect(interactive ? .regular.interactive() : .regular, in: shape)
        } else {
            self.background(.regularMaterial, in: shape)
                .overlay(shape.stroke(Color(nsColor: .separatorColor).opacity(0.6), lineWidth: 0.5))
        }
    }

    /// Prominent glass button on macOS 26+, bordered prominent before.
    @ViewBuilder
    func carrierProminentButton() -> some View {
        if #available(macOS 26, *) {
            self.buttonStyle(.glassProminent)
        } else {
            self.buttonStyle(.borderedProminent)
        }
    }
}

/// Status colours. The system colours already adapt to light, dark and high contrast.
enum CarrierColor {
    static let success = Color(nsColor: .systemGreen)
    static let warning = Color(nsColor: .systemOrange)
    static let danger = Color(nsColor: .systemRed)
}

struct Avatar: View {
    var contact: Contact
    var size: CGFloat = 34

    private static let palette: [Color] = [.orange, .teal, .purple, .pink, .blue, .indigo, .green, .brown]

    var body: some View {
        Text(contact.initials)
            .font(.system(size: size * 0.36, weight: .semibold))
            .foregroundStyle(.white)
            .frame(width: size, height: size)
            .background(Self.palette[Int(contact.address % UInt32(Self.palette.count))].gradient, in: Circle())
            .accessibilityHidden(true)
    }
}

enum Formats {
    static let time: DateFormatter = {
        let f = DateFormatter()
        f.locale = Locale(identifier: "pt_BR")
        f.dateFormat = "HH:mm"
        return f
    }()

    static let shortDay: DateFormatter = {
        let f = DateFormatter()
        f.locale = Locale(identifier: "pt_BR")
        f.dateFormat = "dd/MM"
        return f
    }()

    static func listTime(_ date: Date) -> String {
        Calendar.current.isDateInToday(date) ? time.string(from: date) : Calendar.current.isDateInYesterday(date) ? "ontem" : shortDay.string(from: date)
    }

    static func dbm(_ value: Int) -> String { value < 0 ? "−\(-value) dBm" : "\(value) dBm" }

    static func decimal(_ value: Double, digits: Int = 1) -> String {
        let f = NumberFormatter()
        f.locale = Locale(identifier: "pt_BR")
        f.minimumFractionDigits = 0
        f.maximumFractionDigits = digits
        let text = f.string(from: NSNumber(value: abs(value))) ?? "\(value)"
        return value < 0 ? "−" + text : text
    }

    static func bytes(_ count: Int) -> String {
        count < 1024 ? "\(count) B" : decimal(Double(count) / 1024, digits: 1) + " KB"
    }

    static func hops(_ hops: Int) -> String { hops == 0 ? "direto" : hops == 1 ? "via 1 salto" : "via \(hops) saltos" }

    /// Caption under a bubble (docs/design/THEMES.md, "Conversations screen states").
    /// `0:07`, `1:05`.
    static func duration(_ ms: Int) -> String {
        let s = Int((Double(ms) / 1000).rounded())
        return String(format: "%d:%02d", s / 60, s % 60)
    }

    static func caption(_ m: ChatMessage) -> String {
        var parts = [time.string(from: m.date)]
        if let bytes = m.imageBytes { parts.append(Formats.bytes(bytes)) }
        if m.outgoing {
            switch m.state ?? .delivered {
            case .sending:
                if m.attempt > 1 {
                    return m.fragmentsToSend > 1 ? "Reenviando pedaço \(m.fragmentsSent + 1) de \(m.fragmentsToSend)…" : "Reenviando (tentativa \(m.attempt))…"
                }
                return m.fragmentsToSend > 1 ? "Enviando pedaço \(min(m.fragmentsSent + 1, m.fragmentsToSend)) de \(m.fragmentsToSend)…" : "Enviando…"
            case .awaitingAck: parts.append("Enviada · aguardando confirmação")
            case .delivered: parts.append("Entregue")
            case .notConfirmed: parts.append("Sem confirmação de entrega")
            case .failed: return "Não enviada: \(m.failureReason ?? "erro desconhecido")"
            }
        } else {
            if let hops = m.hops { parts.append(Formats.hops(hops)) }
            if let rssi = m.rssi { parts.append(dbm(rssi)) }
            if m.isPreview { parts.append("prévia, a foto em HD ainda está chegando") }
        }
        return parts.joined(separator: " · ")
    }
}

/// A short status line about the device for cards and the menu bar.
struct DeviceSummary {
    var title: String
    var detail: String
    var color: Color

    @MainActor
    init(_ model: AppModel) {
        switch model.deviceState {
        case .connected:
            title = model.deviceInfo.map { "Carrier-\($0.hardware.name)" } ?? "Dispositivo"
            let via = model.linkKind == .bluetooth ? "Bluetooth" : "USB"
            let n = model.neighbors.count
            detail = "\(via) · \(model.radio.summary.components(separatedBy: " · ").prefix(2).joined(separator: " · ")) · \(n) \(n == 1 ? "vizinho" : "vizinhos")"
            color = CarrierColor.success
        case .connecting(let label):
            title = "Conectando…"
            detail = label
            color = CarrierColor.warning
        case .failed(let why):
            title = "Falha na conexão"
            detail = why
            color = CarrierColor.danger
        case .disconnected:
            title = "Nenhum dispositivo"
            detail = "Conecte por USB ou Bluetooth"
            color = CarrierColor.warning
        }
    }
}
