import Foundation

/// Something the user wants to know, or wants done, once a window shows it: "tell me when the download is done", "each time
/// the other one has moved, make your move until the game is over". It ends when it has happened. Whether it goes on after
/// that is up to the model, which asks for the next one together with its steps.
struct WatchOrder: Identifiable, Equatable, Sendable {
    /// As it completes "until …": "the download is done".
    let condition: String
    /// What the model means to do then, a note to itself. Empty: the user is only told.
    let next: String
    /// What the user said. This alone is the order.
    let words: String
    let window: NativeOSTools.WindowSummary
    let startedAt: Date
    var id = UUID()
    /// What this and the rounds before it have cost, and where the user is asked whether to go on.
    var spentUSD = 0.0
    var asksAtUSD = SpendingGuard.firstCommandCheckpointUSD

    static let longestCondition = 160

    init?(condition: String?, next: String?, words: String, window: NativeOSTools.WindowSummary, startedAt: Date = Date()) {
        let edges = CharacterSet.whitespacesAndNewlines.union(CharacterSet(charactersIn: ".…\"“”"))
        var until = (condition ?? "").trimmingCharacters(in: edges)
        for lead in ["until", "when"] where until.lowercased().split(whereSeparator: \.isWhitespace).first.map(String.init) == lead {
            until = until.dropFirst(lead.count).trimmingCharacters(in: edges)
        }
        guard !until.isEmpty else { return nil }
        self.condition = String(until.prefix(Self.longestCondition))
        self.next = String((next ?? "").trimmingCharacters(in: .whitespacesAndNewlines).prefix(1_000))
        self.words = words
        self.window = window
        self.startedAt = startedAt
    }

    var isOnlyToTell: Bool { next.isEmpty }

    /// What the user hears when the task that began it is over.
    var promise: String { "I'm watching until \(condition)." }

    /// As the last step of a reply that goes on it is only a wait for the next look, and that comes without it.
    static func isOnlyAWait(_ last: StepOutcome?, goesOn: Bool) -> Bool { goesOn && last?.ok == true && last?.step.op == "watch_screen" }
    static let onlyAWait = "not watching: each reply brings a fresh picture anyway. To be called later, make `watch_screen` the last step of a reply with more_steps false"

    /// For the bar and the menu.
    static func summary(_ orders: [WatchOrder]) -> String? {
        guard let first = orders.first else { return nil }
        return orders.count == 1 ? "Watching until \(first.condition)" : "Watching for \(orders.count) things"
    }

    /// For the model: what is being watched for, or nil when nothing is. The model wrote these lines itself.
    static func note(_ orders: [WatchOrder]) -> String? {
        guard !orders.isEmpty else { return nil }
        return "YOU ARE WATCHING until " + orders.map { "\"\($0.condition)\" (\($0.window.appName))" }.joined(separator: ", until ")
            + ". `cancel_scheduled` with those words in `label` ends it."
    }

    /// For the model once it has happened. What it meant to do then may rest on what stood on a page, so it is given as a
    /// note. The order is the command above it, which is the user's.
    var noteOnceItHappened: String {
        "WATCHING IS OVER: you were waiting until \"\(condition)\", and that has happened. The command above is what the user said when it began, and its first steps are done. "
            + "Look at the screen as it is now and do what they want done at this point. Your own note from then: \"\(next)\". "
            + "If they want it again after this, make `watch_screen` your last step, or you will miss the next time. If there is nothing more to wait for, leave it out."
    }

    /// "Stop watching" and nothing more. Any other way to say it is up to the model.
    static func isStop(_ said: String) -> Bool {
        let words = said.lowercased().split { !$0.isLetter }
        return words.starts(with: ["stop", "watching"]) && words.dropFirst(2).allSatisfy { ["it", "that", "this", "now", "please"].contains($0) }
    }
}
