import SwiftUI

/// The Mini Apps page: the ones that were kept, and how to get one.
struct MiniAppsSettingsPage: View {
    var body: some View {
        SettingsForm(page: .miniApps) {
            MiniAppsSection()
            Section("Just say it") {
                SettingLabel(title: "Make one", detail: "\u{201C}Make me a tip calculator.\u{201D}")
                SettingLabel(title: "Change it", detail: "\u{201C}Make the buttons in the tip calculator bigger.\u{201D}")
                SettingLabel(title: "Open it", detail: "\u{201C}Open my tip calculator.\u{201D}")
                SettingLabel(title: "Delete it", detail: "\u{201C}Delete my tip calculator.\u{201D}")
            }
        }
    }
}

/// The mini apps that the user kept.
struct MiniAppsSection: View {
    private let windows: MiniAppWindows
    @State private var apps: [MiniApp]
    @State private var renaming: MiniApp?
    @State private var newName = ""

    init(windows: MiniAppWindows = .shared) {
        self.windows = windows
        _apps = State(initialValue: windows.store.all)
    }

    var body: some View {
        Section {
            if apps.isEmpty {
                SettingLabel(title: "No mini apps yet", detail: "Click Keep in the window of one, and it stays here.")
            }
            ForEach(apps) { app in
                SettingsRow(title: app.name, detail: "Changed \(app.changedAt.formatted(date: .abbreviated, time: .omitted))") {
                    Button("Open") { windows.show(app) }
                    Menu {
                        Button("Rename\u{2026}") { (newName, renaming) = (app.name, app) }
                        Button("Delete", role: .destructive) { windows.store.delete(app.id) }
                    } label: {
                        Image(systemName: "ellipsis")
                    }
                    .menuStyle(.borderlessButton)
                    .menuIndicator(.hidden)
                    .fixedSize()
                    .accessibilityLabel("More for \(app.name)")
                }
            }
        } header: {
            Text("Your mini apps").settingAnchor(SettingsIndex.miniApps)
        } footer: {
            Text("Small apps your AI writes for you. Each is sealed off: it can\u{2019}t use the internet, your files or your Mac.")
                .foregroundStyle(.secondary)
        }
        .onReceive(NotificationCenter.default.publisher(for: MiniAppStore.didChange)) { _ in apps = windows.store.all }
        .alert("Rename Mini App", isPresented: Binding(get: { renaming != nil }, set: { if !$0 { renaming = nil } }), presenting: renaming) { app in
            TextField("Name", text: $newName)
            Button("Rename") { windows.rename(app.id, to: newName) }
            Button("Cancel", role: .cancel) {}
        } message: { _ in
            Text("Say this name to open it.")
        }
    }
}
