import Foundation

/// "Mute", said to Benson about itself: done at once and without the model, as "stop" is. One rule: it is told to mute, and
/// nothing but Benson itself is named. "Mute the video", "can you mute when I'm in a call?" and all the rest go to the
/// model, which can mute Benson too (`mute_self`).
enum MuteOrder: Equatable, Sendable {
    /// "Mute yourself", "mute the microphone": nothing else can be meant.
    case itself
    /// "Mute" and nothing more. "The video" may still follow, and while something plays it is about that.
    case alone

    init?(_ said: String, verb: String = "mute", wakeWord: String) {
        guard !WakeAndSTTManager.looksLikeThirdPersonOrHypothetical(said) else { return nil }
        let edges = CharacterSet.whitespacesAndNewlines.union(.punctuationCharacters)
        let names = WakePhraseChoice.names(wakeWord: wakeWord)
        var text = said.trimmingCharacters(in: edges)
        var before = ""
        while before != text {
            before = text
            text = JarvisOrchestrator.stripLeadingFillersAndPoliteLead(text)
            for lead in ["by the way", "btw", "actually", "just", "oh", "alright", "all right", "now"] where text.lowercased().hasPrefix(lead) {
                let rest = text.dropFirst(lead.count)
                if let next = rest.first, !next.isLetter { text = rest.trimmingCharacters(in: edges) }
            }
            for name in names { text = WakeAndSTTManager.stripLeadingWakeWord(in: text, wakeWord: name) ?? text }
            for end in ["please", "now", "again", "thanks", "thank you"] where text.lowercased().hasSuffix(" " + end) {
                text = text.dropLast(end.count).trimmingCharacters(in: edges)
            }
            for name in names {
                if let place = WakeAndSTTManager.findWakeMatchRanges(in: text, wakeWord: name).last, place.upperBound == text.endIndex, place.lowerBound > text.startIndex {
                    text = text[..<place.lowerBound].trimmingCharacters(in: edges)
                }
            }
        }
        var words = text.lowercased().split { !$0.isLetter }.map(String.init)
        guard words.first == verb else { return nil }
        words.removeFirst()
        switch words.joined(separator: " ") {
        case "": self = .alone
        case "yourself", "your self": self = .itself
        default:
            guard let last = words.popLast(), ["mic", "mike", "microphone"].contains(last), words.isEmpty || words == ["the"] || words == ["your"] || words == ["my"] else { return nil }
            self = .itself
        }
    }

    /// How long nothing more was said before it counts: the sentence may go on.
    var quietMs: Int { self == .itself ? 120 : 250 }
}
