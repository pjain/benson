import CoreGraphics
import Foundation

/// Goes through an open list with the wheel, the way a person does, until an option is there: down to its end, then up from
/// where it began. Some lists only make the entries that show, so one that they do not tell of may still be in them.
struct ListWalk {
    struct Entry: Equatable, Sendable {
        let name: String
        let frame: CGRect
    }

    enum End: Equatable {
        /// The option with this very name is told of now.
        case found(String)
        /// The whole list is known, and it is not in it.
        case notThere
        /// The time was up or the user took over, so there may be more.
        case goesOn
        case closed
    }

    /// In all, and for one turn of the wheel to show.
    static let seconds = 10.0, turnMs = 300, restMs = 700, pollMs = 25

    /// What the list tells of now, from top to bottom. Empty when it is closed.
    let read: () -> [Entry]
    /// So many points, further down when positive.
    let turn: (CGFloat) -> Void
    /// How far what is outside the list has gone since the last time this was asked. At the end of a list the wheel moves the
    /// page behind it.
    let pageWent: () -> CGFloat
    let isStopped: () -> Bool
    let nowMs: () -> Int
    let sleep: (Int) -> Void

    /// `area`: what shows of the list.
    func go(for asked: String, in area: CGRect) -> (end: End, names: [String]) {
        var shown = read(), wanted = asked, isKnown = false
        guard !shown.isEmpty else { return (.closed, []) }
        let end = nowMs() + Int(Self.seconds * 1_000), rows = shown.map(\.frame.height).filter { $0 > 1 }.sorted()
        let row = rows.isEmpty ? 20 : rows[rows.count / 2], page = max(row, area.height - 1.5 * row)
        /// `part`: how much of a turn is taken, after one that has gone too far.
        var way: CGFloat = 1, part: CGFloat = 1, straight: CGFloat?
        /// How far one point of the wheel goes in this app and how long that takes to show, once it was seen.
        var gain: CGFloat?, lagMs = 0
        /// How far the list has gone from where it began, and where each entry was then.
        var gone: CGFloat = 0, places: [String: CGFloat] = [:]
        func note(_ entries: [Entry]) {
            for entry in entries where places[entry.name] == nil { places[entry.name] = entry.frame.minY + gone }
        }
        /// How far the list has gone when it shows this. nil when nothing of it is known.
        func place(_ entries: [Entry]) -> CGFloat? {
            // A browser can press what does not show flat against the edge, so only whole entries say it.
            let went = entries.filter { $0.frame.height >= row / 2 }.compactMap { entry in places[entry.name].map { $0 - entry.frame.minY } }.sorted()
            return went.isEmpty ? nil : went[went.count / 2]
        }
        func know(_ entries: [Entry]) {
            guard let now = place(entries) else { return }
            gone = now
            note(entries)
        }
        func names() -> [String] { places.sorted { ($0.value, $0.key) < ($1.value, $1.key) }.map(\.key) }
        note(shown)
        while true {
            while true {
                if let there = shown.first(where: { NameMatching.fit(wanted, $0.name) == .same }) { return (.found(there.name), names()) }
                guard nowMs() < end, !isStopped() else { return (.goesOn, names()) }
                // From the end of the list the way leads straight back to where it began, and on from there.
                let far = (straight ?? (way < 0 && gone >= row && !isKnown ? -gone : way * page)) * part, step = far / (gain ?? 1)
                straight = nil
                let told = turned(by: step, from: shown, lagMs: lagMs) { now in
                    // It has gone nearly all the way, so there is no need to wait until it rests.
                    guard gain != nil, !isKnown, now.contains(where: { places[$0.name] == nil }), let at = place(now) else { return false }
                    return (at - gone) / far > 0.85
                }
                var after = told.entries
                if told.isAtRest, let ms = told.showedMs { lagMs = min(Self.turnMs, max(lagMs, ms)) }
                // What still comes of the turn before goes the other way.
                let pageStep = pageWent(), isPage = pageStep * step > 0
                if isPage, gain == nil {
                    // The list has not moved by itself so far, so this was not meant for the page.
                    know(after)
                    after = turned(by: -pageStep, from: after, lagMs: lagMs).entries
                    _ = pageWent()
                }
                guard !after.isEmpty else { return (.closed, names()) }
                let now = place(after)
                // The list is at its end when the same entries stay, while the page moves or though it went by more than one of
                // them: such a list tells of all it has.
                if after == shown || after.map(\.name) == shown.map(\.name) && (isPage || abs((now ?? gone) - gone) >= 1.5 * row) {
                    (gone, shown) = (now ?? gone, after)
                    break
                }
                if now == nil, abs(far) > row {
                    // Something may have been passed over.
                    shown = turned(by: -step, from: after, lagMs: lagMs).entries
                    _ = pageWent()
                    guard !shown.isEmpty else { return (.closed, names()) }
                    know(shown)
                    part /= 2
                    continue
                }
                if let now, told.isAtRest, !isPage {
                    // The end of the list cuts a turn short, so the longest way counts.
                    gain = min(10, max(gain ?? 0.1, abs((now - gone) / step)))
                    part = 1
                }
                gone = now ?? gone + far
                shown = after
                note(after)
                if isPage, gain == nil { break }
            }
            if way > 0 { way = -1; continue }
            // The whole list is known now. The only one that holds the words is gone to by its own name.
            let all = names()
            guard !isKnown, case .one(let index) = DropdownPolicy.option(for: wanted, in: all) else { return (.notThere, all) }
            (wanted, isKnown, way) = (all[index], true, 1)
            straight = places[wanted].map { $0 - gone - area.minY - area.height / 3 }.flatMap { abs($0) < 1 ? nil : $0 }
        }
    }

    /// What the list tells of after a turn, once it has come to rest or that is enough. `lagMs`: how long this app has taken to
    /// show a turn, so that the rest of the turn before is not taken for this one. `showedMs`: when it first showed something new.
    private func turned(
        by step: CGFloat, from shown: [Entry], lagMs: Int, until isEnough: ([Entry]) -> Bool = { _ in false }
    ) -> (entries: [Entry], isAtRest: Bool, showedMs: Int?) {
        turn(step)
        let began = nowMs()
        var last = shown, showedMs: Int?
        while true {
            sleep(Self.pollMs)
            let now = read(), time = nowMs() - began
            if now != shown { showedMs = showedMs ?? time }
            if now.isEmpty || now != shown && now == last && time >= lagMs * 3 / 2 || time >= (now == shown ? Self.turnMs : Self.restMs) { return (now, true, showedMs) }
            if isEnough(now) { return (now, false, showedMs) }
            last = now
        }
    }
}
