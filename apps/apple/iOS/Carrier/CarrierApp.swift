import SwiftUI

@main
struct CarrierApp: App {
    @StateObject private var model = AppModel.shared
    @StateObject private var navigation = Navigation()
    @Environment(\.scenePhase) private var phase

    init() {
        // Early, so the notification delegate is in place when a tap on a notification launches the app.
        AppModel.shared.start()
    }

    var body: some Scene {
        WindowGroup {
            RootView()
                .environmentObject(model)
                .environmentObject(navigation)
        }
        .onChange(of: phase) { _, new in
            switch new {
            case .active:
                // Back in the app: the conversation on screen has been read.
                if let open = model.selected { model.unread.remove(open) }
            case .background:
                model.stopBleScan()
            default:
                break
            }
        }
    }
}

enum RootTab: Hashable {
    case conversations, contacts, device, settings
}

/// Which tab is showing; views use it to send the user to "Dispositivo" or "Contatos".
@MainActor
final class Navigation: ObservableObject {
    @Published var tab: RootTab = .conversations
    /// "Usar código de vínculo" is open. It lives here so the sheet survives the switch from the
    /// welcome screen to the tabs when the identity arrives.
    @Published var joiningLink = false
}
