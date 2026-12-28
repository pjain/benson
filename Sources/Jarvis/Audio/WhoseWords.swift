import Foundation

/// Whose words count: one rule, for commands, for what goes on with them, for what is opened early, for a running task and
/// for a card that is open.
///
/// 1. "Stop" counts from anybody. It is looked for before any of this.
/// 2. Where Voice ID is on, it decides, with Benson's name or without it: the user is the voice that was set up
///    (`VoiceCheck` for a whole sentence, `RoomVoices` for who is talking now).
/// 3. Otherwise whoever says Benson's name is heard, and from then on the voice that called is the user (`CallerVoice`).
/// 4. Where no voice can be told, it goes by how loud it is (`SpeechLoudness`), except for an order to mute.
enum WhoseWords {
    /// `voiceID`: what Voice ID makes of it; nil when it is off or cannot tell.
    /// `fadedAway`: after a pause a much quieter voice went on, also in a command with the name in it.
    /// `byVoiceOrLoudness`: rules 3 and 4.
    static func speaker(
        voiceID: RoomVoices.Voice?, fadedAway: @autoclosure () -> Bool = false, hasName: Bool,
        byVoiceOrLoudness: () -> SpeechLoudness.Speaker
    ) -> SpeechLoudness.Speaker {
        switch voiceID {
        case .user: .user
        case .someoneElse: .somebodyElse
        case nil: fadedAway() ? .somebodyElse : hasName ? .user : byVoiceOrLoudness()
        }
    }

    /// How loud the user usually is, to compare these words with; nil where that tells nothing. "Mute yourself" is said softly
    /// on purpose, in a meeting or on a call, so there only the voice can speak against it, or somebody who is still talking.
    static func loudnessToCompare(_ usual: Float?, for said: String, wakeWord: String) -> Float? {
        MuteOrder(said, wakeWord: wakeWord) == nil ? usual : nil
    }

    /// Whether speech right after a command may be the rest of it. With Voice ID on, only what is surely in the user's voice;
    /// anything else is a sentence of its own, and is checked like one. Without it, `CallerVoice` and the loudness tell.
    static func mayGoOn(isVoiceIDOn: Bool, isVoiceKnown: Bool) -> Bool { !isVoiceIDOn || isVoiceKnown }

    enum Note: Equatable { case take, ask, leave }

    /// Words said while a task runs, without Benson's name. What they are like may leave out a stranger, but never drops the
    /// voice Voice ID knows for certain: then somebody who can tell is asked, or the model that works on the task decides.
    static func noteWithoutName(readsLikeOne: Bool, isVoiceCertain: Bool, isExchangeGoingOn: Bool) -> Note {
        readsLikeOne ? .take : isVoiceCertain || isExchangeGoingOn ? .ask : .leave
    }

    /// `isMeant`: what came back. Nil when nobody could be asked or no answer came.
    static func isNoteTaken(isMeant: Bool?, isVoiceCertain: Bool) -> Bool { isMeant ?? isVoiceCertain }

    /// How such a note reaches the model when nobody else could tell.
    static func maybeForOthers(_ note: String) -> String {
        "\(note) (Said without Benson's name. If it is meant for another person, leave it out and carry on.)"
    }

    /// The notes of the running task nobody could tell were meant for Benson. The hint belongs to that task only: the same
    /// words in a later one are judged anew.
    struct UnclearNotes {
        private var task: UUID?
        private var notes: Set<String> = []

        mutating func heard(_ note: String, isUnclear: Bool, in task: UUID?) {
            if task != self.task { (self.task, notes) = (task, []) }
            if isUnclear { notes.insert(note) } else { notes.remove(note) }
        }

        func forModel(_ note: String, in task: UUID?) -> String {
            task == self.task && notes.contains(note) ? maybeForOthers(note) : note
        }
    }

    /// What Voice ID says about an answer to a card. Too few words to tell leave it to the voice that called and the loudness.
    static func voice(_ check: SpeakerVerifierController.ApprovalCheck) -> RoomVoices.Voice? {
        switch check {
        case .accepted: .user
        case .rejected: .someoneElse
        case .tooShort, .unavailable: nil
        }
    }
}
