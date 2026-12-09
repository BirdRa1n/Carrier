import AppKit
import SwiftUI

@main
struct CarrierApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) private var delegate
    @StateObject private var model = AppModel.shared

    var body: some Scene {
        Window("Carrier", id: "main") {
            MainView()
                .environmentObject(model)
                .frame(minWidth: 820, minHeight: 520)
        }
        .defaultSize(width: 1200, height: 760)
        .commands {
            CommandGroup(after: .newItem) {
                OpenContactsCommand()
            }
        }

        Window("Contatos", id: "contacts") {
            ContactsView()
                .environmentObject(model)
                .frame(minWidth: 520, minHeight: 480)
        }
        .defaultSize(width: 600, height: 640)

        Settings {
            SettingsView()
                .environmentObject(model)
        }

        MenuBarExtra {
            MenuBarView()
                .environmentObject(model)
        } label: {
            Image(systemName: model.unread.isEmpty ? "antenna.radiowaves.left.and.right" : "antenna.radiowaves.left.and.right.circle.fill")
                .accessibilityLabel(model.unread.isEmpty ? "Carrier" : "Carrier, mensagens novas")
        }
        .menuBarExtraStyle(.window)
    }
}

private struct OpenContactsCommand: View {
    @Environment(\.openWindow) private var openWindow
    var body: some View {
        Button("Contatos…") { openWindow(id: "contacts") }
            .keyboardShortcut("k", modifiers: [.command, .shift])
    }
}

final class AppDelegate: NSObject, NSApplicationDelegate {
    func applicationDidFinishLaunching(_ notification: Notification) {
        // `swift run` starts the binary without a bundle; make it a regular app with a Dock icon.
        if Bundle.main.bundleIdentifier == nil { NSApp.setActivationPolicy(.regular) }
        MainActor.assumeIsolated { AppModel.shared.start() }
    }

    /// Closing the window keeps the menu bar extra (and the radio) running.
    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { false }
}
