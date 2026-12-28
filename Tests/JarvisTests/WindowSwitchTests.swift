import CoreGraphics
import XCTest
@testable import JarvisCore

/// "Switch back to …" with the name of something that runs in an open window.
final class WindowSwitchTests: XCTestCase {
    private typealias Window = NativeOSTools.WindowSummary

    private func window(_ id: UInt32, _ app: String, _ title: String) -> Window {
        Window(windowID: id, pid: pid_t(app.utf8.reduce(0) { $0 * 7 % 9973 + Int($1) }), appName: app, bundleID: "test.\(app)", title: title, bounds: CGRect(x: 0, y: 0, width: 900, height: 600))
    }

    /// Front to back, a browser in front.
    private lazy var open = [
        window(1, "Firefox", "Weather in Oslo"),
        window(2, "Terminal", "atlas — ◑ Faster search on the map — caffeinate ◂ claude — 82×41"),
        window(3, "Terminal", "recipes — Claude Code — claude — 82×42"),
        window(4, "Terminal", "atlas — vim notes.md — 80×24"),
        window(5, "Obsidian", "Garden plan - Vault - Obsidian v1.8"),
        window(6, "Krita", "poster.kra — Krita"),
        window(7, "Xcode", "Lighthouse — Beacon.swift")
    ]

    private func meant(_ command: String, in windows: [Window]? = nil, isOver: Bool = true) -> UInt32? {
        let windows = windows ?? open
        return WindowSwitch.window(in: command, open: windows, front: windows.first?.pid, isOver: isOver)?.window.windowID
    }

    // MARK: A name in a title

    func testAWindowIsFoundByWhatRunsInIt() {
        for (said, id) in [
            ("Switch back to Claude.", 2), ("switch to Claude", 2), ("okay now switch back to claude please", 2), ("take me back to Claude", 2),
            ("switch to Claude Code", 3), ("jump back to the garden plan", 5), ("flip back to my lighthouse window", nil), ("swap to lighthouse", nil),
            ("switch back to lighthouse", 7), ("switch to the vault", 5), ("Benson, switch back to Claude and ask it to run the tests", 2),
            ("switch to claude, tell it that the map is slow", 2)
        ] as [(String, UInt32?)] { XCTAssertEqual(meant(said), id, said) }
    }

    /// These ask for the app, the site or a page, or for nothing that is open.
    func testAnythingElseIsLeftAlone() {
        for said in [
            "open Claude", "go to Claude", "Claude", "switch back", "switch to dark mode", "switch back to the Claude tab", "go back to the claude website",
            "switch to Claude in the browser", "switch the lights to claude", "show me Claude", "ask Claude to switch back", "switch to X", "go back"
        ] { XCTAssertNil(meant(said), said) }
    }

    func testTheWindowInFrontIsNotSwitchedTo() {
        let inTerminal = [open[1], open[0], open[2], open[3]]
        XCTAssertEqual(meant("switch back to Claude", in: inTerminal), 3, "the other one")
        XCTAssertNil(meant("switch back to Claude", in: [open[1], open[0], open[3]]))
    }

    func testAPageThatWasUsedLaterIsMeantInstead() {
        let browsing = [open[4], window(8, "Firefox", "Claude"), open[1]]
        XCTAssertNil(meant("switch back to Claude", in: browsing), "the page in the browser")
        XCTAssertEqual(meant("switch back to Claude", in: [open[4], open[1], window(8, "Firefox", "Claude")]), 2)
    }

    /// "Go back to messages" on a website can be a part of it.
    func testOnAWebsiteOnlyTheAppBeforeIsGoneBackTo() {
        XCTAssertEqual(meant("go back to claude"), 2)
        XCTAssertNil(meant("go back to lighthouse"))
        XCTAssertEqual(meant("go back to lighthouse", in: [open[4], open[0], open[1], open[6]]), 7, "no website in front")
    }

    func testTheNameOfAnAppIsToldApart() {
        let match = WindowSwitch.window(in: "switch back to the terminal", open: open, front: open[0].pid, isOver: true)
        XCTAssertEqual(match?.isApp, true)
        XCTAssertEqual(WindowSwitch.window(in: "switch back to claude", open: open, front: open[0].pid, isOver: true)?.isApp, false)
        XCTAssertNil(meant("switch to terminal and list the files", in: [open[1], open[2], open[0]]), "it is in front, and its other window stays behind")
    }

    func testWhetherThereIsMoreToDo() {
        func isAll(_ said: String) -> Bool? { WindowSwitch.window(in: said, open: open, front: open[0].pid, isOver: true)?.isAll }
        XCTAssertEqual(isAll("switch back to Claude please"), true)
        XCTAssertEqual(isAll("switch to the Claude window"), true)
        XCTAssertEqual(isAll("switch to Claude and say hello"), false)
        XCTAssertTrue(WindowSwitch.isAll("Switch back to clone, please.", name: "claude"))
        XCTAssertTrue(WindowSwitch.isAll("switch to Claude Code", name: "Claude Code"))
        XCTAssertFalse(WindowSwitch.isAll("switch to Claude and say hello", name: "claude"))
        XCTAssertFalse(WindowSwitch.isAll("say hello", name: "claude"))
    }

    /// What comes behind the name says whether the window is wanted now. Only the model can tell the unclear ones.
    func testWhetherItIsWantedNow() {
        func next(_ said: String, isOver: Bool = true) -> WindowSwitch.Next? { WindowSwitch.window(in: said, open: open, front: open[0].pid, isOver: isOver)?.next }
        for said in ["Switch back to Claude.", "switch back to claude please", "okay now switch to the Claude window"] { XCTAssertEqual(next(said), .nothing, said) }
        for said in [
            "switch back to Claude and ask it how far it is", "Benson, switch to Claude, and then ask it", "switch to the claude window and say hello", "Switch to Claude. Ask it to run the tests.",
            "switch back to claude then scroll up"
        ] { XCTAssertEqual(next(said), .step, said) }
        for said in [
            "switch back to Claude after I send this", "switch back to Claude, after I send this", "take me back to claude when I'm done here", "switch to the claude window once this has loaded",
            "switch back to Claude Code in a minute or so if I say so", "switch back to claude before you do anything else", "switch to claude, tell it that the map is slow"
        ] { XCTAssertTrue([.unclear, nil].contains(next(said)), said) }
        XCTAssertEqual(next("switch back to claude after", isOver: false), .unclear)
        XCTAssertEqual(next("okay switch back to claude and", isOver: false), .step)
        XCTAssertEqual(next("switch to the claude window", isOver: false), .nothing)
    }

    /// A name that was heard wrong is no other matter.
    func testAMisheardNameIsWantedNowOrLaterToo() {
        func next(_ said: String) -> WindowSwitch.Next? { WindowSwitch.closest(to: said, open: open, front: open[0].pid, known: known)?.next }
        XCTAssertEqual(next("Switch back to clone."), .nothing)
        XCTAssertEqual(next("switch back to clone and ask it how far it is"), .step)
        XCTAssertEqual(next("Okay switch back to clone. Ask it how far it is."), .step)
        XCTAssertEqual(next("switch back to clone, after I send this"), .unclear)
        XCTAssertNil(next("switch back to clone after I send this"), "the model has all the words")
    }

    // MARK: While it is being said

    func testANameCountsOnceItIsWhole() {
        for said in ["switch back to", "switch back to claude", "switch to claude co", "switch to claude we", "switch to claude in", "switch back to obsid", "switch to google d"] {
            XCTAssertNil(meant(said, isOver: false), said)
        }
        XCTAssertEqual(meant("switch back to claude and", isOver: false), 2)
        XCTAssertEqual(meant("switch to claude code and", isOver: false), 3)
        XCTAssertEqual(meant("okay switch to the garden plan then", isOver: false), 5)
    }

    // MARK: Heard wrong

    private let known: [NamedThing] = ["Notes", "Calendar", "Blender", "Music", "Discord", "Safari"].map { NamedThing(name: $0, place: .mine, target: .app($0)) }
        + NameCatalog.sites(opened: [:])

    private func sounding(_ command: String, _ windows: [Window]? = nil) -> UInt32? {
        let windows = windows ?? open
        return WindowSwitch.closest(to: command, open: windows, front: windows.first?.pid, known: known)?.window.windowID
    }

    func testANameThatWasHeardWrongIsFoundByItsSound() {
        for (said, id) in [
            ("Switch back to clone.", 2), ("switch back to clod", 2), ("switch to clawed", 2), ("Switch to clawed code.", 3), ("switch to the claw code window", 3),
            ("switch back to obsidion", 5), ("switch to critter", 6), ("switch back to light house", 7), ("switch to the garden plant", 5)
        ] as [(String, UInt32)] { XCTAssertEqual(sounding(said), id, said) }
    }

    func testWhatSoundsLikeNothingOpenIsLeftToTheModel() {
        for said in [
            "switch to dark mode", "switch back to English", "switch to full screen", "switch back to the previous version", "switch to landscape",
            "switch to the next one", "switch to notes", "switch back to discord", "switch to YouTube", "switch back to the old layout", "switch to airplane mode",
            "switch to my other account", "switch back to the last song", "switch to that color", "switch to clean", "switch to incognito", "switch to a bigger font", "go back to sleep", "go back to the start",
            "switch to the clone tab"
        ] { XCTAssertNil(sounding(said), said) }
    }

    /// Prints how alike they are, to choose the limit by.
    func testLikenessTable() throws {
        guard ProcessInfo.processInfo.environment["BENSON_LIKENESS"] != nil else { throw XCTSkip("only to look at") }
        let pairs = [
            ("clone", "claude"), ("clod", "claude"), ("clawed", "claude"), ("cloud", "claude"), ("claw", "claude"), ("close", "claude"), ("clawed code", "Claude Code"), ("claw code", "Claude Code"),
            ("obsidion", "Obsidian"), ("obsession", "Obsidian"), ("critter", "Krita"), ("critic", "Krita"), ("light house", "Lighthouse"), ("ghosty", "Ghostty"), ("note shun", "Notion"),
            ("figure", "Figma"), ("fig ma", "Figma"), ("slacks", "Slack"), ("linear", "Lynier"), ("cursor", "Curser"), ("code x", "Codex"), ("codecs", "Codex"), ("gem in i", "Gemini"),
            ("dark mode", "claude"), ("landscape", "Vault"), ("english", "poster"), ("the start", "atlas"), ("sleep", "claude"), ("incognito", "Beacon"), ("full screen", "Krita"), ("next one", "notes"),
            ("the previous version", "recipes"), ("bigger font", "Beacon"), ("last song", "atlas"), ("caps", "claude"), ("color", "claude"), ("clean", "claude"), ("clock", "claude"), ("class", "atlas")
        ]
        for (heard, name) in pairs {
            print(String(format: "LIKE %.2f  %@ / %@", NameMatcher.likeness(NameMatcher.joined(heard), SoundMatch.pronunciations(of: heard), name), heard, name))
        }
    }

    // MARK: Titles, and closing a tab by its title

    func testTheNamesInATitle() {
        XCTAssertTrue(NameCatalog.names(inTitle: "atlas — caffeinate ◂ claude — 80×24").contains("claude"))
        XCTAssertTrue(NameCatalog.names(inTitle: "Home / X").contains("X"))
        XCTAssertFalse(NameCatalog.names(inTitle: "Home/X").contains("X"), "a path")
    }

    func testATabMayBeClosedByWhatItsTitleSays() {
        for (said, title) in [("Close X", "Home / X"), ("close reddit please", "Hot posts - Reddit"), ("get rid of the weather", "Weather | Oslo"), ("okay close X", "Notifications / X")] {
            XCTAssertTrue(TabRequest.asksToClose(said, url: title), said)
        }
        for (said, title) in [("close X", "Payment - Bank"), ("don't close X", "Home / X"), ("read X", "Home / X"), ("close X", "Generation X explained"), ("close that", "Home / X"), ("close", "Home / X")] {
            XCTAssertFalse(TabRequest.asksToClose(said, url: title), "\(said) \(title)")
        }
    }

    // MARK: This Mac

    /// Reading the open windows has to be quick, and they come front to back.
    @MainActor
    func testReadingTheOpenWindowsIsQuick() async {
        _ = await OpenWindowsNow.read()
        let began = ProcessInfo.processInfo.systemUptime
        let windows = await OpenWindowsNow.read()
        let ms = Int((ProcessInfo.processInfo.systemUptime - began) * 1000)
        print("WINDOWS \(windows.count) in \(ms) ms")
        XCTAssertLessThan(ms, 400)
    }
}
