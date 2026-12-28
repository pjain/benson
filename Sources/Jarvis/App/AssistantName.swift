import os

/// What this Benson is called: the name chosen for it, wherever it speaks of itself or is spoken to. "Benson" stays where the app or the
/// project is meant: in macOS's own lists, updates, downloads, About, licences, files and logs.
public enum AssistantName {
    public static let standard = "Benson"
    private static let chosen = OSAllocatedUnfairLock(initialState: standard)

    /// Follows the wake phrase (`AppState.wakeWord`).
    public static var current: String { chosen.withLock { $0 } }

    static func follow(wakeWord: String) {
        let name = WakePhraseChoice.assistantName(wakeWord: wakeWord)
        chosen.withLock { $0 = name.isEmpty ? standard : name }
    }
}
