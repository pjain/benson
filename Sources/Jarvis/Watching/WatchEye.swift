import Accelerate
import CoreGraphics
import Foundation

/// A window, small and grey: enough to see that something in it has changed, and where.
struct Glimpse: Equatable, Sendable {
    /// Fine enough for one digit in small print. In cells twice as wide, some digits look like others.
    static let mostColumns = 320
    /// How much lighter or darker a cell has to be, out of 255. A window that stands still makes nothing at all.
    static let difference: Float = 3
    /// A place is this many cells wide and high, about as large as a letter: a clock keeps to its places whatever it shows.
    static let place = 4

    let columns: Int
    let cells: [Float]

    init?(_ picture: CGImage) {
        let width = picture.width, height = picture.height, columns = min(Self.mostColumns, width / 4), rows = columns > 0 ? min(height, max(1, columns * height / width)) : 0
        guard columns > 0, rows > 0, let context = CGContext(
            data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: width, space: CGColorSpaceCreateDeviceGray(), bitmapInfo: CGImageAlphaInfo.none.rawValue
        ) else { return nil }
        context.draw(picture, in: CGRect(x: 0, y: 0, width: width, height: height))
        guard let grey = context.data else { return nil }
        var all = vImage_Buffer(data: grey, height: vImagePixelCount(height), width: vImagePixelCount(width), rowBytes: width)
        let small = [UInt8](unsafeUninitializedCapacity: columns * rows) { place, count in
            var few = vImage_Buffer(data: place.baseAddress, height: vImagePixelCount(rows), width: vImagePixelCount(columns), rowBytes: columns)
            count = vImageScale_Planar8(&all, &few, nil, vImage_Flags(kvImageNoFlags)) == kvImageNoError ? columns * rows : 0
        }
        guard !small.isEmpty else { return nil }
        self.columns = columns
        cells = vDSP.integerToFloatingPoint(small, floatingPointType: Float.self)
    }

    private var placesAcross: Int { columns / Self.place + 1 }
    var places: Int { placesAcross * (cells.count / columns / Self.place + 1) }

    /// The places that differ. nil when the window has another shape by now, so that nothing can be compared.
    func changes(since other: Glimpse) -> Set<Int>? {
        guard let steps = steps(from: other) else { return nil }
        guard vDSP.maximumMagnitude(steps) >= Self.difference else { return [] }
        var changed = Set<Int>()
        for cell in steps.indices where abs(steps[cell]) >= Self.difference {
            changed.insert(cell / columns / Self.place * placesAcross + cell % columns / Self.place)
        }
        return changed
    }

    func isLike(_ other: Glimpse) -> Bool { steps(from: other).map { vDSP.maximumMagnitude($0) < Self.difference } ?? false }

    private func steps(from other: Glimpse) -> [Float]? {
        columns == other.columns && cells.count == other.cells.count ? vDSP.subtract(cells, other.cells) : nil
    }
}

/// Decides when a look at a window is worth a question to the AI, which costs money: when something is new and stands still.
/// What goes on changing at the same places and never means anything (a clock, an advert, a log that runs) is asked about ever
/// more rarely, until it comes to rest. Times are in milliseconds.
struct WatchEye: Sendable {
    static let still = 700
    /// The first question does not wait any longer for a window that never stands still.
    static let first = 3_000
    /// Between an answer and the next question.
    static let shortestGap = 2_000
    /// What never stands still is asked about all the same, at first after this and then with growing gaps.
    static let restless = 6_000
    /// Where changes have meant nothing before, the window has to rest for longer, and every time that means nothing again
    /// for twice as long. So the end of something is seen soon after it, measured by the breaks it has made on the way.
    static let rest = 4_000
    static let longest = 300_000
    /// The same picture once more. The AI can be wrong, and nothing may move again before somebody does something.
    static let secondLook = 15_000

    private enum Reason { case first, elsewhere, atRest, moving, again }

    /// What the AI has seen and what meant nothing, the last one last.
    private var judged: [Glimpse] = []
    private var last: Glimpse?
    /// When anything moved, and when something moved where changes may mean something.
    private var movedAt = 0, newsMovedAt = 0
    /// Since when it has looked like nothing the AI has seen.
    private var newSince: Int?
    private var answeredAt: Int?
    private var reason = Reason.first
    /// How often each place has changed without meaning anything, and the ones that have changed since the AI saw it.
    private var meaningless: [Int] = [], strayed: Set<Int> = []
    private var restFor = Self.rest, gap = Self.restless
    private var again: (picture: Glimpse, at: Int)?

    init() {}

    private func isDull(_ place: Int) -> Bool { meaningless[place] >= 2 }

    private mutating func countStrayed() {
        for place in strayed { meaningless[place] += 1 }
        strayed = []
    }

    /// To be told every look. True when the AI should be asked about this one.
    mutating func isWorthAsking(_ now: Glimpse, at time: Int) -> Bool {
        let moved = last.flatMap { now.changes(since: $0) }
        if moved == nil { (meaningless, strayed) = (Array(repeating: 0, count: now.places), []) }
        if moved?.isEmpty != true { movedAt = time }
        if moved?.allSatisfy(isDull) != true { newsMovedAt = time }
        strayed.formUnion(moved ?? [])
        last = now
        if !judged.contains(where: now.isLike) {
            newSince = newSince ?? time
        } else if newSince != nil {
            // It went and came back by itself: a blinking cursor, an advert that goes round.
            countStrayed()
            newSince = nil
        }

        if let answeredAt, time - answeredAt < Self.shortestGap { return false }
        guard let since = newSince else {
            guard let again, now.isLike(again.picture), time >= again.at, time - newsMovedAt >= Self.still else { return false }
            return asks(.again)
        }
        guard let known = judged.last else { return (time - newsMovedAt >= Self.still || time - since >= Self.first) && asks(.first) }
        if now.changes(since: known)?.allSatisfy(isDull) != true, time - newsMovedAt >= Self.still { return asks(.elsewhere) }
        if time - movedAt >= restFor { return asks(.atRest) }
        return time - max(since, answeredAt ?? 0) >= gap && asks(.moving)
    }

    private mutating func asks(_ why: Reason) -> Bool {
        reason = why
        return true
    }

    /// The AI has seen this picture: it has not happened yet.
    mutating func meantNothing(_ picture: Glimpse, at time: Int) {
        if let known = judged.last {
            strayed.formUnion(picture.changes(since: known) ?? [])
            countStrayed()
        }
        strayed = []
        judged = (judged + [picture]).suffix(6)
        answeredAt = time
        newSince = nil
        again = reason == .first || reason == .elsewhere ? (picture, time + Self.secondLook) : nil
        switch reason {
        case .first, .elsewhere, .again: break
        case .atRest: restFor = min(restFor * 2, Self.longest)
        case .moving: gap = min(gap * 2, Self.longest)
        }
    }

    /// The question did not get through. It is asked again after a while.
    mutating func gotNoAnswer(at time: Int) { answeredAt = time }

    /// How long until the next look. Often while something new goes on, and rarely in a window where nothing has for long.
    func pause(at time: Int) -> Int {
        guard last != nil else { return 350 }
        return switch time - newsMovedAt {
        case ..<2_000: 350
        case ..<120_000: 700
        case ..<900_000: 2_000
        default: 4_000
        }
    }
}
