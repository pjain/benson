import AppKit

/// Keeps the bar, the cards and the drawings on every desktop. macOS now and then loses such a window on one of them: it
/// still counts as shown, but it isn't there. Bringing it to the front does not help. Taking "on all desktops" away for a
/// moment and giving it back does.
@MainActor
enum EveryDesktop {
    private static var isStarted = false
    private static var check: Task<Void, Never>?

    static func start() {
        guard !isStarted else { return }
        isStarted = true
        let center = NSWorkspace.shared.notificationCenter
        for name in [
            NSWorkspace.activeSpaceDidChangeNotification, NSWorkspace.didActivateApplicationNotification,
            NSWorkspace.screensDidWakeNotification, NSWorkspace.sessionDidBecomeActiveNotification
        ] {
            center.addObserver(forName: name, object: nil, queue: .main) { _ in MainActor.assumeIsolated { look() } }
        }
    }

    private static func look() {
        check?.cancel()
        check = Task {
            // A desktop that was made just now gets the windows by itself.
            try? await Task.sleep(for: .milliseconds(120))
            guard !Task.isCancelled else { return }
            await bringBack()
        }
    }

    /// Whether every window is there in the end.
    @discardableResult
    static func bringBack(_ windows: [NSWindow]? = nil) async -> Bool {
        for turn in 0..<3 {
            let gone = missing(windows ?? NSApp.windows)
            guard !gone.isEmpty else {
                if turn > 0 { AppState.shared.appendLog("The bar was missing on this desktop and is back") }
                return true
            }
            for window in gone { window.collectionBehavior.remove(.canJoinAllSpaces) }
            // macOS has to notice that it is gone.
            try? await Task.sleep(for: .milliseconds(30))
            for window in gone { window.collectionBehavior.insert(.canJoinAllSpaces) }
            try? await Task.sleep(for: .milliseconds(100))
            guard !Task.isCancelled else { return false }
        }
        let isThere = missing(windows ?? NSApp.windows).isEmpty
        AppState.shared.appendLog(isThere ? "The bar was missing on this desktop and is back" : "The bar is missing on this desktop")
        return isThere
    }

    /// Hidden windows count too, or they would be missing when they are shown.
    static func missing(_ windows: [NSWindow]) -> [NSWindow] {
        windows.filter { $0.collectionBehavior.contains(.canJoinAllSpaces) && !$0.isOnActiveSpace }
    }
}
