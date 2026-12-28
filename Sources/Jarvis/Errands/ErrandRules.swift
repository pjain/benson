import BrowserBridgeKit
import Foundation

/// What a background task does by itself, and what it asks the user first. Nobody watches it all the time, and the pages it
/// reads may try to give it orders. So: what counts is decided here and never by the AI, and a yes comes from a button.
struct ErrandRules: Sendable {
    /// What the user said for it, in their own words. Empty when it did not come from them.
    var own = ""
    /// The task was put into words after Benson had read something of somebody else's.
    var isTainted = false

    struct Risk: Equatable, Sendable {
        /// The question, or the reason when it is never done.
        let why: String
        var isNever = false
        /// Nothing is lost by going there with less, so the AI is told to before the user is asked.
        var hasAPlainerWay = false
    }

    /// Where a step happens.
    struct Place: Sendable {
        var host = ""
        var title = ""
        /// Typed there and not sent yet.
        var typed = ""
        /// The sites, of those it has read, where the user signed in or helped.
        var personal: Set<String> = []
    }

    static let searchHost = "duckduckgo.com"

    /// Why Benson's browser does not go to an address at all, or nil.
    static func refusal(_ url: URL, isHidden: (String) -> Bool) -> String? {
        guard WebSearchEngine.isSafePublicHTTPURL(url) else { return "\(url.host ?? "That address") is not on the public web, so it was not opened." }
        return isHidden(url.absoluteString) ? "\(url.host ?? "That site") is hidden from Benson, so it was not opened." : nil
    }

    func risk(of step: ErrandStep, on element: PageElement?, at place: Place) -> Risk? {
        switch step.op {
        case "search":
            return carrying(step.text ?? "", to: Self.searchHost, from: place, asking: "Search the web for \u{201C}\(Self.short(step.text ?? ""))\u{201D}?", hasAPlainerWay: true)
        case "open":
            guard let url = Errand.address(step), let host = url.host else { return nil }
            let question = "Open \(Self.short(url.absoluteString.replacingOccurrences(of: "\(url.scheme ?? "")://", with: "")))?"
            if SafetyGate.containsSecretRawOrDecoded(url.absoluteString) { return Risk(why: "it holds a password or a key", isNever: true) }
            // A name in front of the site's own can carry something as well as the rest can.
            if SafetyGate.hostLooksLikeEncodedData(host), isTainted || !place.personal.isEmpty { return Risk(why: question, hasAPlainerWay: place.personal.isEmpty) }
            let front = host.lowercased().replacingOccurrences(of: Self.site(host), with: "").replacingOccurrences(of: "www.", with: "")
            let words = [front, url.path, url.query ?? "", url.fragment ?? ""].map { $0.removingPercentEncoding ?? $0 }.joined(separator: " ")
                .split { "/?&=+_-. ".contains($0) }.joined(separator: " ")
            return words.isEmpty ? nil : carrying(words, to: host, from: place, asking: question, hasAPlainerWay: true)
        case "type", "choose":
            return carrying(step.text ?? "", to: place.host, from: place, asking: "Type \u{201C}\(Self.short(step.text ?? ""))\u{201D} on \(place.host)?")
        case "click":
            return pressing(element, at: place)
        default: return nil
        }
    }

    // MARK: - What gets out

    private func carrying(_ text: String, to host: String, from place: Place, asking question: String, hasAPlainerWay: Bool = false) -> Risk? {
        if SafetyGate.containsSecretRawOrDecoded(text) { return Risk(why: "it holds a password or a key", isNever: true) }
        guard !text.isEmpty, !isUsersOwn(text) else { return nil }
        let isFine: Bool
        if !place.personal.isEmpty {
            // What it read where the user is signed in stays there, but for a few words to look something up.
            isFine = place.personal.isSubset(of: [Self.site(host)]) || (host == Self.searchHost && Self.isPlain(text))
        } else {
            // Public pages are nobody's secret, so then only the task itself could give something away.
            isFine = !isTainted || Self.isPlain(text)
        }
        return isFine ? nil : Risk(why: question, hasAPlainerWay: hasAPlainerWay && place.personal.isEmpty)
    }

    /// What the AI hears instead of the user being asked.
    static let plainerWay = "not done, because it holds more than a few plain words: search in a few plain words, or open the site's front page and fill in what it needs there"

    static func site(_ host: String) -> String { RequestedSitePolicy.site(of: host) }

    /// Every word of it is one that the user said.
    func isUsersOwn(_ text: String) -> Bool {
        let said = Set(SkillText.words(own)), words = SkillText.words(text)
        return !words.isEmpty && words.allSatisfy(said.contains)
    }

    /// A few ordinary words, such as what one looks for. Not an address, a number of somebody's or something packed.
    static func isPlain(_ text: String) -> Bool {
        guard text.count <= 80, !text.contains("@") else { return false }
        return text.split(whereSeparator: \.isWhitespace).allSatisfy { $0.count <= 30 && !Self.hasLongNumber($0) }
            && text.filter(\.isNumber).count <= 12
    }

    private static func hasLongNumber(_ word: Substring) -> Bool {
        word.split { !$0.isNumber }.contains { $0.count >= 6 }
    }

    static func short(_ text: String) -> String {
        let line = text.split(whereSeparator: \.isWhitespace).joined(separator: " ")
        // What the user can't see here they are told of, so that nothing is agreed to unseen.
        return line.count > 200 ? "\(line.prefix(180))\u{2026} and \(line.count - 180) more characters" : line
    }

    // MARK: - What a button does

    /// Buttons that spend, publish or sign up, besides those that the safety check knows. Nobody watches here, so rather one
    /// question too many.
    static func commits(_ name: String) -> Bool {
        let words = SkillText.words(name), text = words.joined(separator: " ")
        guard name.count <= 36, let first = words.first else { return false }
        return ["pay", "buy", "subscribe", "donate", "bid", "publish", "post", "tweet"].contains(first) || text == "confirm"
            || ["book now", "order now", "sign up", "create account", "create my account", "start free trial"].contains(text)
            || ["confirm and", "confirm order", "confirm booking", "confirm purchase", "confirm payment", "complete order", "complete booking"].contains { text.hasPrefix($0) }
    }

    /// Judged like any press in the user's browser after reading a page.
    private func pressing(_ element: PageElement?, at place: Place) -> Risk? {
        let name = element?.name ?? ""
        let risk = SafetyGate.evaluateRisk(
            for: ActionStep(op: "press", target: name), frontmostApp: "Safari", frontmostBundleID: "com.apple.Safari", targetElementTitle: name, webTainted: true,
            // This is not the user's Safari, and hidden sites are never opened here.
            privacyShieldEnabled: false,
            outbound: SafetyOutboundContext(recentTypedText: place.typed, windowTitle: place.title, confirmSends: true, userDictation: own, pageHost: place.host, userCommand: own)
        )
        guard risk != nil || Self.commits(name) else { return nil }
        if let risk, risk.hardBlocked { return Risk(why: risk.reason, isNever: true) }
        let what = place.typed.isEmpty ? "" : ", with \u{201C}\(Self.short(place.typed))\u{201D}"
        return Risk(why: "Press \u{201C}\(Self.short(name))\u{201D} on \(place.host)\(what)?")
    }
}
