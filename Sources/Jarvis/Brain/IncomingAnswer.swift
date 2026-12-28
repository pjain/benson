import Foundation

/// An answer on its way (rule 7). Until the first of its steps or words is used it can be dropped, because the screen has
/// changed or the user has said more; then Benson asks again with what is new, and nothing is lost but the wait. The same
/// as in `JarvisOrchestrator.Answer.cs` on Windows and Linux.
@MainActor
final class IncomingAnswer {
    /// On a page that never rests, the answer after this many requests is used in any case. The first is given up at the
    /// first change, and the second is waited for (`isWaitedFor`).
    nonisolated static let maxAsksPerLook = 2

    private enum Fate { case open, used, dropped }
    private var fate = Fate.open
    private var watching: Task<Void, Never>?
    /// Stops the request that brings the answer.
    var onDrop: () -> Void = {}

    var isDropped: Bool { fate == .dropped }

    /// The answer before this one was dropped because the screen changed, as on a page that is still filling up. Asking
    /// again at each change would go on until the page rests. So this one may come, and its first step tells whether it
    /// was about the screen at all.
    var isWaitedFor = false
    private var isOutdated = false

    /// Drops the answer as soon as the screen is another one than it was asked about.
    func watch(_ screen: ScreenWatch) {
        guard fate == .open else { return }
        watching = Task { @MainActor [weak self] in
            guard await screen.becomesOutdated(), let self else { return }
            if self.isWaitedFor { self.isOutdated = true } else { self.drop() }
        }
    }

    /// Steps that name all they need. What is on screen makes no difference to them.
    static func needsTheScreen(_ step: ActionStep) -> Bool {
        switch step.op {
        case "open_app", "open_url", "web_search": return false
        case "arrange_window": return step.target?.contains { !$0.isWhitespace } != true
        default: return true
        }
    }

    /// Drops the answer when the page that was still opening is there within `ms`: the model is asked again with the page in
    /// view. Later than that, the answer that is on its way comes sooner than a new one would.
    func watch(_ page: Task<ToolExecResult, Never>, forMs ms: Int) {
        guard fate == .open else { return }
        let sentAt = ProcessInfo.processInfo.systemUptime
        Task { @MainActor [weak self] in
            let result = await page.value
            if result.ok, (ProcessInfo.processInfo.systemUptime - sentAt) * 1000 < Double(ms) { self?.drop() }
        }
    }

    /// To be called before anything of the answer is used. False when it has been dropped.
    @discardableResult
    func use() -> Bool {
        if isOutdated { drop() }
        if fate == .dropped { return false }
        fate = .used
        watching?.cancel()
        return true
    }

    /// Does nothing once a part of it was used: what has begun is finished first.
    func drop() {
        guard fate == .open else { return }
        fate = .dropped
        watching?.cancel()
        onDrop()
    }

    /// Before the first step. The steps read the screen through the same object as the watch, so that has to be over first.
    func begin(with step: ActionStep) async -> Bool {
        if !Self.needsTheScreen(step) { isOutdated = false }
        guard use() else { return false }
        await watching?.value
        return true
    }

    /// The reply is complete, or none will come. A short one is there at once, and then its first step has not begun yet.
    func finish(first step: ActionStep? = nil) async {
        if let step, !Self.needsTheScreen(step) { isOutdated = false }
        use()
        watching?.cancel()
        await watching?.value
    }
}

/// How often the model was asked about one look already, because the screen changed or the user said more before anything
/// of the answer was used.
struct GivenUpAsks {
    /// All of them. Each is paid for.
    private(set) var count = 0
    /// Those from before the page was there. The page itself was not asked about yet, so they do not use up its tries.
    private var beforePage = 0

    mutating func add() { count += 1 }
    /// The last one does not count after all: it was answered, or never sent.
    mutating func takeBack() { count -= 1 }
    mutating func wereBeforeThePage() { beforePage = count }

    var nextIsWaitedFor: Bool { count > beforePage }
    var nextMayGoStale: Bool { count - beforePage < IncomingAnswer.maxAsksPerLook }
}
