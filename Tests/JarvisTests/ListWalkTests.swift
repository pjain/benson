import XCTest
@testable import JarvisCore

/// Long lists that only tell of the entries that show.
final class ListWalkTests: XCTestCase {
    /// A list of rows 20 points high in a window of 200, on a page.
    private final class LongList {
        let names: [String]
        var place: CGFloat, clock = 0, turns: [CGFloat] = [], isOpen = true, page: CGFloat = 0
        /// How far one asked point goes. `chains`: at its end a list hands the wheel on to the page, and moves with it.
        var gain: CGFloat = 1, movesPage = false, chains = false, tellsAll = false, closesAfter = Int.max, isStopped = false
        private var pageThen: CGFloat = 0

        init(_ names: [String], from start: Int = 0) { (self.names, place) = (names, CGFloat(start) * 20) }

        func read() -> [ListWalk.Entry] {
            guard isOpen else { return [] }
            return names.enumerated().compactMap { index, name in
                let frame = CGRect(x: 0, y: CGFloat(index) * 20 - place, width: 100, height: 20)
                return tellsAll || frame.maxY > 0 && frame.minY < 200 ? ListWalk.Entry(name: name, frame: frame.offsetBy(dx: 0, dy: -page)) : nil
            }
        }

        func turn(_ points: CGFloat) {
            turns.append(points)
            if movesPage { page += points; return }
            let was = place
            place = min(max(0, CGFloat(names.count) * 20 - 200), max(0, place + points * gain))
            if chains { page += points * gain - (place - was) }
            if turns.count >= closesAfter { isOpen = false }
        }

        func go(for name: String) -> (end: ListWalk.End, names: [String]) {
            ListWalk(
                read: read, turn: turn, pageWent: { defer { self.pageThen = self.page }; return abs(self.page - self.pageThen) > 2 ? self.page - self.pageThen : 0 }, isStopped: { self.isStopped }, nowMs: { self.clock }, sleep: { self.clock += $0 }
            ).go(for: name, in: CGRect(x: 0, y: 0, width: 100, height: 200))
        }
    }

    private let countries = (1...90).map { "Country \($0) of all" }

    func testAnEntryFarDownIsFound() {
        let list = LongList(countries)
        XCTAssertEqual(list.go(for: "country 77 of all").end, .found("Country 77 of all"))
        XCTAssertTrue(list.read().contains { $0.name == "Country 77 of all" }, "and shows")
        XCTAssertLessThan(list.clock, 2_500)
    }

    func testOneAboveWhereTheListBeganIsFoundAfterItsEnd() {
        let list = LongList(countries, from: 60)
        XCTAssertEqual(list.go(for: "Country 4 of all").end, .found("Country 4 of all"))
    }

    func testAListWithoutItIsKnownWholeAfterwards() {
        let list = LongList(countries, from: 40), told = list.go(for: "Atlantis")
        XCTAssertEqual(told.end, .notThere)
        XCTAssertEqual(told.names, countries)
    }

    func testALongerNameIsOnlyTakenWhenTheWholeListHasNoOther() {
        let alone = LongList(countries + ["Congo (Republic)"])
        XCTAssertEqual(alone.go(for: "Congo").end, .found("Congo (Republic)"))
        XCTAssertTrue(alone.read().contains { $0.name == "Congo (Republic)" })
        let two = LongList(["Congo (Republic)"] + countries + ["Congo (Democratic Republic)"])
        XCTAssertEqual(two.go(for: "Congo").end, .notThere, "neither of the two")
        let exact = LongList(["Congo (Republic)"] + countries + ["Congo"])
        XCTAssertEqual(exact.go(for: "Congo").end, .found("Congo"))
    }

    func testAListThatTellsOfAllItHasIsNotGoneThrough() {
        let list = LongList(countries, from: 0)
        list.tellsAll = true
        XCTAssertEqual(list.go(for: "Atlantis").end, .notThere)
        XCTAssertLessThanOrEqual(list.turns.count, 2)
    }

    func testAShortListEndsAtOnce() {
        let list = LongList(["Small", "Medium", "Large"])
        XCTAssertEqual(list.go(for: "Huge").end, .notThere)
        XCTAssertLessThanOrEqual(list.clock, 700)
    }

    func testAPageThatMovesInsteadIsTurnedBack() {
        let list = LongList(["Small", "Medium", "Large"])
        list.movesPage = true
        XCTAssertEqual(list.go(for: "Huge").end, .notThere)
        XCTAssertEqual(list.page, 0)
        let long = LongList(countries, from: 30)
        long.movesPage = true
        XCTAssertEqual(long.go(for: "Country 77 of all").end, .notThere, "the wheel does not reach it")
        XCTAssertEqual(long.page, 0)
    }

    func testAPageThatScrollsOnAtTheEndOfTheListOnlySaysThatItIsTheEnd() {
        let list = LongList(countries, from: 40)
        list.chains = true
        let told = list.go(for: "Atlantis")
        XCTAssertEqual(told.end, .notThere)
        XCTAssertEqual(told.names, countries)
        let atTheEnd = LongList(["Zell"] + countries + ["Upper Zell"], from: 82)
        atTheEnd.chains = true
        XCTAssertEqual(atTheEnd.go(for: "Zell").end, .found("Zell"), "though it opened at its end")
    }

    func testNothingIsPassedOverWhereOnePointGoesFurther() {
        let list = LongList(countries)
        list.gain = 4
        XCTAssertEqual(list.go(for: "Atlantis").names, countries)
        let middle = LongList(countries, from: 40)
        middle.gain = 4
        XCTAssertEqual(middle.go(for: "Atlantis").names, countries)
        let slow = LongList(countries, from: 50)
        slow.gain = 0.3
        XCTAssertEqual(slow.go(for: "Country 1 of all").end, .found("Country 1 of all"))
    }

    func testItStopsWhenTheListClosesOrTheUserTakesOver() {
        let closing = LongList(countries)
        closing.closesAfter = 2
        XCTAssertEqual(closing.go(for: "Country 80 of all").end, .closed)
        let taken = LongList(countries)
        taken.isStopped = true
        XCTAssertEqual(taken.go(for: "Country 80 of all").end, .goesOn)
        XCTAssertEqual(taken.turns, [])
    }
}
