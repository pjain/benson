import Foundation

/// What Voice ID makes of something that was said. It goes by how much speech there was: how long the recording is says
/// little, because it always begins a second or two before the words.
struct VoiceCheck: Equatable, Sendable {
    enum Answer: Equatable, Sendable {
        /// The voice that was set up.
        case yes
        /// Someone else.
        case no
        /// Too few words to tell, and nothing speaks against it: "yes", "the second one".
        case unsure
        /// The model did not run.
        case failed
    }

    var answer: Answer
    var score: Float?
    /// Nil when speech and noise could not be told apart.
    var speechSeconds: Double?

    /// Speech that is enough to know a voice by.
    static let enoughSeconds = 0.7
    /// With this many and a score well above the limit, there is something to learn from it.
    static let learningSeconds = 1.5
    static let learningScore: Float = 0.60
    /// Below this, even a single word is not the voice that was set up.
    static let surelyNot: Float = 0.25
    /// A word or two count for this long after the voice was last known for certain.
    static let knownFor = 20.0

    static func judge(score: Float?, speechSeconds: Double?, base: Float) -> VoiceCheck {
        guard let score, score.isFinite else { return .init(answer: .failed, score: nil, speechSeconds: speechSeconds) }
        let limit = SpeakerVerifierController.acceptanceThreshold(base: base, clipSeconds: speechSeconds ?? enoughSeconds)
        let answer: Answer = score >= limit ? .yes
            : speechSeconds.map { $0 < enoughSeconds } == true && score >= surelyNot ? .unsure : .no
        return .init(answer: answer, score: score, speechSeconds: speechSeconds)
    }

    /// Whether a command may go ahead. `known`: how long ago the voice was last known for certain.
    func allowsCommand(known: Double?) -> Bool {
        answer == .yes || (answer == .unsure && known.map { $0 <= Self.knownFor } == true)
    }

    /// A quick "yes" is too short to know a voice by. For a question about something that is easy to take back it counts all
    /// the same, when the voice was known for certain a moment ago and nobody else was heard since.
    /// `known`: how long ago. `others`: someone else was heard after that.
    func allowsApproval(isMinor: Bool, known: Double?, others: Bool) -> Bool {
        answer == .yes || (answer == .unsure && isMinor && !others && known.map { $0 <= Self.knownForAnswers } == true)
    }

    /// Longer than for commands: the question comes a while after the command it is about.
    static let knownForAnswers = 60.0

    var isWorthLearning: Bool {
        answer == .yes && (score ?? 0) >= Self.learningScore && (speechSeconds ?? 0) >= Self.learningSeconds
    }

    /// False for a voice that is plainly another one.
    var mayHaveBeenTheUser: Bool {
        answer != .no || (score ?? 1) >= Self.surelyNot
    }

    /// For the log. Numbers only, never words.
    var summary: String {
        let result = switch answer {
        case .yes: "your voice"
        case .no: "not your voice"
        case .unsure: "too few words to tell"
        case .failed: "could not check"
        }
        let numbers = [score.map { String(format: "score %.2f", $0) }, speechSeconds.map { String(format: "%.1f s of speech", $0) }]
        return "Voice ID: " + ([result] + numbers.compactMap { $0 }).joined(separator: ", ")
    }

    /// What the bar says when words were let go.
    var note: String {
        switch answer {
        case .failed: "Voice ID can\u{2019}t check voices"
        case .unsure: "Voice ID: say a bit more"
        case .yes, .no: "Voice ID: not you?"
        }
    }
}

/// Whose voice the words being said now are in. It is checked while they are said, so that nothing opens, types or scrolls
/// for someone else, and Benson can still start before the sentence is over.
struct LiveVoice {
    private(set) var isKnown = false
    private(set) var capture = 0
    private var isChecking = false
    private var lastCheck = -Double.infinity

    static let every = 0.25

    mutating func newCapture() {
        self = LiveVoice(capture: capture &+ 1)
    }

    private init(capture: Int) { self.capture = capture }
    init() {}

    /// True when it is time to look at what has been said so far.
    mutating func begin(at now: Double) -> Bool {
        guard !isKnown, !isChecking, now - lastCheck >= Self.every else { return false }
        isChecking = true
        lastCheck = now
        return true
    }

    /// Only a clear yes counts here: a word or two wait for the end of the sentence.
    mutating func finish(_ check: VoiceCheck, capture: Int) {
        guard capture == self.capture else { return }
        isChecking = false
        if check.answer == .yes { isKnown = true }
    }
}
