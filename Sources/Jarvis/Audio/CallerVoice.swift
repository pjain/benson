import Foundation

/// The voice that called Benson, known from the commands taken since. There is nothing to set up, and it is kept in memory
/// only. From across the room a person is much quieter, but the voice is the same one, so it decides where loudness alone
/// (`SpeechLoudness`) would leave the user out, or let in somebody who sits as close. Voice ID, where it is on, decides
/// before it.
struct CallerVoice {
    /// From here on it is the same person, however quiet. With 36 people in real meetings, two seconds of speech and three
    /// commands to compare with, that holds for all of them close by and for 97 of 100 across the room; for others, 6 to 12.
    static let same: Float = 0.25
    /// Below this it is somebody else, however loud: 5 to 6 of 10 others, and nobody who had called that day. In between,
    /// the loudness decides.
    static let other: Float = 0.10
    /// With less speech, a person's own voice can look like somebody else's: with 1.0 to 1.5 seconds 3 to 4 of 1000 close by
    /// do, and 2 to 6 of 100 across the room. That is few enough while others are around, of whom 6 to 7 of 10 are told by it.
    static let otherNeedsSeconds = 1.5
    /// With two seconds of speech and three commands to compare with, this is the limit: 84 to 87 of 100 others are below it,
    /// nobody close by who had called that day, and 3 of 100 across the room (the loudness would leave those out anyway).
    static let otherWhenSure: Float = 0.20
    static let sureNeedsSeconds = 2.0
    static let sureNeedsCommands = 3
    /// With less speech than this a voice cannot be told from another.
    static let neededSeconds = 1.0
    /// What little speech can still show is that a voice is the caller's (`same`): with half a second that holds for 88 to 94
    /// of 100 of their own words close by, 47 to 61 across the room, and 2 to 3 of 100 words of others.
    static let shortestSeconds = 0.45
    private static let kept = 5

    struct Heard: Equatable, Sendable {
        let voice: [Float]
        /// How much speech it is known from.
        let seconds: Double
        /// Enough to go by. With less, it only counts right after others (`whoSpoke` with `others`).
        var isEnough: Bool { seconds >= CallerVoice.neededSeconds }
    }

    private var calls: [[Float]] = []

    var isKnown: Bool { !calls.isEmpty }

    /// How like the caller's voice this one is, from -1 to 1. Nil when there is nothing to compare.
    func likeness(_ heard: Heard?) -> Float? {
        guard let voice = heard?.voice, let first = calls.first, first.count == voice.count else { return nil }
        var dot = 0.0, a = 0.0, b = 0.0
        for i in voice.indices {
            let sum = calls.reduce(0.0) { $0 + Double($1[i]) }, v = Double(voice[i])
            dot += sum * v
            a += sum * sum
            b += v * v
        }
        return a > 0 && b > 0 ? Float(dot / (a * b).squareRoot()) : nil
    }

    /// A command was taken. Somebody else who calls Benson by name is the caller from then on.
    mutating func took(_ heard: Heard?, called: Bool) {
        guard let heard, heard.isEnough else { return }
        let voice = heard.voice
        let norm = Float(voice.reduce(0.0) { $0 + Double($1) * Double($1) }.squareRoot())
        guard norm > 1e-6 else { return }
        if let likeness = likeness(heard), likeness < Self.same {
            // Only a call by name changes whose voice it is.
            guard called else { return }
            calls = []
        }
        calls = calls.suffix(Self.kept - 1) + [voice.map { $0 / norm }]
    }

    mutating func forget() { calls = [] }

    /// The voice is known, and it is the one that called.
    func isTheCaller(_ heard: Heard?) -> Bool { heard?.isEnough == true && isLikeTheCaller(heard) }
    private func isLikeTheCaller(_ heard: Heard?) -> Bool { likeness(heard).map { $0 >= Self.same } ?? false }

    /// `heard` is nil when there is no voice model, or too little was said. Then the loudness alone decides.
    func whoSpoke(_ byLoudness: SpeechLoudness.Speaker, _ heard: Heard?, othersAround: Bool = false) -> SpeechLoudness.Speaker {
        guard let heard, heard.isEnough, let likeness = likeness(heard) else { return byLoudness }
        if likeness >= Self.same { return .user }
        let isOther = likeness < Self.other && heard.seconds >= (othersAround ? Self.neededSeconds : Self.otherNeedsSeconds)
            || likeness < Self.otherWhenSure && heard.seconds >= Self.sureNeedsSeconds && calls.count >= Self.sureNeedsCommands
        return isOther ? .somebodyElse : byLoudness
    }

    /// The same for words without Benson's name, once somebody else was heard. What follows theirs and cannot be told by the
    /// voice is theirs too: with others talking, the user says the name when in doubt. A person's own next words are more than
    /// 3 dB louder in 14 to 21 of 100 cases, more than 8 dB in 2 to 4 (4148 pauses in real meetings), so only a voice that
    /// much louder is another one, if it is as loud as the user as well.
    /// `loudness`, `began`: of these words. `others`: what was left out last, unless the user was heard since.
    /// `othersLastHeard`: when anybody else was heard at all. `isAnswer`: Benson has asked something. Answers are short, and
    /// come from whoever was asked.
    func whoSpoke(_ byLoudness: SpeechLoudness.Speaker, _ heard: Heard?, loudness: Float, began: Double,
                  after others: OthersHeard?, othersLastHeard: Double?, isAnswer: Bool) -> SpeechLoudness.Speaker {
        guard !isAnswer else { return whoSpoke(byLoudness, heard) }
        let who = whoSpoke(byLoudness, heard, othersAround: othersLastHeard.map { began - $0 <= OthersHeard.aroundSeconds } ?? false)
        guard let others, !isLikeTheCaller(heard) else { return who }
        let goesOn = switch who {
        case .somebodyElse: true
        case .maybe: others.goOn(loudness, from: began, louderBy: isKnown ? .infinity : SpeechLoudness.maybeDb)
        // With no voice to compare with, longer sentences of the user could not be told either.
        case .user: isKnown && others.goOn(loudness, from: began, louderBy: SpeechLoudness.somebodyElseDb)
        }
        return goesOn ? .somebodyElse : who
    }

    /// What the voice in front said, without the pauses and without anybody quieter behind it. Empty when that is too little
    /// to know a voice by.
    static func speech(_ samples: [Int16], atLeast seconds: Double = neededSeconds) -> [Int16] {
        let frame = SpeechLoudness.frame, around = 5, n = samples.count / frame
        let loudness = SpeechLoudness.of(samples)
        guard loudness > SpeechLoudness.nothing else { return [] }
        let least = pow(10, Double(loudness - SpeechLoudness.pauseDb) / 10) * 32_768 * 32_768 * Double(frame)
        let loud = (0..<n).map { i in
            samples[(i * frame)..<((i + 1) * frame)].reduce(0.0) { $0 + Double($1) * Double($1) } >= least
        }
        var kept: [Int16] = []
        kept.reserveCapacity(samples.count)
        var keepUntil = -1
        for i in 0..<n {
            // A soft sound next to a loud one belongs to the word.
            if i + around < n, loud[i + around] {
                keepUntil = i + 2 * around
            } else if i < around, loud[i] {
                keepUntil = i + around
            }
            if i <= keepUntil { kept += samples[(i * frame)..<((i + 1) * frame)] }
        }
        return Double(kept.count) < seconds * 16_000 ? [] : kept
    }
}
