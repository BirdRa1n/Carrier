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
