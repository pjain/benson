import BrowserBridgeKit
import Foundation
import WebKit

/// One task on websites that Benson does beside the user, in `ErrandPage`, with a conversation of its own with the AI. The
/// user's screen, pointer and keyboard are never touched.
@MainActor
final class Errand: ObservableObject, Identifiable {
    enum State: Equatable {
        case working
        /// Waits for the user. `yesNo`: a step that needs their yes, otherwise a question of the AI's.
        case asking(String, yesNo: Bool)
        case done(String)
        case stopped(String)

        var isOver: Bool {
            switch self {
            case .done, .stopped: return true
            case .working, .asking: return false
            }
        }
    }

    /// What the errand needs from the rest of Benson.
    struct Needs {
        /// One answer of the AI's, for the turns so far.
        var ask: @MainActor (_ turns: [SideRequest.Turn]) async throws -> String
        /// True for a site where the user signed in or helped, so what it shows is theirs.
        var isPersonal: @MainActor (_ host: String) -> Bool = { _ in false }
        /// Says why no more may be spent, or nil.
        var limit: @MainActor () -> String? = { nil }
        var explain: @MainActor (any Error) -> String = { $0.localizedDescription }
        var log: @MainActor (String) -> Void = { _ in }
        /// It is over, or it asks something.
        var changed: @MainActor (Errand) -> Void = { _ in }
    }

    /// What it waits for at this moment.
    enum Wait: String { case page = "the page", ai = "the AI" }

    static let maxTurns = 40
    /// Doing the same three times over helps nobody.
    static let maxRepeats = 3

    let id = UUID()
    /// What the user calls it.
    let name: String
    let task: String
    let rules: ErrandRules
    let page: ErrandPage
    @Published private(set) var state = State.working {
        didSet {
            guard state != oldValue else { return }
            if state.isOver { endedAt = Date() }
            needs.changed(self)
        }
    }
    let startedAt = Date()
    private(set) var endedAt: Date?
    /// How often it has looked at a page.
    private(set) var looks = 0
    private var wait: (for: Wait, since: Date)?
    @Published private(set) var note = "Starting"
    /// The user has the page in hand, so the next step waits.
    @Published var isHeld = false
    private let needs: Needs
    private var turns: [SideRequest.Turn] = []
    private var work: Task<Void, Never>?
    private var answer: CheckedContinuation<String?, Never>?
    /// Where it is now, and what it has seen on the way there.
    private var place = ErrandRules.Place()
    /// How often it was told to do without a packed address or search. It asks the user when that is no way.
    private var timesSentAnotherWay = 0

    init(name: String, task: String, page: ErrandPage, rules: ErrandRules, needs: Needs) {
        (self.name, self.task, self.page, self.rules, self.needs) = (name, task, page, rules, needs)
    }

    func start(at url: URL? = nil) {
        guard work == nil else { return }
        work = Task { [weak self] in await self?.run(from: url) }
    }

    func stop(_ why: String = "Stopped") {
        guard !state.isOver else { return }
        state = .stopped(why)
        work?.cancel()
        answer?.resume(returning: nil)
        answer = nil
        page.endCalls(with: CancellationError())
        page.view.stopLoading()
    }

    /// The user's answer to what it asks. False when it asks nothing.
    @discardableResult
    func reply(_ words: String) -> Bool {
        guard case .asking = state, let answer else { return false }
        self.answer = nil
        state = .working
        answer.resume(returning: words)
        return true
    }

    // MARK: - Turn after turn

    private func run(from url: URL?) async {
        var results: [String] = []
        waits(for: .page)
        if let url {
            do { try await page.open(url) } catch { results.append("open \(url.absoluteString): \(ErrandPage.explain(error))") }
        }
        var before: [ErrandStep] = [], repeats = 0, readFrom = 0, oddAnswers = 0
        for _ in 0..<Self.maxTurns {
            guard !Task.isCancelled else { return }
            await untilLetGo()
            if let why = needs.limit() { return stop(why) }
            waits(for: .page)
            let look = await page.look(textFrom: readFrom)
            guard !Task.isCancelled else { return }
            looks += 1
            if let host = page.view.url?.host {
                place.host = host
                if needs.isPersonal(host) { place.personal.insert(ErrandRules.site(host)) }
            }
            place.title = look.snapshot?.title ?? ""
            readFrom = 0
            tell(ErrandPlan.describe(look, results: results + page.takeEvents()))
            let answer: String
            waits(for: .ai)
            let asked = Date()
            do { answer = try await needs.ask(turns) } catch {
                guard !Task.isCancelled else { return }
                return stop(needs.explain(error))
            }
            guard !Task.isCancelled else { return }
            waits(for: .page)
            guard let plan = ErrandPlan(answer: answer), !plan.steps.isEmpty else {
                oddAnswers += 1
                guard oddAnswers < Self.maxRepeats else { return stop("The AI did not say what to do next.") }
                results = ["Your answer could not be read. Answer with one JSON object that has steps."]
                continue
            }
            needs.log("Background task, look \(looks) at \(place.host.isEmpty ? "no page yet" : place.host): the AI took \(String(format: "%.1f", Date().timeIntervalSince(asked))) s, now \(plan.steps.map(\.op).joined(separator: ", "))")
            turns.append(SideRequest.Turn(isUser: false, text: String(answer.prefix(4_000))))
            if let note = plan.note?.trimmingCharacters(in: .whitespacesAndNewlines), !note.isEmpty { self.note = String(note.prefix(60)) }
            repeats = plan.steps == before ? repeats + 1 : 0
            before = plan.steps
            results = repeats >= Self.maxRepeats - 1 ? ["You have done the same \(repeats + 1) times. Try another way, or ask the user."] : []
            guard repeats <= Self.maxRepeats else { return stop("It got stuck: \(note)") }
            for step in plan.steps {
                guard !Task.isCancelled else { return }
                if step.op == "done" {
                    needs.log("Background task done after \(looks) looks and \(clock(at: Date()))")
                    state = .done(step.text?.trimmingCharacters(in: .whitespacesAndNewlines) ?? "Done")
                    return
                }
                if step.op == "read" { readFrom = max(0, step.from ?? 0) }
                await untilLetGo()
                let (said, goesOn) = await perform(step, look)
                results.append(said)
                if !goesOn { break }
            }
        }
        stop("It took too many steps.")
    }

    private func waits(for what: Wait) { wait = (what, Date()) }

    /// How long it has been at it: "0:42".
    func clock(at now: Date) -> String {
        let seconds = max(0, Int((endedAt ?? now).timeIntervalSince(startedAt)))
        return seconds < 3_600 ? String(format: "%d:%02d", seconds / 60, seconds % 60) : String(format: "%d:%02d:%02d", seconds / 3_600, seconds / 60 % 60, seconds % 60)
    }

    /// What has kept it for longer than usual, and for how many seconds.
    func isKept(at now: Date) -> (by: Wait, seconds: Int)? {
        guard state == .working, !isHeld, let wait, now.timeIntervalSince(wait.since) >= 8 else { return nil }
        return (wait.for, Int(now.timeIntervalSince(wait.since)))
    }

    private func untilLetGo() async {
        while isHeld, !Task.isCancelled { try? await Task.sleep(for: .milliseconds(200)) }
    }

    /// Only the last page stays whole, or a long errand would send every page again and again.
    private func tell(_ page: String) {
        if turns.isEmpty { turns.append(SideRequest.Turn(isUser: true, text: "THE TASK: \(task)\n\nToday is \(Date().formatted(date: .complete, time: .shortened)).\n\n\(page)")) } else {
            for index in turns.indices.dropFirst() where turns[index].isUser {
                turns[index].text = String(turns[index].text.components(separatedBy: "\n\nCONTROLS IN VIEW:")[0].prefix(1_500))
            }
            if let cut = turns[0].text.range(of: "\n\nCONTROLS IN VIEW:") { turns[0].text = String(turns[0].text[..<cut.lowerBound]) }
            turns.append(SideRequest.Turn(isUser: true, text: page))
        }
    }

    // MARK: - One step

    /// What it did, for the AI, and whether the next step of the same plan may follow.
    private func perform(_ step: ErrandStep, _ look: ErrandLook) async -> (said: String, goesOn: Bool) {
        let label = [step.op, step.id, step.op == "type" ? nil : (step.url ?? step.text).map { String($0.prefix(80)) }].compactMap { $0 }.joined(separator: " ")
        let element = step.id.flatMap { id in look.snapshot?.elements.first { $0.id == id } }
        do {
            if ErrandStep.needsElement.contains(step.op), element == nil { return ("\(label): there is no such control in view", false) }
            if step.op != "ask", let refused = await mayDo(step, element) { return ("\(label): \(refused)", false) }
            let document = look.snapshot?.docId ?? "", id = step.id ?? ""
            switch step.op {
            case "open", "search":
                guard let url = Self.address(step) else { return ("\(label): that is no web address", false) }
                place.typed = ""
                try await page.open(url)
                return ("\(label): done", false)
            case "click":
                let was = page.view.url
                try await page.click(id, in: document)
                await page.rest()
                let isElsewhere = page.view.url != was
                if isElsewhere { place.typed = "" }
                return ("\(label) \"\(element?.name.prefix(60) ?? "")\": done", !isElsewhere)
            case "type":
                let text = step.text ?? ""
                try await page.type(text, into: id, in: document)
                place.typed = text
                guard step.enter == true else { return ("\(label): done", true) }
                let sends = await page.whatEnterPresses()
                if !sends.isSearch, let refused = await mayDo(ErrandStep(op: "click", id: id), PageElement(id: id, role: "button", name: sends.label.isEmpty ? "Submit" : sends.label, rect: [])) {
                    return ("\(label): typed, but not sent off: \(refused)", false)
                }
                await page.enter()
                await page.rest()
                place.typed = ""
                return ("\(label): done, and sent off", false)
            case "choose":
                try await page.choose(step.text ?? "", in: id, of: document)
                await page.rest(atMost: .seconds(3))
                return ("\(label): done", true)
            case "scroll":
                try await page.scroll(up: step.text?.lowercased() == "up")
                await page.rest(atMost: .seconds(2))
                return ("\(label): done", false)
            case "read": return ("\(label): below", false)
            case "back":
                await page.back()
                return ("back: done", false)
            case "wait":
                try await Task.sleep(for: .seconds(2))
                await page.rest()
                return ("wait: done", false)
            case "ask":
                guard let words = await ask(step.text ?? "How should I go on?", yesNo: false) else { return ("ask: no answer", false) }
                return ("THE USER ANSWERS: \(words.isEmpty ? "go on" : words)", false)
            default: return ("\(label): there is no such step", false)
            }
        } catch {
            return ("\(label): did not work: \(ErrandPage.explain(error))", false)
        }
    }

    /// Nil when it may, else what the AI is told.
    private func mayDo(_ step: ErrandStep, _ element: PageElement?) async -> String? {
        guard let risk = rules.risk(of: step, on: element, at: place) else { return nil }
        if risk.isNever { return "not allowed: \(risk.why)" }
        if risk.hasAPlainerWay, timesSentAnotherWay < 2 {
            timesSentAnotherWay += 1
            return ErrandRules.plainerWay
        }
        guard let words = await ask(risk.why, yesNo: true) else { return "the user stopped it" }
        return words == Self.yes ? nil : "the user said no\(words.isEmpty ? "" : ": \(words)")"
    }

    /// Only the button says this. Nothing that is spoken or typed can be mistaken for it.
    static let yes = "\u{2713}"

    private func ask(_ question: String, yesNo: Bool) async -> String? {
        guard !Task.isCancelled, !state.isOver else { return nil }
        return await withCheckedContinuation { continuation in
            answer = continuation
            state = .asking(question, yesNo: yesNo)
        }
    }

    nonisolated static func address(_ step: ErrandStep) -> URL? {
        if step.op == "search" {
            var search = URLComponents(string: "https://duckduckgo.com/")
            search?.queryItems = [URLQueryItem(name: "q", value: step.text ?? "")]
            return search?.url
        }
        let raw = (step.url ?? step.text ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        guard let url = URL(string: raw.contains("://") ? raw : "https://\(raw)"), ["http", "https"].contains(url.scheme?.lowercased() ?? ""), url.host?.contains(".") == true || url.host == "127.0.0.1" else { return nil }
        return url
    }
}
