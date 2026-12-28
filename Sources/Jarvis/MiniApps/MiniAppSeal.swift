import Foundation
import Network
import WebKit

/// What keeps a mini app to itself. The AI wrote its code, so nothing in it is trusted: it can draw, calculate and keep its
/// own notes, and that is all. It can't load or send anything, open a page or a file, or reach Benson, the Mac or another
/// app. Every way out is closed twice, by what the page may do and by where its requests could go.
@MainActor
enum MiniAppSeal {
    /// The first thing in every page, before anything of the app's own. A page can add rules to these but take none away.
    static let policy = "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; img-src data: blob:; font-src data:; "
        + "media-src data: blob:; connect-src 'none'; frame-src 'none'; child-src 'none'; worker-src 'none'; form-action 'none'; base-uri 'none'"

    static func sealed(_ html: String) -> String {
        // The second line keeps it from looking up addresses, which the policy does not cover. Once off, a page can't turn it on.
        "<!doctype html><meta charset=\"utf-8\"><meta http-equiv=\"x-dns-prefetch-control\" content=\"off\"><meta http-equiv=\"Content-Security-Policy\" content=\"\(policy)\">" + html
    }

    /// Blocks every load but pictures, fonts and sounds that are part of the page itself.
    private static let rules = """
    [{"trigger":{"url-filter":".*"},"action":{"type":"block"}},
     {"trigger":{"url-filter":"^data:"},"action":{"type":"ignore-previous-rules"}},
     {"trigger":{"url-filter":"^blob:"},"action":{"type":"ignore-previous-rules"}},
     {"trigger":{"url-filter":"^about:"},"action":{"type":"ignore-previous-rules"}}]
    """

    /// Calls between browsers go around all of the above, so there are none. Frozen, so that the app can't bring them back.
    private static let noCalls = """
    for (const name of ["RTCPeerConnection", "webkitRTCPeerConnection", "RTCDataChannel", "WebTransport", "WebSocket", "EventSource", "Worker", "SharedWorker"]) {
      try { Object.defineProperty(window, name, { value: undefined, writable: false, configurable: false }); } catch (e) {}
    }
    """

    static let saveMessage = "save"

    /// The one thing the page can say to Benson: a text to remember for it.
    private static func memory(_ saved: String?) -> String {
        let json = (try? JSONEncoder().encode(saved)).map { String(decoding: $0, as: UTF8.self) } ?? "null"
        return """
        (() => {
          const port = window.webkit?.messageHandlers?.\(saveMessage);
          Object.defineProperty(window, "benson", { value: Object.freeze({ saved: \(json), save: text => { port?.postMessage(String(text)); } }) });
        })();
        """
    }

    /// Nil when a part of the seal can't be set up: then there is no app rather than an open one.
    static func configuration(saved: String? = nil) async -> WKWebViewConfiguration? {
        guard let blocked = try? await WKContentRuleListStore.default().compileContentRuleList(forIdentifier: "benson-mini-app", encodedContentRuleList: rules)
        else { return nil }
        let configuration = WKWebViewConfiguration()
        let store = WKWebsiteDataStore.nonPersistent()
        // Whatever would still ask the network for something asks a port where nobody answers.
        store.proxyConfigurations = [ProxyConfiguration(httpCONNECTProxy: .hostPort(host: "127.0.0.1", port: 9))]
        configuration.websiteDataStore = store
        configuration.userContentController.add(blocked)
        configuration.userContentController.addUserScript(WKUserScript(source: noCalls, injectionTime: .atDocumentStart, forMainFrameOnly: false))
        configuration.userContentController.addUserScript(WKUserScript(source: memory(saved), injectionTime: .atDocumentStart, forMainFrameOnly: true))
        configuration.preferences.javaScriptCanOpenWindowsAutomatically = false
        configuration.preferences.isElementFullscreenEnabled = false
        configuration.allowsAirPlayForMediaPlayback = false
        let calls = Selector(("_setPeerConnectionEnabled:"))
        if configuration.preferences.responds(to: calls) { configuration.preferences.setValue(false, forKey: "peerConnectionEnabled") }
        return configuration
    }
}

/// Lets the page itself in and nothing after it: no link, no form, no download, no window, no camera or microphone.
@MainActor
final class MiniAppGuard: NSObject, WKNavigationDelegate, WKUIDelegate {
    private var hasLoaded = false
    private(set) var refused = 0

    private var isReady: CheckedContinuation<Void, Never>?

    /// Returns when the page is there, or after `longest` if it never gets done.
    func load(_ html: String, in view: WKWebView, longest: Duration = .seconds(5)) async {
        view.navigationDelegate = self
        view.uiDelegate = self
        hasLoaded = false
        let limit = Task { [weak self] in
            try? await Task.sleep(for: longest)
            self?.finish()
        }
        await withCheckedContinuation { continuation in
            isReady = continuation
            view.loadHTMLString(MiniAppSeal.sealed(html), baseURL: nil)
        }
        limit.cancel()
    }

    private func finish() {
        isReady?.resume()
        isReady = nil
    }

    func webView(_ webView: WKWebView, didFinish navigation: WKNavigation!) { finish() }
    func webView(_ webView: WKWebView, didFail navigation: WKNavigation!, withError error: any Error) { finish() }
    func webView(_ webView: WKWebView, didFailProvisionalNavigation navigation: WKNavigation!, withError error: any Error) { finish() }
    func webViewWebContentProcessDidTerminate(_ webView: WKWebView) { finish() }

    func webView(_ webView: WKWebView, decidePolicyFor action: WKNavigationAction) async -> WKNavigationActionPolicy {
        guard !hasLoaded, !action.shouldPerformDownload, action.targetFrame?.isMainFrame == true, action.request.url?.absoluteString == "about:blank" else {
            refused += 1
            return .cancel
        }
        hasLoaded = true
        return .allow
    }

    func webView(_ webView: WKWebView, decidePolicyFor response: WKNavigationResponse) async -> WKNavigationResponsePolicy {
        response.canShowMIMEType ? .allow : .cancel
    }

    func webView(_ webView: WKWebView, createWebViewWith configuration: WKWebViewConfiguration, for action: WKNavigationAction, windowFeatures: WKWindowFeatures) -> WKWebView? {
        refused += 1
        return nil
    }

    func webView(_ webView: WKWebView, decideMediaCapturePermissionsFor origin: WKSecurityOrigin, initiatedBy frame: WKFrameInfo, type: WKMediaCaptureType) async -> WKPermissionDecision { .deny }
}
