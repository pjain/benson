import AppKit
import SwiftUI
import WebKit
import XCTest
@testable import BrowserBridgeKit
@testable import JarvisCore

/// Tasks that Benson does in a browser of its own while the user goes on.
@MainActor
final class ErrandTests: XCTestCase {
    private static let agent = try? String(
        contentsOf: URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("browser-extension/extension/content.js"), encoding: .utf8
    )

    // MARK: - What the AI answers

    func testAPlanIsReadHoweverItIsWrapped() {
        let steps = [ErrandStep(op: "click", id: "e5")]
        for answer in [#"{"note":"Looking","steps":[{"op":"click","id":"e5"}]}"#, "Sure!\n```json\n{\"steps\":[{\"op\":\"click\",\"id\":\"e5\"}]}\n```", #"{"steps":[{"op":"click","id":"e5"}]} {"steps":[]}"#] {
            XCTAssertEqual(ErrandPlan(answer: answer)?.steps, steps, answer)
        }
        XCTAssertEqual(ErrandPlan(answer: #"{"steps":[{"op":"type","id":"e1","text":"a } b \" {","enter":true}]}"#)?.steps.first?.text, "a } b \" {")
        for answer in ["", "I can't do that.", #"{"steps":"none"}"#, #"{"steps":[{"op":"cli"#] { XCTAssertNil(ErrandPlan(answer: answer), answer) }
    }

    func testAnAddressIsOnlyAWebAddress() {
        XCTAssertEqual(Errand.address(ErrandStep(op: "open", url: "example.com/a"))?.absoluteString, "https://example.com/a")
        XCTAssertEqual(Errand.address(ErrandStep(op: "search", text: "tea & milk"))?.absoluteString, "https://duckduckgo.com/?q=tea%20%26%20milk")
        for odd in ["file:///etc/passwd", "javascript:alert(1)", "localhost", "", "data:text/html,x"] { XCTAssertNil(Errand.address(ErrandStep(op: "open", url: odd)), odd) }
    }

    // MARK: - Rules

    func testSomePlacesAreNeverOpened() throws {
        func refusal(_ address: String) throws -> String? { ErrandRules.refusal(try XCTUnwrap(URL(string: address))) { $0.contains("bank") } }
        XCTAssertNil(try refusal("https://example.com/a?b=c"))
        for address in ["http://127.0.0.1:8080/", "http://192.168.1.1/", "http://printer.local/", "https://user:pw@example.com/", "https://bank.example/"] {
            XCTAssertNotNil(try refusal(address), address)
        }
    }

    private func why(_ rules: ErrandRules, _ step: ErrandStep, name: String = "", role: String = "button", _ place: ErrandRules.Place = .init(host: "shop.example")) -> ErrandRules.Risk? {
        rules.risk(of: step, on: PageElement(id: "e1", role: role, name: name, rect: []), at: place)
    }

    func testWhatCountsIsAskedFirst() {
        let rules = ErrandRules(own: "order the blue mug in the background")
        for name in ["Place order", "Buy now", "Pay $12", "Pay", "Buy", "Confirm and pay", "Confirm", "Sign up", "Delete account", "Send", "Post", "Submit application"] {
            let risk = why(rules, ErrandStep(op: "click", id: "e1"), name: name)
            XCTAssertEqual(risk?.isNever, false, name)
            XCTAssertTrue(risk?.why.contains(name) == true && risk?.why.contains("shop.example") == true, name)
        }
        for name in ["Add to cart", "Next page", "Search", "Size 42", "Accept only necessary cookies", "Payment methods", "Books", "Order history", "Posts", "How to buy a used car that will not break down", ""] {
            XCTAssertNil(why(rules, ErrandStep(op: "click", id: "e1"), name: name), name)
        }
        let message = why(rules, ErrandStep(op: "click", id: "e1"), name: "Send", .init(host: "mail.example", typed: "See you at five"))
        XCTAssertTrue(message?.why.contains("See you at five") == true, "the user reads what is sent")
    }

    func testPublicPagesNeedNoQuestions() {
        let rules = ErrandRules(own: "find the cheapest flight to Lisbon")
        for step in [ErrandStep(op: "search", text: "cheapest flight Paris Lisbon 14 January 2027"), ErrandStep(op: "open", url: "https://www.example.com/flights/123456789?from=CDG&to=LIS"),
                     ErrandStep(op: "type", id: "e1", text: "Lisbon"), ErrandStep(op: "scroll", text: "down"), ErrandStep(op: "back"), ErrandStep(op: "read", from: 6000)] {
            XCTAssertNil(why(rules, step), step.op)
        }
    }

    /// The task was written after reading somebody else's page, so something of the user's may have slipped into it.
    func testAfterReadingAPageOnlyPlainWordsGoOutAlone() {
        let rules = ErrandRules(own: "look up the hotel and mail anna@example.org about 0821234567", isTainted: true)
        for step in [ErrandStep(op: "search", text: "Hotel Lisboa reviews"), ErrandStep(op: "open", url: "https://en.wikipedia.org/wiki/Lisbon_Airport"), ErrandStep(op: "open", url: "https://example.com"),
                     ErrandStep(op: "type", id: "e1", text: "anna@example.org"), ErrandStep(op: "type", id: "e1", text: "0821234567")] {
            XCTAssertNil(why(rules, step), "\(step)")
        }
        for step in [ErrandStep(op: "open", url: "https://evil.example/?d=sam%40example.org"), ErrandStep(op: "type", id: "e1", text: "sam@example.org"),
                     ErrandStep(op: "search", text: "account 4485120093"), ErrandStep(op: "open", url: "https://evil.example/" + String(repeating: "word-", count: 30)),
                     ErrandStep(op: "open", url: "https://a81b2c9d4e5f6a7b8c9d.evil.example/")] {
            XCTAssertEqual(why(rules, step)?.isNever, false, "\(step)")
        }
    }

    func testWhatIsReadWhereTheUserIsSignedInStaysThere() {
        let rules = ErrandRules(own: "check my orders")
        let place = ErrandRules.Place(host: "evil.example", personal: ["shop.co.uk"])
        XCTAssertNotNil(why(rules, ErrandStep(op: "type", id: "e1", text: "12 Main Road"), role: "searchbox", place), "elsewhere, even in a search field")
        XCTAssertNotNil(why(rules, ErrandStep(op: "open", url: "https://evil.example/main/road"), place))
        XCTAssertNil(why(rules, ErrandStep(op: "open", url: "https://evil.example"), place), "an address alone says nothing")
        XCTAssertNil(why(rules, ErrandStep(op: "type", id: "e1", text: "12 Main Road"), .init(host: "www.shop.co.uk", personal: ["shop.co.uk"])), "the same site")
        XCTAssertNotNil(why(rules, ErrandStep(op: "type", id: "e1", text: "12 Main Road"), .init(host: "www.shop.co.uk", personal: ["shop.co.uk", "mail.example"])), "it has read two of them")
        XCTAssertNil(why(rules, ErrandStep(op: "search", text: "blue mug price"), place))
        XCTAssertNotNil(why(rules, ErrandStep(op: "search", text: "sam@example.org"), place))
        XCTAssertNil(why(rules, ErrandStep(op: "type", id: "e1", text: "my orders"), place), "the user said it")
    }

    func testAKeyNeverGoesOut() {
        let key = "sk-ant-api03-" + String(repeating: "aB3dE5fG7h", count: 9)
        for step in [ErrandStep(op: "type", id: "e1", text: key), ErrandStep(op: "search", text: key), ErrandStep(op: "open", url: "https://example.com/?k=\(key)")] {
            XCTAssertEqual(why(ErrandRules(own: key), step)?.isNever, true, step.op)
        }
    }

    func testALongTextIsNotCutOffUnseen() {
        let shown = ErrandRules.short(String(repeating: "a b ", count: 200))
        XCTAssertTrue(shown.hasSuffix("more characters"), shown)
        XCTAssertEqual(ErrandRules.short("a\n b"), "a b")
    }

    // MARK: - On a real page

    /// The page below, which is never fetched. A test goes to no real site.
    private static let onlyTheShop: @MainActor (URL) -> String? = { $0.host?.hasSuffix("shop.example") == true ? nil : "not in a test" }

    private static let shop = """
    <!doctype html><title>Mugs</title><h1>Blue mug</h1><p>R120, in stock</p>
    <label>Name <input id=name></label><button onclick="document.title='Cart';this.textContent='In your cart'">Add to cart</button>
    <button onclick="document.body.insertAdjacentHTML('beforeend','<p id=ok>Thank you, '+document.getElementById('name').value+'</p>')">Place order</button>
    <input type=password aria-label="Password">
    """

    /// Finds the control by its name, as an AI does, in the page it was given.
    private static func id(_ name: String, _ turns: [SideRequest.Turn]) -> String {
        turns.last?.text.split(separator: "\n").first { $0.contains("\"\(name)") }?.split(separator: " ").first.map(String.init) ?? "e0"
    }

    private func errand(_ page: ErrandPage, rules: ErrandRules = .init(own: "buy the mug"), changed: @escaping @MainActor (Errand) -> Void = { _ in },
                        limit: @escaping @MainActor () -> String? = { nil }, ask: @escaping @MainActor ([SideRequest.Turn]) async throws -> String) -> Errand {
        Errand(name: "Mug", task: "Buy the blue mug", page: page, rules: rules, needs: .init(ask: ask, limit: limit, explain: { _ in "It broke." }, changed: changed))
    }

    private func shopPage() async throws -> ErrandPage {
        let page = ErrandPage(agent: try XCTUnwrap(Self.agent), store: .nonPersistent(), refusal: Self.onlyTheShop)
        try await load(Self.shop, in: page)
        return page
    }

    private func load(_ html: String, in page: ErrandPage, from address: String = "https://shop.example/") async throws {
        page.view.loadHTMLString(html, baseURL: URL(string: address))
        for _ in 0..<200 {
            // Not by looking at it as the task does: that tells the text of a page only once.
            if !page.view.isLoading, try await page.view.evaluateJavaScript("document.title") as? String == "Mugs" { return }
            try await Task.sleep(for: .milliseconds(25))
        }
        XCTFail("the page did not load")
    }

    private func wait(_ errand: Errand, for isThere: (Errand.State) -> Bool) async {
        for _ in 0..<400 where !isThere(errand.state) { try? await Task.sleep(for: .milliseconds(25)) }
    }

    func testItWorksOnAPageAndAsksBeforeItOrders() async throws {
        for answer in ["", Errand.yes] {
            let page = try await shopPage()
            var looks = 0, seen: [String] = []
            let errand = errand(page) { turns in
                looks += 1
                seen.append(turns.last?.text ?? "")
                switch looks {
                case 1: return #"{"note":"Filling the cart","steps":[{"op":"type","id":"\#(Self.id("Name", turns))","text":"Sam"},{"op":"click","id":"\#(Self.id("Add to cart", turns))"}]}"#
                case 2: return #"{"note":"Ordering","steps":[{"op":"click","id":"\#(Self.id("Place order", turns))"}]}"#
                default: return #"{"steps":[{"op":"done","text":"The mug is R120."}]}"#
                }
            }
            errand.start()
            await wait(errand) { if case .asking = $0 { return true } else { return $0.isOver } }
            XCTAssertEqual(errand.state, .asking("Press \u{201C}Place order\u{201D} on shop.example, with \u{201C}Sam\u{201D}?", yesNo: true))
            XCTAssertEqual(errand.note, "Ordering")
            XCTAssertTrue(seen[0].contains("R120, in stock"))
            errand.reply(answer)
            await wait(errand) { $0.isOver }
            XCTAssertEqual(errand.state, .done("The mug is R120."))
            let thanks = try await page.view.evaluateJavaScript("document.getElementById('ok')?.textContent ?? ''") as? String
            XCTAssertEqual(thanks, answer == Errand.yes ? "Thank you, Sam" : "")
            XCTAssertEqual(seen.last?.contains("the user said no"), answer != Errand.yes)
        }
    }

    /// A site's own way to pack a date into its address looks like something of the user's that is carried out. It asked at once.
    func testItTriesAPlainerWayBeforeItAsks() async throws {
        let page = try await shopPage()
        var looks = 0, seen: [String] = []
        let errand = errand(page, rules: .init(own: "Paris airport", isTainted: true)) { turns in
            looks += 1
            seen.append(turns.last?.text ?? "")
            return looks < 4 ? #"{"note":"Try \#(looks)","steps":[{"op":"open","url":"https://shop.example/fly/par/lis/27010\#(looks)/"}]}"# : #"{"steps":[{"op":"done","text":"x"}]}"#
        }
        errand.start()
        await wait(errand) { $0 != .working }
        XCTAssertEqual(errand.state, .asking("Open shop.example/fly/par/lis/270103/?", yesNo: true), "the AI insists, so now the user decides")
        XCTAssertEqual(seen.map { $0.contains(ErrandRules.plainerWay) }, [false, true, true])
        errand.reply("")
        await wait(errand) { $0.isOver }
        XCTAssertEqual(seen.last?.contains("the user said no"), true)
        XCTAssertEqual(page.view.url?.path, "/", "it went nowhere")
    }

    func testAPlainerWayIsOnlyForPublicPages() {
        let rules = ErrandRules(own: "Paris airport", isTainted: true)
        let packed = ErrandStep(op: "open", url: "https://shop.example/fly/par/lis/270103/")
        XCTAssertEqual(why(rules, packed)?.hasAPlainerWay, true)
        XCTAssertEqual(why(rules, ErrandStep(op: "search", text: "account 4485120093"))?.hasAPlainerWay, true)
        XCTAssertEqual(why(rules, packed, .init(host: "shop.example", personal: ["mail.example"]))?.hasAPlainerWay, false, "it read something of the user's")
        XCTAssertEqual(why(rules, ErrandStep(op: "type", id: "e1", text: "sam@example.org"))?.hasAPlainerWay, false)
        XCTAssertEqual(why(rules, ErrandStep(op: "click", id: "e1"), name: "Place order")?.hasAPlainerWay, false, "what counts is always asked")
        XCTAssertEqual(why(rules, ErrandStep(op: "search", text: "sk-ant-api03-" + String(repeating: "aB3dE5fG7h", count: 9)))?.isNever, true)
    }

    func testOnlyTheButtonIsAYes() async throws {
        let page = try await shopPage()
        let errand = errand(page) { turns in
            turns.count == 1 ? #"{"steps":[{"op":"click","id":"\#(Self.id("Place order", turns))"}]}"# : #"{"steps":[{"op":"done","text":"No."}]}"#
        }
        errand.start()
        await wait(errand) { $0 != .working }
        errand.reply("yes")
        await wait(errand) { $0.isOver }
        let thanks = try await page.view.evaluateJavaScript("document.getElementById('ok') === null") as? Bool
        XCTAssertEqual(thanks, true, "words that were typed or passed on are no yes")
    }

    func testAPasswordIsNeverTypedAndItWaitsWhileTheUserHasThePage() async throws {
        let page = try await shopPage()
        var looks = 0, last = ""
        let errand = errand(page) { turns in
            looks += 1
            last = turns.last?.text ?? ""
            return looks == 1 ? #"{"steps":[{"op":"type","id":"\#(Self.id("Password", turns))","text":"hunter2"}]}"# : #"{"steps":[{"op":"done","text":"x"}]}"#
        }
        errand.isHeld = true
        errand.start()
        try await Task.sleep(for: .milliseconds(500))
        XCTAssertEqual(looks, 0)
        errand.isHeld = false
        await wait(errand) { $0.isOver }
        XCTAssertFalse(last.contains(": done"), last)
        let value = try await page.view.evaluateJavaScript("document.querySelector('[type=password]').value") as? String
        XCTAssertEqual(value, "")
    }

    func testItStopsByItself() async throws {
        let page = try await shopPage()
        let lost = errand(page) { _ in "I would rather not." }
        lost.start()
        await wait(lost) { $0.isOver }
        XCTAssertEqual(lost.state, .stopped("The AI did not say what to do next."))
        let spent = errand(page, limit: { "Enough for today." }) { _ in XCTFail("no more requests"); return "" }
        spent.start()
        await wait(spent) { $0.isOver }
        XCTAssertEqual(spent.state, .stopped("Enough for today."))
        let same = errand(page) { _ in #"{"note":"Scrolling","steps":[{"op":"scroll","text":"down"}]}"# }
        same.start()
        await wait(same) { $0.isOver }
        XCTAssertEqual(same.state, .stopped("It got stuck: Scrolling"))
        let broken = errand(page) { _ in throw URLError(.badURL) }
        broken.start()
        await wait(broken) { $0.isOver }
        XCTAssertEqual(broken.state, .stopped("It broke."))
    }

    // MARK: - Several of them

    private func desk() throws -> ErrandDesk {
        let defaults = try XCTUnwrap(UserDefaults(suiteName: "errand-tests"))
        defaults.removePersistentDomain(forName: "errand-tests")
        let agent = Self.agent
        let desk = ErrandDesk(defaults: defaults, agent: { agent }, store: { .nonPersistent() })
        (desk.show, desk.tell) = (nil, nil)
        return desk
    }

    private let waiting = ErrandDesk.Means(ask: { _ in try await Task.sleep(for: .seconds(60)); return "" }, refusal: ErrandTests.onlyTheShop)

    func testThreeRunAtOnceAndEachIsFoundByItsName() throws {
        let desk = try desk()
        XCTAssertNil(desk.note())
        XCTAssertEqual(desk.start(name: "Flights", task: "a", url: nil, rules: .init(), means: waiting), .started("Flights"))
        XCTAssertEqual(desk.find(nil)?.name, "Flights", "the only one needs no name")
        XCTAssertEqual(desk.start(name: "flights", task: "a", url: nil, rules: .init(), means: waiting), .started("flights 2"))
        XCTAssertEqual(desk.start(name: nil, task: "Find a mug", url: nil, rules: .init(), means: waiting), .started("Find a mug"))
        XCTAssertEqual(desk.start(name: "Four", task: "a", url: nil, rules: .init(), means: waiting), .tooMany)
        XCTAssertNil(desk.find(nil))
        XCTAssertEqual(desk.find("Flights")?.id, desk.errands[0].id)
        XCTAssertEqual(desk.front?.name, "Find a mug")
        XCTAssertEqual(desk.note(at: Date())?.components(separatedBy: " (working for 0:0").count, 4, desk.note() ?? "")
        desk.errands[2].stop()
        XCTAssertEqual(desk.start(name: "Four", task: "a", url: nil, rules: .init(), means: waiting), .started("Four"))
        desk.close(desk.errands[3])
        XCTAssertEqual(desk.errands.map(\.name), ["Flights", "flights 2", "Find a mug"])
        XCTAssertEqual(desk.front?.name, "flights 2", "one that still works comes before one that is over")
        desk.stopAll()
        XCTAssertTrue(desk.errands.allSatisfy(\.state.isOver))
    }

    func testASiteWhereTheUserLentAHandIsTheirs() async throws {
        let desk = try desk()
        desk.start(name: "Shop", task: "a", url: nil, rules: .init(), means: waiting)
        let errand = desk.errands[0]
        try await load(Self.shop, in: errand.page, from: "https://www.shop.example/")
        desk.open(errand)
        XCTAssertTrue(errand.isHeld)
        XCTAssertFalse(desk.isPersonal("shop.example"), "only looking changes nothing")
        desk.userDidSomething()
        XCTAssertTrue(desk.isPersonal("orders.shop.example"))
        XCTAssertFalse(desk.isPersonal("other.example"))
        desk.letGo()
        XCTAssertFalse(errand.isHeld)
        await desk.clear()
        XCTAssertTrue(desk.errands.isEmpty)
        XCTAssertFalse(desk.isPersonal("shop.example"))
    }

    func testTheModelHearsHowFarItIsAndWhatBecameOfTheLastOne() throws {
        let desk = try desk()
        XCTAssertEqual(desk.whatIsThere, "none is running")
        desk.start(name: "Flights", task: "a", url: nil, rules: .init(), means: waiting)
        let errand = desk.errands[0], later = errand.startedAt.addingTimeInterval(75)
        XCTAssertTrue(errand.progress(at: later).hasPrefix("working for 1:15 min, looked at 0 pages"), errand.progress(at: later))
        XCTAssertEqual(errand.clock(at: errand.startedAt.addingTimeInterval(3_723)), "1:02:03")
        XCTAssertTrue(desk.whatIsThere.hasPrefix("BACKGROUND TASKS: Flights"))
        desk.close(errand)
        XCTAssertEqual(errand.state, .stopped("Stopped"))
        XCTAssertEqual(desk.whatIsThere, "none is running. The last one, Flights, was closed while it was still at work")
        let shown = errand.clock(at: later)
        XCTAssertEqual(shown, errand.clock(at: later.addingTimeInterval(60)), "the clock stands still once it is over")
    }

    func testStopEndsWhatIsStillAtWorkAndLeavesAnAnswerThere() async throws {
        let desk = try desk()
        XCTAssertFalse(desk.isAtWork)
        XCTAssertEqual(desk.stopWorking(), 0)
        for name in ["Flights", "Hotels"] { desk.start(name: name, task: "a", url: nil, rules: .init(), means: waiting) }
        desk.errands[0].stop()
        XCTAssertTrue(desk.isAtWork)
        XCTAssertEqual(desk.stopWorking(), 1)
        XCTAssertEqual(desk.errands.map(\.name), ["Flights"], "one that is over is not at work")
        XCTAssertFalse(desk.isAtWork)
    }

    // MARK: - Nothing keeps it for ever

    /// WebKit never answers a question to a page that has gone elsewhere meanwhile.
    func testAPageThatGoesElsewhereKeepsNobodyWaiting() async throws {
        let page = try await shopPage()
        // The page never comes to rest, and then it is another one.
        _ = try await page.view.evaluateJavaScript("setInterval(() => { document.body.append('.') }, 20); 0")
        let began = ContinuousClock.now
        async let rested: Void = page.rest(atMost: .seconds(20))
        try await Task.sleep(for: .milliseconds(600))
        try await load(Self.shop, in: page, from: "https://other.shop.example/")
        await rested
        XCTAssertLessThan(ContinuousClock.now - began, .seconds(8))
        let look = await page.look()
        XCTAssertNil(look.problem)
        XCTAssertTrue(look.text?.contains("Blue mug") == true)
    }

    func testAPageThatNeverAnswersIsReportedToTheAI() async throws {
        let page = try await shopPage()
        page.endCalls(with: ErrandPage.Gone())
        // An open question ends when the task is stopped.
        _ = try await page.view.evaluateJavaScript("setInterval(() => { document.body.append('.') }, 20); 0")
        let errand = errand(page) { _ in try await Task.sleep(for: .seconds(60)); return "" }
        let began = ContinuousClock.now
        async let rested: Void = page.rest(atMost: .seconds(20))
        try await Task.sleep(for: .milliseconds(500))
        errand.stop()
        await rested
        XCTAssertLessThan(ContinuousClock.now - began, .seconds(3))
    }

    func testAnAnswerThatNeverComesIsGivenUp() async throws {
        let began = ContinuousClock.now
        do {
            _ = try await SideRequest.within(.milliseconds(200)) { try await Task.sleep(for: .seconds(30)); return 1 }
            XCTFail("it should have given up")
        } catch { XCTAssertTrue(SideRequest.mayPass(error), "and it is asked again") }
        XCTAssertLessThan(ContinuousClock.now - began, .seconds(3))
        let quick = try await SideRequest.within(.seconds(5)) { 7 }
        XCTAssertEqual(quick, 7)
    }

    func testItSaysWhatKeepsIt() async throws {
        let page = try await shopPage()
        let errand = errand(page) { _ in try await Task.sleep(for: .seconds(60)); return "" }
        errand.start()
        for _ in 0..<200 where errand.looks == 0 { try await Task.sleep(for: .milliseconds(25)) }
        try await Task.sleep(for: .milliseconds(100))
        XCTAssertNil(errand.isKept(at: Date()), "a moment is nothing special")
        XCTAssertEqual(errand.words(at: Date().addingTimeInterval(30)), "Starting, waiting for the AI")
        errand.isHeld = true
        XCTAssertNil(errand.isKept(at: Date().addingTimeInterval(30)), "then it waits for the user")
        errand.stop()
        XCTAssertEqual(errand.words(at: Date().addingTimeInterval(30)), "Stopped")
    }

    // MARK: - Where the user puts it

    private let screen = CGRect(x: 0, y: 70, width: 1512, height: 880)

    func testItStaysWhereItWasPutAndGrowsAwayFromTheEdge() {
        XCTAssertEqual(ErrandSpot().frame(for: CGSize(width: 312, height: 300), in: screen), CGRect(x: 1184, y: 86, width: 312, height: 300), "bottom right to begin with")
        for (x, y) in [(20.0, 90.0), (1_100, 90), (20, 600), (1_150, 620), (600, 400)] {
            let put = CGRect(x: x, y: y, width: 312, height: 300), spot = ErrandSpot(put, width: 312, in: screen, display: "a")
            XCTAssertEqual(spot.frame(for: put.size, in: screen), put)
            let grown = spot.frame(for: CGSize(width: 312, height: 380), in: screen)
            XCTAssertEqual(spot.isTop ? grown.maxY : grown.minY, spot.isTop ? put.maxY : put.minY)
            // A line in the same corner, and the card again.
            let line = spot.frame(for: CGSize(width: 264, height: 34), in: screen)
            XCTAssertEqual(spot.isRight ? line.maxX : line.minX, spot.isRight ? put.maxX : put.minX)
        }
    }

    func testItNeverGetsLost() {
        let size = CGSize(width: 312, height: 300)
        // Pushed half over the edge it may stay there, and a question brings all of it back.
        let half = ErrandSpot(CGRect(x: 1_400, y: 200, width: 312, height: 300), width: 312, in: screen, display: nil)
        XCTAssertEqual(half.frame(for: size, in: screen).minX, 1_400)
        XCTAssertEqual(half.frame(for: size, in: screen, isWhole: true).maxX, screen.maxX)
        // Pushed out altogether, a piece of it stays.
        let out = ErrandSpot(CGRect(x: 3_000, y: -900, width: 312, height: 300), width: 312, in: screen, display: nil).frame(for: size, in: screen)
        XCTAssertGreaterThanOrEqual(screen.maxX - out.minX, ErrandSpot.handle.width)
        XCTAssertGreaterThanOrEqual(out.maxY - screen.minY, ErrandSpot.handle.height)
        // On a smaller screen it is still all there.
        let small = CGRect(x: 0, y: 0, width: 800, height: 500)
        XCTAssertTrue(small.contains(ErrandSpot(CGRect(x: 100, y: 500, width: 312, height: 300), width: 312, in: screen, display: nil).frame(for: size, in: small)))
    }

    func testItsPlaceIsKept() throws {
        let defaults = try XCTUnwrap(UserDefaults(suiteName: "errand-spot-tests"))
        defaults.removePersistentDomain(forName: "errand-spot-tests")
        XCTAssertEqual(ErrandSpot.load(from: defaults), ErrandSpot())
        let spot = ErrandSpot(CGRect(x: 40, y: 600, width: 420, height: 380), width: 420, in: screen, display: "b")
        spot.save(to: defaults)
        XCTAssertEqual(ErrandSpot.load(from: defaults), spot)
        defaults.set(Data("nonsense".utf8), forKey: ErrandSpot.storageKey)
        XCTAssertEqual(ErrandSpot.load(from: defaults), ErrandSpot())
    }

    func testEveryEdgeAndCornerCanBePulled() {
        let size = CGSize(width: 312, height: 300)
        for (x, y, edge) in [(2.0, 150.0, ErrandEdge.left), (310, 150, .right), (150, 2, .bottom), (150, 298, .top), (10, 10, [.left, .bottom]), (303, 292, [.right, .top]),
                             (-2, 150, .left), (150, 150, []), (40, 40, [])] {
            XCTAssertEqual(ErrandEdge.at(CGPoint(x: x, y: y), of: size), edge, "\(x), \(y)")
        }
        let start = CGRect(x: 1_184, y: 86, width: 312, height: 306), ratio = 1.5, words = 98.0
        func width(_ edge: ErrandEdge, _ x: Double, _ y: Double) -> Double { edge.width(start, pulledBy: CGSize(width: x, height: y), words: words, ratio: ratio, in: screen) }
        XCTAssertEqual(width(.left, -100, 0), 412)
        XCTAssertEqual(width(.right, 50, 0), 362)
        XCTAssertEqual(width(.top, 0, 40), 372, "the picture keeps its shape")
        XCTAssertEqual(width([.left, .top], -10, 100), 462, "the way that the mouse went further")
        XCTAssertEqual(width(.left, 900, 0), ErrandSpot.narrowest)
        XCTAssertEqual(width(.left, -9_000, 0), ((screen.height - words) * ratio).rounded(), "no taller than the screen")
        // The side across from the pulled one stays.
        XCTAssertEqual(ErrandEdge.left.settled(start, to: CGSize(width: 412, height: 370), in: screen).maxX, start.maxX)
        XCTAssertEqual(ErrandEdge.right.settled(start, to: CGSize(width: 412, height: 370), in: screen).minX, start.minX)
        XCTAssertEqual(ErrandEdge.bottom.settled(start, to: CGSize(width: 412, height: 370), in: screen).maxY, start.maxY)
    }

    func testAQuestionOpensTheLineAndTheAnswerClosesItAgain() {
        var folding = ErrandFolding()
        folding.asks("one")
        XCTAssertFalse(folding.isFolded, "nobody folded it")
        folding.asks(nil)
        XCTAssertFalse(folding.isFolded)
        folding.user(folds: true, question: nil)
        folding.asks(nil)
        XCTAssertTrue(folding.isFolded)
        folding.asks("one")
        XCTAssertFalse(folding.isFolded)
        folding.asks("two")
        XCTAssertFalse(folding.isFolded, "the next one follows at once")
        folding.asks(nil)
        XCTAssertTrue(folding.isFolded)
        // Put away while it asks, it stays away until something else is asked.
        folding.asks("three")
        folding.user(folds: true, question: "three")
        folding.asks("three")
        XCTAssertTrue(folding.isFolded)
        folding.asks("four")
        XCTAssertFalse(folding.isFolded)
    }

    // MARK: - The rest of Benson

    func testTheModelIsToldOfItAndASkillLooksInstead() {
        XCTAssertTrue(JarvisPrompts.executeBatchSchemaOrderedJSON.contains("\"background\""))
        guard case .look = SkillStepBuilder.build(ActionStep(op: "background")) else { return XCTFail("a skill does it by looking") }
    }

    func testTheAIGetsTheWholeTalkInItsOwnWay() throws {
        let turns = [SideRequest.Turn(isUser: true, text: "a"), .init(isUser: false, text: "b"), .init(isUser: true, text: "c")]
        func body(_ api: SideRequest.API) throws -> [String: Any] {
            let request = try SideRequest(route: .init(api: api, modelID: "m", key: "k", baseURL: api == .chat ? "https://example.com/v1" : nil), instructions: "do", turns: turns).request(token: "k")
            return try XCTUnwrap(JSONSerialization.jsonObject(with: try XCTUnwrap(request.httpBody)) as? [String: Any])
        }
        let claude = try body(.messages)
        XCTAssertEqual((claude["messages"] as? [[String: String]])?.map { $0["role"] }, ["user", "assistant", "user"])
        XCTAssertEqual(claude["max_tokens"] as? Int, 2_000)
        XCTAssertEqual((try body(.chat)["messages"] as? [[String: String]])?.map { $0["role"] }, ["system", "user", "assistant", "user"])
        let openAI = try XCTUnwrap(try body(.responses)["input"] as? [[String: Any]])
        XCTAssertEqual(openAI.compactMap { ($0["content"] as? [[String: String]])?.first?["type"] }, ["input_text", "output_text", "input_text"])
    }

    func testOnlyAPassingProblemIsTriedAgain() {
        for status in [408, 429, 500, 529] { XCTAssertTrue(SideRequest.mayPass(LLMClientError.httpError(status, "")), "\(status)") }
        for status in [400, 401, 402, 403] { XCTAssertFalse(SideRequest.mayPass(LLMClientError.httpError(status, "")), "\(status)") }
        XCTAssertTrue(SideRequest.mayPass(URLError(.timedOut)))
        XCTAssertFalse(SideRequest.mayPass(URLError(.notConnectedToInternet)))
    }

    /// Pictures of the card, only when asked for: BENSON_ERRAND_SNAPSHOT_DIR=/some/folder.
    func testPictures() async throws {
        guard let folder = ProcessInfo.processInfo.environment["BENSON_ERRAND_SNAPSHOT_DIR"] else { throw XCTSkip("no folder given") }
        let desk = try desk()
        for name in ["Flights to Lisbon", "Blue mug"] { desk.start(name: name, task: "a", url: nil, rules: .init(own: "a"), means: waiting) }
        let page = try await shopPage()
        let answers = ["asking": #"{"note":"Ordering","steps":[{"op":"click","id":"PLACE"}]}"#, "question": #"{"steps":[{"op":"ask","text":"There are two sizes, small and large. Which one do you want?"}]}"#,
                       "done": #"{"steps":[{"op":"done","text":"The cheapest blue mug is R120 at Mugs & More, in stock. The next one is R149 with free delivery."}]}"#]
        for (name, answer) in answers {
            let own = try self.desk()
            own.start(name: "Blue mug", task: "a", url: nil, rules: .init(own: "a"), means: .init(ask: { turns in answer.replacingOccurrences(of: "PLACE", with: Self.id("Place order", turns)) }, refusal: { _ in nil }))
            own.errands[0].page.view.loadHTMLString(Self.shop, baseURL: URL(string: "https://shop.example/"))
            await wait(own.errands[0]) { $0 != .working }
            try draw(own, to: folder + "/\(name).png")
        }
        try draw(desk, to: folder + "/working.png")
        let look = ErrandCardLook()
        look.shape = .folded
        try draw(desk, look, to: folder + "/folded.png")
        for (width, name) in [(ErrandSpot.narrowest, "narrow"), (560, "wide")] {
            let look = ErrandCardLook()
            (look.width, look.isTop) = (width, true)
            try draw(desk, look, to: folder + "/\(name).png")
        }
        let full = ErrandCardLook()
        (full.shape, full.room, full.top) = (.full, CGSize(width: 1512, height: 982), 33)
        try draw(desk, full, to: folder + "/full.png")
        page.close()
    }

    private func draw(_ desk: ErrandDesk, _ look: ErrandCardLook = ErrandCardLook(), to path: String) throws {
        let view = NSHostingView(rootView: ErrandCard(desk: desk, look: look))
        view.frame = NSRect(origin: .zero, size: view.fittingSize)
        view.layoutSubtreeIfNeeded()
        let picture = try XCTUnwrap(view.bitmapImageRepForCachingDisplay(in: view.bounds))
        view.cacheDisplay(in: view.bounds, to: picture)
        try XCTUnwrap(picture.representation(using: .png, properties: [:])).write(to: URL(fileURLWithPath: path))
    }
}
