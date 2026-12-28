import Foundation

/// A hint about something Benson can do, shown small under a reply at the moment when it would have helped.
enum Tip: String, CaseIterable, Sendable {
    /// The browser in the corner, which leaves the screen to its user.
    case background
    /// Balanced instead of Fast.
    case balanced

    var text: String {
        switch self {
        case .background: return "Tip: start with \u{201C}in the background\u{201D} next time, and I\u{2019}ll do it in the corner while you carry on."
        case .balanced: return "Tip: you\u{2019}re on Fast. Balanced thinks a little before each step and gets more right."
        }
    }

    /// Its button, when it can be followed on the spot.
    var button: String? { self == .balanced ? "Switch to Balanced" : nil }
}

/// How a task ended, as far as a tip depends on it.
struct TaskEnd: Equatable, Sendable {
    enum How: Sendable {
        case done
        /// The user stopped it halfway.
        case stopped
        /// It got no further by itself.
        case stuck
    }

    var how: How
    var seconds = 0.0
    /// See `WebTrail.isAllThereWas`.
    var wasOnTheWeb = false
    var wasOnFast = false
}

/// The web pages that a task went through in the user's own browser.
struct WebTrail: Equatable, Sendable {
    /// Looking something up takes a search and what it leads to. A task on one site is mostly one where the user is signed
    /// in, and the browser in the corner is not.
    static let pagesNeeded = 3, sitesNeeded = 2

    private(set) var pages: Set<String> = []
    private(set) var sites: Set<String> = []
    /// After the web it was in an app as well, where a browser of its own does not come.
    private(set) var wentElsewhere = false

    mutating func saw(page address: String) {
        guard let host = SensitiveSites.host(ofURL: address) else { return }
        // The part behind the # is a place on the same page.
        pages.insert(address.split(separator: "#", maxSplits: 1).first.map(String.init) ?? address)
        sites.insert(ErrandRules.site(host))
    }

    mutating func sawAnApp() { if !pages.isEmpty { wentElsewhere = true } }

    var isAllThereWas: Bool { !wentElsewhere && pages.count >= Self.pagesNeeded && sites.count >= Self.sitesNeeded }
}

/// Keeps the tips rare: each of them comes twice at most and a week apart, not at all to somebody who knows what it is about,
/// and there is no more than one a day.
@MainActor
final class Tips {
    static let shared = Tips(memory: .standard)

    static let most = 2
    static let day = 86_400.0
    static let apart = 7 * day
    /// The user could not use the screen for this long.
    static let longWait = 20.0
    /// One task that goes wrong says nothing yet.
    static let troubleNeeded = 2, troubleWithin = 600.0

    private let memory: UserDefaults
    private var troubles: [Date] = []

    init(memory: UserDefaults) { self.memory = memory }

    /// The tip that would have helped with the task that has just ended, if it is time for one.
    func tip(after end: TaskEnd, at now: Date = Date()) -> Tip? {
        if !end.wasOnFast {
            troubles = []
        } else if end.how != .done {
            troubles = troubles.filter { now.timeIntervalSince($0) < Self.troubleWithin } + [now]
        }
        if end.how != .done { return troubles.count >= Self.troubleNeeded && mayShow(.balanced, at: now) ? .balanced : nil }
        return end.wasOnTheWeb && end.seconds >= Self.longWait && mayShow(.background, at: now) ? .background : nil
    }

    func mayShow(_ tip: Tip, at now: Date = Date()) -> Bool {
        guard !memory.bool(forKey: Self.usedKey(tip)) else { return false }
        let times = shown(tip)
        guard times.count < Self.most, times.allSatisfy({ now.timeIntervalSince($0) >= Self.apart }) else { return false }
        return Tip.allCases.flatMap(shown).allSatisfy { now.timeIntervalSince($0) >= Self.day }
    }

    func wasShown(_ tip: Tip, at now: Date = Date()) {
        memory.set(shown(tip) + [now], forKey: Self.shownKey(tip))
        troubles = []
    }

    /// Its user knows it from now on.
    func wasUsed(_ tip: Tip) {
        guard !memory.bool(forKey: Self.usedKey(tip)) else { return }
        memory.set(true, forKey: Self.usedKey(tip))
    }

    private func shown(_ tip: Tip) -> [Date] { memory.array(forKey: Self.shownKey(tip)) as? [Date] ?? [] }
    static func shownKey(_ tip: Tip) -> String { "jarvis.tips.\(tip.rawValue).shown" }
    static func usedKey(_ tip: Tip) -> String { "jarvis.tips.\(tip.rawValue).used" }
}
