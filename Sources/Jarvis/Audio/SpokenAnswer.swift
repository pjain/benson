import Foundation

/// A word said on its own at a question: "allow", "deny". Without a sentence around it both recognizers often write
/// something that sounds like it ("hello", "the night"), so the small one listens once more, knowing which words are
/// expected. Only a clip that is nothing but an answer counts here; sentences are read from the accurate transcript.
enum SpokenAnswer {
    /// How much likelier than anywhere else an answer is as the first word (as a logarithm). In 20 computer voices this
    /// takes a lone "deny" from 12 heard to 20 and "allow" from 10 to 13 (from 9 to 13 over noise), and no "hello",
    /// "alone", "below" or "oh wow" becomes one.
    static let expected: Float = 4
    /// How sure an approval must be. A wrong "deny" costs nothing, a wrong "allow" does something.
    static let leastCertainApproval: Float = 0.01
    /// Longer speech is a sentence.
    static let longestSeconds = 1.6

    /// "No" and "yes" are left out: they are heard well as they are, and "now" and "I know" are close to them.
    static func words(_ lexicon: VoiceLexicon.Resolved) -> Set<String> {
        lexicon.confirmWords.union(lexicon.denyWords).filter { $0.count >= 4 && $0.allSatisfy(\.isLetter) }
    }

    static func openings(_ tokenizer: EarlybirdTokenizer, lexicon: VoiceLexicon.Resolved) -> [Int: Float] {
        let tokens = tokenizer.openingTokenIDs(for: words(lexicon)).values.joined()
        return Dictionary(tokens.map { ($0, expected) }, uniquingKeysWith: max)
    }

    /// What the clip says when it is only an answer, or nil.
    static func hear(_ pcm: [Int16], model: EarlybirdModel, lexicon: VoiceLexicon.Resolved) async -> String? {
        await Task.detached(priority: .userInitiated) {
            let stream = model.makeStream(guessWords: 0)
            stream.setDormantWakeBiasEnabled(false)
            stream.setOpeningBias(openings(model.tokenizer, lexicon: lexicon))
            _ = stream.feedBatch(pcm.map { Float($0) / 32_768 }, includeGuess: false)
            let heard = stream.finish()
            return isAnswer(heard, lexicon: lexicon) ? heard.text : nil
        }.value
    }

    static func isAnswer(_ heard: EarlybirdUpdate, lexicon: VoiceLexicon.Resolved) -> Bool {
        guard isOnlyAnAnswer(heard.text, lexicon: lexicon), let first = heard.words.first else { return false }
        return first.confidence >= leastCertainApproval
            || WakeAndSTTManager.confirmationAnswer(in: heard.text, lexicon: lexicon) == false
    }

    /// "Allow", "Allow it.", "Deny that, please".
    static func isOnlyAnAnswer(_ text: String, lexicon: VoiceLexicon.Resolved) -> Bool {
        let around: Set<String> = ["it", "that", "this", "please", "now"]
        let said = text.lowercased().split { !$0.isLetter }.map(String.init)
        guard let first = said.first, words(lexicon).contains(first) else { return false }
        return said.dropFirst().allSatisfy { around.contains($0) || $0 == first }
    }
}

/// When what is said at a question is heard, and when it counts. A short pause is enough to hear it, so that a yes shows at
/// once; it counts after a longer one, when nothing has followed it.
struct AnswerPause {
    enum Step { case wait, hear, wentOn, count, countYes }

    static let hearMs = 100
    static let countMs = 350
    /// A click or a breath is shorter than any word.
    static let shortestWordSeconds = 0.15

    /// When the speech began that is not answered yet.
    private(set) var began: CFAbsoluteTime?
    private(set) var isQuiet = false
    /// The last loud moment that is answered, or came before the question.
    private var done: CFAbsoluteTime
    private var wentOnAt: CFAbsoluteTime?
    private var heard: (upTo: CFAbsoluteTime, live: String, isYes: Bool)?

    init(after loudAt: CFAbsoluteTime) { done = loudAt }

    /// `loudAt`: when something was last loud enough for speech. `live`: the live words so far.
    mutating func next(now: CFAbsoluteTime, loudAt: CFAbsoluteTime, live: String) -> Step {
        // A new session of the recognizer sets that clock back.
        let loudAt = max(loudAt, heard?.upTo ?? done), silenceMs = Int(((now - loudAt) * 1000).rounded())
        isQuiet = silenceMs > 1_000
        guard loudAt > done else { return .wait }
        began = began ?? now
        if let last = heard {
            if last.upTo != loudAt || last.live != live {
                heard = nil
                if last.upTo != loudAt { wentOnAt = now }
            } else {
                guard silenceMs >= Self.countMs else { return .wait }
                skip(to: loudAt)
                return last.isYes ? .countYes : .count
            }
        }
        if silenceMs >= Self.hearMs {
            heard = (loudAt, live, false)
            wentOnAt = nil
            return .hear
        }
        if let since = wentOnAt, loudAt - since > Self.shortestWordSeconds {
            wentOnAt = nil
            return .wentOn
        }
        return .wait
    }

    /// What was heard at the pause is a clear yes.
    mutating func isYes() { heard?.isYes = true }

    mutating func skip(to loudAt: CFAbsoluteTime) { self = AnswerPause(after: max(loudAt, done)) }
}
