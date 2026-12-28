import AppKit
import BrowserBridgeKit
import WebKit

/// The browser that Benson has to itself. It keeps its own cookies, apart from the user's browser: it is signed in only
/// where the user signed in here, so a page that tricks the AI finds nothing of theirs. Pages are read and pressed by the
/// page agent of the browser extension (`page-agent.js`), out of the page's own reach, and never with the user's mouse.
@MainActor
final class ErrandPage: NSObject, WKNavigationDelegate, WKUIDelegate {
    /// A page is laid out for this size, however small it is shown.
    static let size = NSSize(width: 1180, height: 780)
    private static let world = WKContentWorld.world(name: "benson")
    /// Its cookies, on disk.
    static let storeID = UUID(uuidString: "6E1B6E0C-6B1C-4C0B-9A53-0B9C8D1E7F20")!

    enum Refusal: Error, Equatable {
        case said(String)
        var text: String { if case .said(let text) = self { return text } else { return "" } }
    }

    /// The agent answers the browser extension's messages. Here it gets them straight from Benson. `enter` is the Return key in
    /// the field that has the cursor, and `sends` says beforehand what that would press.
    private static let shim = """
    globalThis.chrome = { runtime: { id: "benson", onMessage: { addListener: f => { globalThis.__bensonListener = f; }, removeListener: () => {} } } };
    globalThis.__bensonField = () => { let el = document.activeElement; while (el?.shadowRoot?.activeElement) el = el.shadowRoot.activeElement; return el; };
    globalThis.__bensonButton = form => [...form.elements].find(b => !b.disabled && (b.type === "submit" || b.type === "image"));
    globalThis.__bensonSends = () => {
      const el = globalThis.__bensonField(), form = el?.localName === "input" ? el.form : null, button = form && globalThis.__bensonButton(form);
      return { label: (button?.innerText || button?.value || button?.ariaLabel || button?.title || "").trim().slice(0, 120),
               search: el?.type === "search" || el?.role === "searchbox" || el?.role === "combobox" || !!el?.closest?.('[role="search"], search') || (!!form && form.method === "get") };
    };
    globalThis.__bensonEnter = () => {
      const el = globalThis.__bensonField();
      if (!el) return;
      const key = type => el.dispatchEvent(new KeyboardEvent(type, { key: "Enter", code: "Enter", keyCode: 13, which: 13, bubbles: true, cancelable: true, composed: true }));
      const goesOn = key("keydown") && key("keypress");
      if (goesOn && el.form && el.localName === "input") { const b = globalThis.__bensonButton(el.form); if (b) b.click(); else el.form.requestSubmit(); }
      key("keyup");
    };
    """

    let view: WKWebView
    /// Nil when Benson may go there, else why not.
    private let refusal: @MainActor (URL) -> String?
    /// What happened to the page on its own since the last look.
    private(set) var events: [String] = []
    private var lastText = ""
    /// Tells where the page is each time it goes somewhere else.
    var wentTo: (@MainActor (URL) -> Void)?
    /// What the page was asked and has not answered yet.
    private var open: [UUID: CheckedContinuation<String?, any Error>] = [:]

    /// The page went elsewhere before it had answered.
    struct Gone: Error {}

    static func agent(in bundle: Bundle = .main) -> String? {
        bundle.url(forResource: "page-agent", withExtension: "js").flatMap { try? String(contentsOf: $0, encoding: .utf8) }
    }

    init(agent: String, store: WKWebsiteDataStore, refusal: @escaping @MainActor (URL) -> String?) {
        self.refusal = refusal
        let configuration = WKWebViewConfiguration()
        configuration.websiteDataStore = store
        // Pages give an app's web view a poorer version. This is the same engine as Safari.
        configuration.applicationNameForUserAgent = "Version/18.6 Safari/605.1.15"
        configuration.mediaTypesRequiringUserActionForPlayback = .all
        // It works while nobody looks at it.
        configuration.preferences.inactiveSchedulingPolicy = .none
        configuration.userContentController.addUserScript(
            WKUserScript(source: Self.shim + "\n" + agent, injectionTime: .atDocumentEnd, forMainFrameOnly: true, in: Self.world)
        )
        view = WKWebView(frame: NSRect(origin: .zero, size: Self.size), configuration: configuration)
        super.init()
        view.navigationDelegate = self
        view.uiDelegate = self
        view.allowsBackForwardNavigationGestures = false
    }

    // MARK: - Going somewhere

    func open(_ url: URL) async throws {
        if let why = refusal(url) { throw Refusal.said(why) }
        view.load(URLRequest(url: url, timeoutInterval: 25))
        await rest()
    }

    func back() async {
        view.goBack()
        await rest()
    }

    /// Until the page is there and has come to rest, or it takes too long.
    func rest(atMost: Duration = .seconds(9)) async {
        let end = ContinuousClock.now + atMost
        // A press starts a new page a moment later.
        try? await Task.sleep(for: .milliseconds(120))
        repeat {
            while view.isLoading, view.url?.scheme != nil, ContinuousClock.now < end, !Task.isCancelled { try? await Task.sleep(for: .milliseconds(60)) }
            let left = max(200, Int((end - ContinuousClock.now) / .milliseconds(1)))
            do {
                _ = try await call("settle", ["quietMs": 300, "busyMs": 1200, "timeoutMs": left], within: .milliseconds(left + 1_500))
                return
            } catch {
                // Then the page that came after it has to come to rest.
                guard error is Gone else { return }
            }
        } while ContinuousClock.now < end && !Task.isCancelled
    }

    /// Gives the page's memory back.
    func close() {
        endCalls(with: Refusal.said("the page was closed"))
        view.stopLoading()
        view.navigationDelegate = nil
        view.uiDelegate = nil
        view.removeFromSuperview()
        view.configuration.userContentController.removeAllUserScripts()
    }

    // MARK: - Looking

    func look(textFrom: Int = 0) async -> ErrandLook {
        for isLast in [false, true] {
            do { return try await read(textFrom) } catch {
                if error is Gone, !isLast {
                    await rest()
                    continue
                }
                var out = ErrandLook()
                out.problem = "The page at \((view.url?.absoluteString ?? "").prefix(200)) could not be read: \(Self.explain(error))"
                return out
            }
        }
        return ErrandLook()
    }

    private func read(_ textFrom: Int) async throws -> ErrandLook {
        var out = ErrandLook()
        guard let url = view.url, url.scheme?.hasPrefix("http") == true else { return out }
        out.snapshot = try JSONDecoder().decode(ErrandLook.Snapshot.self, from: try await call("snapshot", ["maxElements": 120]))
        let read = try JSONSerialization.jsonObject(with: try await call("readText", ["maxChars": 120_000])) as? [String: Any]
        let whole = read?["text"] as? String ?? ""
        if whole != lastText || textFrom > 0 {
            out.text = String(whole.dropFirst(textFrom).prefix(ErrandPlan.textLimit))
            out.textFrom = textFrom
            out.hasMoreText = whole.count > textFrom + ErrandPlan.textLimit
        }
        lastText = whole
        return out
    }

    // MARK: - Acting

    func click(_ id: String, in document: String) async throws { try await act("click", ["id": id, "docId": document]) }

    func type(_ text: String, into id: String, in document: String) async throws { try await act("type", ["id": id, "docId": document, "text": text, "replace": true]) }

    /// The button that Return would press in the field with the cursor, and whether that only searches.
    func whatEnterPresses() async -> (label: String, isSearch: Bool) {
        let answer = try? await ask("return JSON.stringify(globalThis.__bensonSends())")
        let found = answer.flatMap { try? JSONSerialization.jsonObject(with: Data($0.utf8)) } as? [String: Any]
        return (found?["label"] as? String ?? "", found?["search"] as? Bool ?? false)
    }

    func enter() async { _ = try? await ask("globalThis.__bensonEnter()") }

    func choose(_ option: String, in id: String, of document: String) async throws { try await act("select", ["id": id, "docId": document, "option": option]) }

    func scroll(up: Bool) async throws { try await act("scroll", ["dy": (up ? -1 : 1) * Int(Self.size.height * 0.8)]) }

    /// What takes the page elsewhere has worked.
    private func act(_ command: String, _ arguments: [String: Any]) async throws {
        do { _ = try await call(command, arguments) } catch { if !(error is Gone) { throw error } }
    }

    // MARK: - The page agent

    /// What the page answers. A question that is open while the page goes elsewhere is never answered by WebKit, and one to a
    /// page that is too busy not for minutes, so both end here.
    private func ask(_ script: String, _ arguments: [String: Any] = [:], within limit: Duration = .seconds(10)) async throws -> String? {
        let id = UUID()
        return try await withCheckedThrowingContinuation { answer in
            open[id] = answer
            view.callAsyncJavaScript(script, arguments: arguments, in: nil, in: Self.world) { [weak self] result in
                self?.open.removeValue(forKey: id)?.resume(with: result.map { $0 as? String })
            }
            Task { [weak self] in
                try? await Task.sleep(for: limit)
                self?.open.removeValue(forKey: id)?.resume(throwing: Refusal.said("the page did not answer"))
            }
        }
    }

    func endCalls(with error: any Error) {
        for id in Array(open.keys) { open.removeValue(forKey: id)?.resume(throwing: error) }
    }

    private func call(_ command: String, _ arguments: [String: Any] = [:], within limit: Duration = .seconds(10)) async throws -> Data {
        let body = """
        if (!globalThis.__bensonListener) throw new Error("the page is not ready");
        const reply = await new Promise(done => globalThis.__bensonListener({ ...message, cmd }, { id: "benson" }, done));
        return JSON.stringify(reply);
        """
        let answer = try await ask(body, ["cmd": command, "message": arguments], within: limit)
        guard let answer, let reply = try JSONSerialization.jsonObject(with: Data(answer.utf8)) as? [String: Any] else {
            throw Refusal.said("the page did not answer")
        }
        guard reply["ok"] as? Bool == true else { throw Refusal.said((reply["error"] as? [String: Any])?["message"] as? String ?? "that did not work") }
        return try JSONSerialization.data(withJSONObject: reply["result"] ?? [:], options: .fragmentsAllowed)
    }

    static func explain(_ error: any Error) -> String {
        if let refusal = error as? Refusal { return refusal.text }
        return (error as NSError).userInfo["WKJavaScriptExceptionMessage"] as? String ?? error.localizedDescription
    }

    func takeEvents() -> [String] {
        defer { events = [] }
        return events
    }

    private func note(_ event: String) { if events.count < 6, !events.contains(event) { events.append(event) } }

    // MARK: - What the page may do

    func webView(_ webView: WKWebView, decidePolicyFor action: WKNavigationAction) async -> WKNavigationActionPolicy {
        guard let url = action.request.url else { return .cancel }
        if action.shouldPerformDownload {
            note("A download was not started: this browser saves no files.")
            return .cancel
        }
        // Frames in a page come and go. Only where the page itself goes is Benson's business.
        guard action.targetFrame?.isMainFrame != false else { return ["http", "https", "about", "data", "blob"].contains(url.scheme ?? "") ? .allow : .cancel }
        if url.absoluteString == "about:blank" { return .allow }
        guard let why = refusal(url) else { return .allow }
        note(why)
        return .cancel
    }

    func webView(_ webView: WKWebView, decidePolicyFor response: WKNavigationResponse) async -> WKNavigationResponsePolicy {
        if response.canShowMIMEType { return .allow }
        if response.isForMainFrame { note("A download was not started: this browser saves no files.") }
        return .cancel
    }

    func webView(_ webView: WKWebView, didCommit navigation: WKNavigation!) {
        endCalls(with: Gone())
        if let url = webView.url { wentTo?(url) }
    }

    func webView(_ webView: WKWebView, didFailProvisionalNavigation navigation: WKNavigation!, withError error: any Error) {
        // 102 and -999: it was stopped here, and that was said already.
        guard ![102, NSURLErrorCancelled].contains((error as NSError).code) else { return }
        note("The page did not open: \(error.localizedDescription)")
    }

    func webViewWebContentProcessDidTerminate(_ webView: WKWebView) {
        note("The page crashed and was opened again.")
        endCalls(with: Gone())
        webView.reload()
    }

    /// A link for a new window opens here: there is only this one.
    func webView(_ webView: WKWebView, createWebViewWith configuration: WKWebViewConfiguration, for action: WKNavigationAction, windowFeatures: WKWindowFeatures) -> WKWebView? {
        if let url = action.request.url, refusal(url) == nil { webView.load(action.request) }
        return nil
    }

    func webView(_ webView: WKWebView, runJavaScriptAlertPanelWithMessage message: String, initiatedByFrame frame: WKFrameInfo) async { note("The page said: \(message.prefix(200))") }

    /// Yes is the user's to say.
    func webView(_ webView: WKWebView, runJavaScriptConfirmPanelWithMessage message: String, initiatedByFrame frame: WKFrameInfo) async -> Bool {
        note("The page asked \"\(message.prefix(200))\" and got a no.")
        return false
    }

    func webView(_ webView: WKWebView, decideMediaCapturePermissionsFor origin: WKSecurityOrigin, initiatedBy frame: WKFrameInfo, type: WKMediaCaptureType) async -> WKPermissionDecision { .deny }
}
