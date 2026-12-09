import AppKit
import SwiftUI

@main
struct CarrierApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) private var delegate
    @StateObject private var model = AppModel.shared

    init() {
        // Velopack may start the app with a hook argument (--veloapp-install, …); there is
        // nothing to do for them on macOS, so exit at once as the Velopack SDK would.
        if CommandLine.arguments.contains(where: { $0.hasPrefix("--veloapp-") }) { exit(0) }
    }

    var body: some Scene {
        Window("Carrier", id: "main") {
            MainView()
                .environmentObject(model)
                .frame(minWidth: 820, minHeight: 520)
        }
        .defaultSize(width: 1200, height: 760)
        .commands {
            CommandGroup(after: .appInfo) {
                Button("Procurar atualizações…") { Task { await Updater.shared.check() } }
                    .disabled(Updater.shared.install == nil)
            }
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
        MainActor.assumeIsolated {
            AppModel.shared.start()
            Updater.shared.start()
        }
    }

    /// An update that was downloaded but not applied is installed as the app quits.
    func applicationWillTerminate(_ notification: Notification) {
        MainActor.assumeIsolated { Updater.shared.applyOnQuit() }
    }

    /// Closing the window keeps the menu bar extra (and the radio) running.
    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { false }
}
