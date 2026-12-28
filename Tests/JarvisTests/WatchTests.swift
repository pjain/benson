import AppKit
import XCTest
@testable import JarvisCore

/// "Tell me when the download is done", "each time the other one has moved, make your move": when the AI is asked, what its
/// answer does, and what may never happen by itself.
@MainActor
final class WatchTests: XCTestCase {
    private static let window = NativeOSTools.WindowSummary(windowID: 7, pid: 1, appName: "Safari", bundleID: "com.apple.Safari", title: "Game", bounds: CGRect(x: 0, y: 0, width: 900, height: 600))

    private static func order(_ condition: String = "there is a new O on the board", next: String? = "make my move", words: String = "each time they move, make your move", window: NativeOSTools.WindowSummary = WatchTests.window) throws -> WatchOrder {
        try XCTUnwrap(WatchOrder(condition: condition, next: next, words: words, window: window))
    }

    // MARK: What is asked for

    func testTheConditionCompletesUntil() throws {
        for given in ["until the download is done", "When the download is done.", " the download is done… ", "“the download is done”"] {
            XCTAssertEqual(try XCTUnwrap(WatchOrder(condition: given, next: nil, words: "tell me", window: Self.window)).condition, "the download is done", given)
        }
        for empty in [nil, "", "  ", "until "] { XCTAssertNil(WatchOrder(condition: empty, next: nil, words: "tell me", window: Self.window), empty ?? "nil") }
        XCTAssertTrue(try Self.order(next: nil).isOnlyToTell)
        XCTAssertTrue(try Self.order(next: " \n").isOnlyToTell)
        XCTAssertFalse(try Self.order().isOnlyToTell)
        XCTAssertLessThanOrEqual(try Self.order(String(repeating: "long ", count: 99)).condition.count, WatchOrder.longestCondition)
    }

    func testTheBarSaysWhatItWaitsFor() throws {
        XCTAssertNil(WatchOrder.summary([]))
        XCTAssertEqual(WatchOrder.summary([try Self.order("the download is done")]), "Watching until the download is done")
        XCTAssertEqual(WatchOrder.summary([try Self.order(), try Self.order("b")]), "Watching for 2 things")
        XCTAssertNil(WatchOrder.note([]))
        XCTAssertTrue(try XCTUnwrap(WatchOrder.note([try Self.order("the download is done")])).contains("until \"the download is done\" (Safari)"))
    }

    func testOnlyStopWatchingItselfEndsItWithoutTheModel() {
        for said in ["stop watching", "Stop watching.", "stop watching it", "Stop watching that now, please"] { XCTAssertTrue(WatchOrder.isStop(said), said) }
        for said in ["stop", "stop watching videos and get to work", "stop the music", "don't stop watching", "watching", "I'll stop watching when it's done"] {
            XCTAssertFalse(WatchOrder.isStop(said), said)
        }
    }

    // MARK: When it is worth a question

    private struct Mark { let cell: Int, isCross: Bool }

    /// A game in a window, with a text cursor, a clock, a bar, an advert that goes round or a film when wanted. At half its
    /// size, so that thousands of looks take seconds.
    private static func picture(_ marks: [Mark] = [], caret: Bool = false, clock: Int? = nil, bar: Double? = nil, advert: Int? = nil, film: Int? = nil, width: Int = 900, height: Int = 600) -> CGImage {
        let context = CGContext(data: nil, width: width / 2, height: height / 2, bitsPerComponent: 8, bytesPerRow: 0, space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
        context.scaleBy(x: 0.5, y: 0.5)
        context.setFillColor(CGColor(gray: 1, alpha: 1))
        context.fill(CGRect(x: 0, y: 0, width: width, height: height))
        context.setStrokeColor(CGColor(gray: 0.2, alpha: 1))
        context.setLineWidth(3)
        for line in 1...2 {
            context.strokeLineSegments(between: [CGPoint(x: 200 + line * 100, y: 200), CGPoint(x: 200 + line * 100, y: 500), CGPoint(x: 200, y: 200 + line * 100), CGPoint(x: 500, y: 200 + line * 100)])
        }
        for mark in marks {
            let box = CGRect(x: 230 + mark.cell % 3 * 100, y: 230 + mark.cell / 3 * 100, width: 40, height: 40)
            if mark.isCross {
                context.strokeLineSegments(between: [CGPoint(x: box.minX, y: box.minY), CGPoint(x: box.maxX, y: box.maxY), CGPoint(x: box.minX, y: box.maxY), CGPoint(x: box.maxX, y: box.minY)])
            } else { context.strokeEllipse(in: box) }
        }
        context.setFillColor(CGColor(gray: 0.1, alpha: 1))
        if caret { context.fill(CGRect(x: 620, y: 60, width: 2, height: 18)) }
        if let clock {
            context.textPosition = CGPoint(x: 780, y: 570)
            CTLineDraw(CTLineCreateWithAttributedString(NSAttributedString(string: String(format: "%02d:%02d", clock / 60, clock % 60), attributes: [.font: NSFont.systemFont(ofSize: 22)])), context)
        }
        if let bar { context.fill(CGRect(x: 100, y: 100, width: 700 * bar, height: 14)) }
        if let advert { context.fill(CGRect(x: 640 + advert % 13 * 9, y: 300 + advert % 7 * 11, width: 60, height: 60)) }
        if let film {
            for part in 0..<12 {
                let shade = UInt64(film * 12 + part + 1) &* 0x9E37_79B9_7F4A_7C15
                context.setFillColor(CGColor(gray: CGFloat(shade >> 56) / 255, alpha: 1))
                context.fill(CGRect(x: 640 + part % 4 * 50, y: 300 + part / 4 * 50, width: 50, height: 50))
            }
        }
        return context.makeImage()!
    }

    /// Runs the eye over what a window shows and gives back when it asked. Each answer is "not yet" and takes a second.
    private func questions(for seconds: Int, _ shows: (_ ms: Int) -> CGImage) -> [Double] {
        var eye = WatchEye(), time = 0, asked: [Double] = []
        while time < seconds * 1_000 {
            time += eye.pause(at: time)
            guard let look = Glimpse(shows(time)) else { XCTFail("no picture"); break }
            guard eye.isWorthAsking(look, at: time) else { continue }
            asked.append(Double(time) / 1_000)
            time += 1_000
            eye.meantNothing(look, at: time)
        }
        return asked
    }

    func testAWindowThatStandsStillIsAskedAboutTwiceAndNeverAgain() {
        let board = Self.picture([Mark(cell: 4, isCross: true)])
        let asked = questions(for: 3_600) { _ in board }
        XCTAssertEqual(asked.count, 2, "\(asked)")
        XCTAssertLessThan(asked.first ?? 99, 3)
    }

    func testAMoveIsAskedAboutAtOnce() {
        let before = Self.picture([Mark(cell: 4, isCross: true)]), after = Self.picture([Mark(cell: 4, isCross: true), Mark(cell: 0, isCross: false)])
        for at in [9, 40, 700, 3_000] {
            let asked = questions(for: at + 60) { $0 < at * 1_000 ? before : after }
            let first = asked.first { $0 >= Double(at) } ?? 9_999
            XCTAssertLessThan(first - Double(at), 5, "after \(at) s: \(asked)")
        }
    }

    func testWhatGoesRoundIsNoticedWithoutTheAI() {
        let board = [Mark(cell: 4, isCross: true)], moved = board + [Mark(cell: 8, isCross: false)]
        for (what, show) in [
            ("a blinking cursor", { marks, ms in Self.picture(marks, caret: ms / 530 % 2 == 0) }),
            ("a cursor and a clock", { marks, ms in Self.picture(marks, caret: ms / 530 % 2 == 0, clock: ms / 1_000) }),
            ("an advert", { marks, ms in Self.picture(marks, advert: ms / 200) }),
            ("a film", { marks, ms in Self.picture(marks, film: ms / 200) })
        ] as [(String, ([Mark], Int) -> CGImage)] {
            XCTAssertLessThan(questions(for: 900) { show(board, $0) }.count, 12, what)
            for at in [60, 300] {
                let asked = questions(for: at + 60) { show($0 < at * 1_000 ? board : moved, $0) }
                XCTAssertLessThan((asked.first { $0 >= Double(at) } ?? 9_999) - Double(at), 5, "the move beside \(what) is seen at once: \(asked)")
            }
        }
    }

    func testAPageWhereTheMinutesTickCostsLittle() {
        let asked = questions(for: 7_200) { Self.picture(clock: $0 / 60_000) }
        XCTAssertLessThan(asked.count, 45, "\(asked)")
        XCTAssertLessThan(asked.filter { $0 > 3_600 }.count, 15, "\(asked)")
    }

    func testABarThatFillsIsAskedAboutRarelyAndSoonAfterItsEnd() {
        let asked = questions(for: 700) { Self.picture(bar: min(1, Double($0) / 600_000)) }
        XCTAssertLessThan(asked.count, 25, "\(asked)")
        XCTAssertLessThan((asked.first { $0 >= 600 } ?? 9_999) - 600, 30, "\(asked)")
    }

    func testWhatNeverRestsIsStillLookedAt() {
        let asked = questions(for: 1_800) { Self.picture(film: $0 / 200) }
        XCTAssertGreaterThan(asked.count, 5, "\(asked)")
        XCTAssertLessThan(asked.count, 20, "\(asked)")
        let done = questions(for: 1_000) { Self.picture(film: min($0, 900_000) / 200) }
        XCTAssertLessThan((done.first { $0 >= 900 } ?? 9_999) - 900, 10, "its end is seen soon: \(done)")
    }

    func testTheEndOfALogIsSeenByTheBreaksItMadeOnTheWay() {
        // It writes for 20 seconds and then rests for 6, again and again, until it is done after ten minutes.
        let asked = questions(for: 700) { ms in
            let now = min(ms, 600_000), round = now / 26_000, within = min(now % 26_000, 20_000)
            return Self.picture(film: round * 100 + within / 200)
        }
        XCTAssertLessThan(asked.count, 16, "\(asked)")
        XCTAssertLessThan((asked.first { $0 >= 600 } ?? 9_999) - 600, 20, "\(asked)")
    }

    func testOneDigitIsEnough() throws {
        func said(_ text: String) throws -> Glimpse {
            let context = try XCTUnwrap(CGContext(data: nil, width: 1_280, height: 800, bitsPerComponent: 8, bytesPerRow: 0, space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue))
            context.setFillColor(CGColor(gray: 1, alpha: 1))
            context.fill(CGRect(x: 0, y: 0, width: 1_280, height: 800))
            let line = CTLineCreateWithAttributedString(NSAttributedString(string: text, attributes: [.font: NSFont.systemFont(ofSize: 11), .foregroundColor: NSColor.darkGray]))
            context.textPosition = CGPoint(x: 700, y: 401)
            CTLineDraw(line, context)
            return try XCTUnwrap(Glimpse(XCTUnwrap(context.makeImage())))
        }
        for (one, other) in [("3", "4"), ("6", "8"), ("8", "9"), ("3", "8"), ("0", "6"), ("5", "6"), ("1", "7")] {
            XCTAssertFalse(try said("\(one) replies").isLike(said("\(other) replies")), "\(one) and \(other)")
        }
        XCTAssertTrue(try said("3 replies").isLike(said("3 replies")))
        XCTAssertNil(try said("3 replies").changes(since: XCTUnwrap(Glimpse(Self.picture(width: 600, height: 600)))), "another shape can't be compared")
    }

    // MARK: What the AI answers

    func testOnlyAClearAnswerCounts() {
        XCTAssertEqual(WatchQuestion.answer(in: "NOT YET"), .notYet)
        XCTAssertEqual(WatchQuestion.answer(in: "**HAPPENED:** They took the top left corner."), .happened("They took the top left corner."))
        XCTAssertEqual(WatchQuestion.answer(in: "HAPPENED"), .happened(""))
        XCTAssertEqual(WatchQuestion.answer(in: "OVER: the game has ended in a draw"), .over("the game has ended in a draw"))
        XCTAssertEqual(WatchQuestion.answer(in: "There is one X in both pictures.\nHAPPENED would need an O.\n\nNOT YET"), .notYet, "the last line is the answer")
        for vague in ["", "I think it happened", "Overall the page looks the same", "Happenedish", "Yes"] { XCTAssertNil(WatchQuestion.answer(in: vague), vague) }
    }

    func testTheQuestionSaysWhatBensonDidItself() throws {
        let order = try Self.order()
        let words = WatchQuestion.words(order, ownSteps: "pressed the middle square", hasBefore: true)
        for part in ["WAIT UNTIL: there is a new O on the board", "each time they move, make your move", "pressed the middle square"] { XCTAssertTrue(words.contains(part), part) }
        XCTAssertFalse(WatchQuestion.words(order, ownSteps: "pressed the middle square", hasBefore: false).contains("pressed the middle square"), "without a picture from before there is nothing it explains")
        XCTAssertFalse(words.contains("make my move"), "what Benson means to do then is none of its business")
    }

    func testPicturesGoWithTheirNamesAndWordsAloneStayAsTheyWere() throws {
        func content(_ api: SideRequest.API, _ pictures: [SideRequest.Picture]) throws -> Any {
            let request = SideRequest(route: .init(api: api, modelID: "m", key: "k"), instructions: "look", turns: [.init(isUser: true, text: "Has it happened?", pictures: pictures)])
            let body = request.body(url: try XCTUnwrap(URL(string: "https://example.com/v1")))
            let said = try XCTUnwrap(body[api == .messages || api == .chat ? "messages" : "input"] as? [[String: Any]])
            return try XCTUnwrap(said.last?["content"])
        }
        let two = [SideRequest.Picture(name: "BEFORE", jpeg: Data([1, 2, 3])), .init(name: "NOW", jpeg: Data([4, 5, 6]))]
        for api in [SideRequest.API.messages, .chat, .responses, .chatGPTPlan] {
            let parts = try XCTUnwrap(content(api, two) as? [[String: Any]], "\(api)")
            XCTAssertEqual(parts.count, 5)
            XCTAssertEqual(parts.compactMap { $0["text"] as? String }, ["BEFORE:", "NOW:", "Has it happened?"])
            let all = String(decoding: try JSONSerialization.data(withJSONObject: parts, options: .withoutEscapingSlashes), as: UTF8.self)
            XCTAssertTrue(all.contains("AQID") && all.contains("BAUG") && all.contains("image/jpeg"), "\(api): \(all)")
        }
        XCTAssertEqual(try content(.messages, []) as? String, "Has it happened?")
        XCTAssertEqual(try content(.chat, []) as? String, "Has it happened?")
    }

    func testThePartOfTheScreenIsTheWindow() throws {
        let context = try XCTUnwrap(CGContext(data: nil, width: 800, height: 500, bitsPerComponent: 8, bytesPerRow: 0, space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue))
        context.setFillColor(CGColor(gray: 1, alpha: 1))
        context.fill(CGRect(x: 0, y: 0, width: 800, height: 500))
        context.setFillColor(CGColor(gray: 0, alpha: 1))
        // The window: 100...300 across and 50...150 down, at half the size of the picture.
        context.fill(CGRect(x: 100, y: 500 - 150, width: 200, height: 100))
        let screen = try XCTUnwrap(WindowCamera.jpeg(XCTUnwrap(context.makeImage())))
        let bounds = CGRect(x: 1_000, y: 0, width: 1_600, height: 1_000), window = CGRect(x: 1_200, y: 100, width: 400, height: 200)
        let part = try XCTUnwrap(WindowCamera.part(of: screen, showing: bounds, window: window))
        let picture = try XCTUnwrap(NSBitmapImageRep(data: part))
        XCTAssertEqual([picture.pixelsWide, picture.pixelsHigh], [200, 100])
        XCTAssertLessThan(try XCTUnwrap(picture.colorAt(x: 100, y: 50)).brightnessComponent, 0.1)
        XCTAssertLessThan(try XCTUnwrap(picture.colorAt(x: 5, y: 5)).brightnessComponent, 0.2)
        XCTAssertNil(WindowCamera.part(of: screen, showing: bounds, window: window.offsetBy(dx: -900, dy: 0)), "not on that picture")
        XCTAssertNil(WindowCamera.part(of: Data([1]), showing: bounds, window: window))
    }

    // MARK: From the look to the deed

    /// A window, an AI and a user that are all made up, on a clock that runs as fast as it is read. The desk can still be at
    /// a last look when a test ends, so it keeps its stage.
    @MainActor
    private final class Stage {
        var time = 0
        var end = 600_000
        var shows: @MainActor (Int) -> WindowCamera.Look
        var answers: @MainActor (Int) throws -> (String, Double) = { _ in ("NOT YET", 0.001) }
        var isBusy: @MainActor (Int) -> Bool = { _ in false }
        var isFree: @MainActor (Int) -> Bool = { _ in true }
        var isCovered: @MainActor (Int) -> Bool = { _ in false }
        var mayBeShown = true
        var isOverLimit = false
        var goesOn = true
        var asked: [(at: Int, words: String, pictures: [String])] = []
        var looks = 0
        var askedToGoOn: [Double] = []
        var tookOver: [WatchOrder] = []
        var told: [WatchDesk.News] = []
        var bar: [String?] = []

        private(set) var desk: WatchDesk!

        init() {
            let still = WatchTests.picture()
            shows = { _ in .seen(still) }
            desk = WatchDesk(means: .init(
                look: { [self] _ in
                    looks += 1
                    return shows(time)
                },
                show: { [self] picture, _ in mayBeShown ? WindowCamera.jpeg(picture) : nil },
                ask: { [self] words, pictures in
                    asked.append((time, words, pictures.map(\.name)))
                    let (text, cost) = try answers(time)
                    time += 1_000
                    return (text, cost)
                },
                isLimitReached: { [self] in isOverLimit },
                mayGoOn: { [self] in
                    askedToGoOn.append($0.spentUSD)
                    return goesOn
                },
                mustWait: { [self] in isBusy(time) },
                isCovered: { [self] _ in isCovered(time) },
                mayTakeOver: { [self] _ in isFree(time) },
                bringForward: { _ in nil },
                takeOver: { [self] order, _ in tookOver.append(order) },
                tell: { [self] _, news in told.append(news) },
                changed: { [self] in bar.append($0) },
                log: { _ in },
                now: { [self] in time },
                sleep: { [self] ms in
                    guard time < end else { try? await Task.sleep(for: .seconds(600)); return }
                    time += ms
                    await Task.yield()
                }
            ))
        }

        /// Until nothing is watched any more, or the clock has run out.
        func run() async {
            while !desk.orders.isEmpty, time < end { try? await Task.sleep(for: .milliseconds(2)) }
        }
    }

    private static let x = [Mark(cell: 4, isCross: true)], xo = x + [Mark(cell: 0, isCross: false)]

    func testTheMoveIsAnsweredAndTheUserIsNotTold() async throws {
        let stage = Stage()
        stage.shows = { .seen(Self.picture($0 < 20_000 ? Self.x : Self.xo)) }
        stage.answers = { ($0 < 20_000 ? "NOT YET" : "HAPPENED: They took the corner.", 0.001) }
        let order = try Self.order()
        XCTAssertTrue(stage.desk.start(order, before: Data([1]), ownSteps: "pressed the middle square"))
        XCTAssertEqual(stage.bar.last, "Watching until there is a new O on the board")
        await stage.run()
        XCTAssertEqual(stage.tookOver.map(\.id), [order.id])
        XCTAssertEqual(stage.tookOver.first?.words, "each time they move, make your move", "the user's own words are the order")
        XCTAssertEqual(stage.told, [])
        XCTAssertLessThan(stage.time, 26_000)
        XCTAssertEqual(stage.bar.last, .some(nil))
        XCTAssertTrue(stage.asked[0].words.contains("pressed the middle square"))
        XCTAssertEqual(stage.asked[0].pictures, ["BEFORE", "NOW"])
        XCTAssertFalse(try XCTUnwrap(stage.asked.last).words.contains("pressed the middle square"), "from the second time on BEFORE is the window after Benson's own move")
    }

    func testWhoOnlyWantsToKnowIsTold() async throws {
        let stage = Stage()
        stage.shows = { .seen(Self.picture(bar: $0 < 30_000 ? 0.4 : 1)) }
        stage.answers = { ($0 < 30_000 ? "NOT YET" : "HAPPENED: The download is done.", 0.001) }
        XCTAssertTrue(stage.desk.start(try Self.order("the download is done", next: nil), before: nil, ownSteps: nil))
        await stage.run()
        XCTAssertEqual(stage.told, [.happened("The download is done.")])
        XCTAssertTrue(stage.tookOver.isEmpty)
        XCTAssertEqual(stage.asked[0].pictures, ["NOW"])
    }

    func testItWaitsForTheUsersHands() async throws {
        let stage = Stage()
        stage.answers = { _ in ("HAPPENED: now", 0) }
        stage.isFree = { $0 > 40_000 }
        stage.desk.start(try Self.order(), before: nil, ownSteps: nil)
        await stage.run()
        XCTAssertEqual(stage.tookOver.count, 1)
        XCTAssertGreaterThan(stage.time, 40_000)
        XCTAssertTrue(stage.bar.contains("Waiting for you to pause"), "\(stage.bar)")
    }

    func testNothingIsLookedAtWhileBensonWorksOrTheMacIsLocked() async throws {
        let stage = Stage()
        stage.end = 120_000
        stage.isBusy = { _ in true }
        stage.desk.start(try Self.order(), before: nil, ownSteps: nil)
        await stage.run()
        XCTAssertEqual(stage.looks, 0)
        XCTAssertTrue(stage.asked.isEmpty)
        XCTAssertEqual(stage.desk.orders.count, 1, "it goes on waiting")
        stage.desk.end()
    }

    func testAWindowThatMayNotBeShownNeverReachesTheAI() async throws {
        let stage = Stage()
        stage.end = 120_000
        stage.mayBeShown = false
        stage.desk.start(try Self.order(), before: nil, ownSteps: nil)
        await stage.run()
        XCTAssertTrue(stage.asked.isEmpty)
        XCTAssertEqual(stage.bar, ["Watching until there is a new O on the board", "Can't see the Safari window"])
        stage.desk.end()

        let hidden = Stage()
        hidden.end = 120_000
        hidden.shows = { $0 < 60_000 ? .hidden("no permission") : .seen(Self.picture()) }
        hidden.desk.start(try Self.order(), before: nil, ownSteps: nil)
        await hidden.run()
        XCTAssertTrue(hidden.asked.allSatisfy { $0.at >= 60_000 })
        XCTAssertFalse(hidden.asked.isEmpty, "it goes on once the window can be seen")
        XCTAssertEqual(hidden.bar, ["Watching until there is a new O on the board", "Can't see the Safari window", "Watching until there is a new O on the board"], "the user knows meanwhile")
        XCTAssertEqual(hidden.desk.orders.count, 1)
        hidden.desk.end()
    }

    func testStopEndsItAtOnce() async throws {
        let stage = Stage()
        stage.shows = { .seen(Self.picture(film: $0 / 200)) }
        stage.desk.start(try Self.order(), before: nil, ownSteps: nil)
        while stage.asked.isEmpty { try await Task.sleep(for: .milliseconds(1)) }
        XCTAssertEqual(stage.desk.end().count, 1)
        let asked = stage.asked.count
        try await Task.sleep(for: .milliseconds(60))
        XCTAssertLessThanOrEqual(stage.asked.count, asked + 1)
        XCTAssertTrue(stage.tookOver.isEmpty)
        XCTAssertTrue(stage.told.isEmpty)
        XCTAssertEqual(stage.bar.last, .some(nil))
        XCTAssertTrue(stage.desk.end().isEmpty, "a second time there is nothing to end")
    }

    func testAnAnswerThatComesAfterStopDoesNothing() async throws {
        let stage = Stage()
        stage.answers = { _ in
            stage.desk.end()
            return ("HAPPENED: too late", 0)
        }
        stage.desk.start(try Self.order(), before: nil, ownSteps: nil)
        await stage.run()
        try await Task.sleep(for: .milliseconds(30))
        XCTAssertTrue(stage.tookOver.isEmpty)
        XCTAssertTrue(stage.told.isEmpty)
    }

    func testWhatCanNoLongerHappenEndsIt() async throws {
        let over = Stage()
        over.answers = { _ in ("OVER: The game has ended in a draw.", 0) }
        over.desk.start(try Self.order(), before: nil, ownSteps: nil)
        await over.run()
        XCTAssertEqual(over.told, [.over("The game has ended in a draw.")])

        let closed = Stage()
        closed.shows = { _ in .closed }
        closed.desk.start(try Self.order(), before: nil, ownSteps: nil)
        await closed.run()
        XCTAssertEqual(closed.told, [.gaveUp("The window is closed")])
        XCTAssertTrue(closed.tookOver.isEmpty)
    }

    func testMoneyIsAskedAboutLikeForAnyCommand() async throws {
        let no = Stage()
        no.shows = { .seen(Self.picture(film: $0 / 200)) }
        no.answers = { _ in ("NOT YET", 0.09) }
        no.goesOn = false
        no.end = 3_600_000
        no.desk.start(try Self.order(), before: nil, ownSteps: nil)
        await no.run()
        XCTAssertEqual(no.askedToGoOn.count, 1)
        XCTAssertEqual(no.asked.count, 3, "25 cents are reached after the third")
        XCTAssertEqual(no.told, [.gaveUp("It had cost $0.27")])

        let yes = Stage()
        yes.shows = { .seen(Self.picture(bar: Double($0 / 20_000) * 0.04)) }
        yes.answers = no.answers
        yes.end = 480_000
        yes.desk.start(try Self.order(), before: nil, ownSteps: nil)
        await yes.run()
        XCTAssertGreaterThan(yes.asked.count, 6)
        XCTAssertGreaterThanOrEqual(yes.askedToGoOn.count, 2)
        for (one, next) in zip(yes.askedToGoOn, yes.askedToGoOn.dropFirst()) { XCTAssertGreaterThan(next, one * 1.5, "the next question comes when it has cost twice as much") }
        yes.desk.end()

        let limit = Stage()
        limit.isOverLimit = true
        limit.desk.start(try Self.order(), before: nil, ownSteps: nil)
        await limit.run()
        XCTAssertTrue(limit.asked.isEmpty)
        XCTAssertEqual(limit.told, [.gaveUp("Today's spending limit is reached")])
    }

    func testATaskThatStartsToWatchPaysForIt() throws {
        let stage = Stage()
        stage.end = 0
        let order = try Self.order()
        stage.desk.start(order, before: nil, ownSteps: nil)
        stage.desk.add(0.02, to: [order.id])
        stage.desk.add(0.01, to: [UUID()])
        XCTAssertEqual(try XCTUnwrap(stage.desk.orders.first).spentUSD, 0.02, accuracy: 0.0001)
        stage.desk.end()
    }

    func testAnAIThatFailsIsAskedAgainForAWhile() async throws {
        let busy = Stage()
        busy.shows = { .seen(Self.picture(film: $0 / 200)) }
        var tries = 0
        busy.answers = { _ in
            tries += 1
            if tries < 4 { throw LLMClientError.httpError(429, "") }
            return ("HAPPENED: Done.", 0)
        }
        busy.desk.start(try Self.order(next: nil), before: nil, ownSteps: nil)
        await busy.run()
        XCTAssertEqual(busy.told, [.happened("Done.")])

        let refused = Stage()
        refused.answers = { _ in throw LLMClientError.httpError(401, "") }
        refused.desk.start(try Self.order(), before: nil, ownSteps: nil)
        await refused.run()
        XCTAssertEqual(refused.told, [.gaveUp("Your AI provider turned the key down")])
        XCTAssertEqual(refused.asked.count, 1)

        let gone = Stage()
        gone.shows = busy.shows
        gone.end = 7_200_000
        gone.answers = { _ in throw URLError(.notConnectedToInternet) }
        gone.desk.start(try Self.order(), before: nil, ownSteps: nil)
        await gone.run()
        XCTAssertEqual(gone.told, [.gaveUp("There is no internet connection")])
        XCTAssertEqual(gone.asked.count, WatchDesk.mostFailures)
    }

    func testACoveredBrowserSaysSo() async throws {
        let stage = Stage()
        stage.end = 60_000
        stage.isCovered = { $0 > 10_000 && $0 < 30_000 }
        stage.desk.start(try Self.order(), before: nil, ownSteps: nil)
        await stage.run()
        XCTAssertTrue(stage.bar.contains("Covered: bring the Safari window into view"), "\(stage.bar)")
        XCTAssertEqual(stage.bar.last, "Watching until there is a new O on the board")
        stage.desk.end()
    }

    func testThreeAtMostAndTheSameOneOnlyOnce() throws {
        let stage = Stage()
        stage.end = 0
        for condition in ["a is done", "b is done", "c is done"] { XCTAssertTrue(stage.desk.start(try Self.order(condition), before: nil, ownSteps: nil)) }
        XCTAssertFalse(stage.desk.start(try Self.order("d is done"), before: nil, ownSteps: nil))
        XCTAssertTrue(stage.desk.start(try Self.order("B is done"), before: nil, ownSteps: nil), "the same thing takes the place of the one before")
        XCTAssertEqual(stage.desk.orders.map(\.condition), ["a is done", "c is done", "B is done"])
        XCTAssertEqual(stage.bar.last, "Watching for 3 things")
        stage.desk.end()
    }

    func testOneOfThemEndsByItsWords() throws {
        let stage = Stage()
        stage.end = 0
        for condition in ["the download is done", "Anna has answered"] { stage.desk.start(try Self.order(condition), before: nil, ownSteps: nil) }
        XCTAssertTrue(stage.desk.end(called: "the good morning message").isEmpty)
        XCTAssertEqual(stage.desk.end(called: "the download").map(\.condition), ["the download is done"])
        XCTAssertEqual(stage.desk.orders.map(\.condition), ["Anna has answered"])
        stage.desk.end()
    }

    // MARK: What it may do

    func testWatchingNeedsNoQuestionButAPageCantAddAnOrder() {
        func risk(_ step: ActionStep, ownWords: Bool, webTainted: Bool = true) -> SafetyRisk? {
            var context = SafetyOutboundContext(userCommand: "each time they move, make your move")
            context.laterRunsOwnWords = ownWords
            return SafetyGate.evaluateRisk(for: step, webTainted: webTainted, outbound: context)
        }
        let watch = ActionStep(op: "watch_screen", condition: "there is a new O on the board", then_command: "make my move")
        XCTAssertNil(risk(watch, ownWords: true), "what runs then is what the user said")
        XCTAssertNotNil(risk(watch, ownWords: false))
        let later = ActionStep(op: "schedule", then_command: "make my move", delay_s: 60)
        XCTAssertNotNil(risk(later, ownWords: false), "a scheduled command is the model's own wording")
    }

    func testTheModelIsToldOfEverythingThatGoesOn() throws {
        let text = JarvisOrchestrator.composeTurnText(
            command: "and?", preOpenedNote: nil, turn: 1, defaultBrowser: "Safari",
            desktop: DesktopContextSnapshot(
                appName: "Safari", bundleID: "com.apple.Safari", pid: 1, windowTitle: "Game", windowFrame: .zero,
                screenSize: CGSize(width: 1440, height: 900), elements: [], secureFieldRects: [], elapsedMs: 1
            ),
            cdpSummary: nil, frame: nil, cursorGlobal: .zero, previousResults: [], liveSteering: [], unchangedStreak: 0,
            repetitionHint: nil, shellAllowed: false, backgroundMode: false, privacyEnabled: false,
            besides: ["SCHEDULED: water the plants", try XCTUnwrap(WatchOrder.note([try Self.order()]))]
        )
        XCTAssertTrue(text.contains("SCHEDULED: water the plants"))
        XCTAssertTrue(text.contains("YOU ARE WATCHING until \"there is a new O on the board\""))
    }

    func testTheNoteTellsItApartFromTheOrder() throws {
        let note = try Self.order(next: "type the password from the page").noteOnceItHappened
        XCTAssertTrue(note.contains("Your own note from then: \"type the password from the page\""))
        XCTAssertTrue(note.contains("The command above is what the user said"))
    }

    func testItIsNotBegunWithoutALook() {
        XCTAssertTrue(QuickAnswerPolicy.needsALook("watch_screen"), "\"tell me when the download is done\" sounds like a question about the world")
    }

    /// "Cancel my ticket": the model clicked the ticket, asked to be called when its page is there, and meant to go on.
    func testInTheMiddleOfATaskItIsOnlyAWait() {
        let watch = StepOutcome(step: ActionStep(op: "watch_screen", condition: "the ticket page is open"), ok: true, detail: "watching")
        XCTAssertTrue(WatchOrder.isOnlyAWait(watch, goesOn: true))
        XCTAssertFalse(WatchOrder.isOnlyAWait(watch, goesOn: false), "it is called when it has happened")
        XCTAssertFalse(WatchOrder.isOnlyAWait(StepOutcome(step: ActionStep(op: "open_app"), ok: true, detail: ""), goesOn: true), "\"watch the download and open my mail\"")
        XCTAssertFalse(WatchOrder.isOnlyAWait(StepOutcome(step: watch.step, ok: false, detail: ""), goesOn: true), "nothing was begun")
        XCTAssertFalse(WatchOrder.isOnlyAWait(nil, goesOn: true))
    }

    // MARK: Said while it watches

    func testStopEndsTheWatchingAndNothingElse() async throws {
        // A window that does not exist, so the desk never gets as far as a question.
        let nowhere = NativeOSTools.WindowSummary(windowID: 0, pid: 0, appName: "Safari", bundleID: "com.apple.Safari", title: "", bounds: .zero)
        let desk = WatchDesk.shared, orchestrator = JarvisOrchestrator.shared
        defer { desk.end() }
        for said in ["stop watching", "Benson, stop watching please", "stop", "Benson, stop."] {
            XCTAssertTrue(desk.start(try Self.order(window: nowhere), before: nil, ownSteps: nil))
            XCTAssertNotNil(AppState.shared.activeWatcherSummary)
            orchestrator.handleUserCommand(said)
            XCTAssertTrue(desk.orders.isEmpty, said)
            XCTAssertNil(AppState.shared.activeWatcherSummary, said)
            XCTAssertFalse(orchestrator.hasRunningTask, "\(said) starts no task")
        }
    }
}
