import XCTest
@testable import JarvisCore

/// One rule about whose words count, with Voice ID and without it.
final class WhoseWordsTests: XCTestCase {
    private typealias Speaker = SpeechLoudness.Speaker

    private func speaker(_ voiceID: RoomVoices.Voice?, faded: Bool = false, name: Bool = false, else other: Speaker) -> Speaker {
        WhoseWords.speaker(voiceID: voiceID, fadedAway: faded, hasName: name) { other }
    }

    func testVoiceIDDecidesWhereItCanTell() {
        for other in [Speaker.user, .maybe, .somebodyElse] {
            for name in [false, true] {
                for faded in [false, true] {
                    XCTAssertEqual(speaker(.user, faded: faded, name: name, else: other), .user, "from the next room, too")
                    XCTAssertEqual(speaker(.someoneElse, faded: faded, name: name, else: other), .somebodyElse, "also when they say the name")
                }
            }
        }
    }

    func testWithoutItWhoeverSaysTheNameIsHeard() {
        XCTAssertEqual(speaker(nil, name: true, else: .somebodyElse), .user)
        XCTAssertEqual(speaker(nil, faded: true, name: true, else: .user), .somebodyElse, "but not who talks on behind them")
    }

    func testThenTheVoiceThatCalledOrTheLoudness() {
        for other in [Speaker.user, .maybe, .somebodyElse] { XCTAssertEqual(speaker(nil, else: other), other) }
        XCTAssertEqual(speaker(nil, faded: true, else: .user), .somebodyElse)
    }

    func testOnlyAVoiceThatIsKnownGoesOnWithASentenceWhereVoiceIDIsOn() {
        XCTAssertTrue(WhoseWords.mayGoOn(isVoiceIDOn: true, isVoiceKnown: true))
        XCTAssertFalse(WhoseWords.mayGoOn(isVoiceIDOn: true, isVoiceKnown: false))
        XCTAssertTrue(WhoseWords.mayGoOn(isVoiceIDOn: false, isVoiceKnown: false), "then the voice that called and the loudness tell")
    }

    func testWhatTheUserAddsToATaskIsNeverDroppedForItsWords() {
        for isExchangeGoingOn in [false, true] {
            XCTAssertEqual(WhoseWords.noteWithoutName(readsLikeOne: false, isVoiceCertain: true, isExchangeGoingOn: isExchangeGoingOn), .ask)
            for isCertain in [false, true] {
                XCTAssertEqual(WhoseWords.noteWithoutName(readsLikeOne: true, isVoiceCertain: isCertain, isExchangeGoingOn: isExchangeGoingOn), .take)
            }
        }
        XCTAssertEqual(WhoseWords.noteWithoutName(readsLikeOne: false, isVoiceCertain: false, isExchangeGoingOn: true), .ask)
        XCTAssertEqual(WhoseWords.noteWithoutName(readsLikeOne: false, isVoiceCertain: false, isExchangeGoingOn: false), .leave)
    }

    func testWithoutAnAnswerTheVoiceDecidesWhetherTheNoteIsTaken() {
        XCTAssertTrue(WhoseWords.isNoteTaken(isMeant: nil, isVoiceCertain: true))
        XCTAssertFalse(WhoseWords.isNoteTaken(isMeant: nil, isVoiceCertain: false))
        for isCertain in [false, true] {
            XCTAssertTrue(WhoseWords.isNoteTaken(isMeant: true, isVoiceCertain: isCertain))
            XCTAssertFalse(WhoseWords.isNoteTaken(isMeant: false, isVoiceCertain: isCertain), "said to another person in the room")
        }
    }

    func testTheModelIsToldThatItMayBeForAnotherPerson() {
        let note = WhoseWords.maybeForOthers("Priya gets the window")
        XCTAssertTrue(note.hasPrefix("Priya gets the window ("))
        XCTAssertTrue(note.contains("another person"))
    }

    func testTheHintEndsWithTheTask() {
        let words = "the corner table is fine", first = UUID(), second = UUID()
        var notes = WhoseWords.UnclearNotes()
        notes.heard(words, isUnclear: true, in: first)
        XCTAssertEqual(notes.forModel(words, in: first), WhoseWords.maybeForOthers(words))
        XCTAssertEqual(notes.forModel("no onions in it", in: first), "no onions in it")
        XCTAssertEqual(notes.forModel(words, in: second), words, "a later task")
        notes.heard("no onions in it", isUnclear: true, in: second)
        XCTAssertEqual(notes.forModel(words, in: second), words)
        XCTAssertEqual(notes.forModel(words, in: first), words)
    }

    func testTheSameWordsSaidClearlyLoseTheHint() {
        let words = "the corner table is fine", task = UUID()
        var notes = WhoseWords.UnclearNotes()
        notes.heard(words, isUnclear: true, in: task)
        notes.heard(words, isUnclear: false, in: task)
        XCTAssertEqual(notes.forModel(words, in: task), words)
    }

    /// A word or two at a card: Voice ID cannot tell, so somebody who called before, or stands close, may still change it, but
    /// whoever is far away may not.
    func testAnAnswerToACardThatIsTooShortForVoiceID() {
        for (check, far) in [(SpeakerVerifierController.ApprovalCheck.accepted(score: 0.7), Speaker.user), (.rejected(score: 0.1), .somebodyElse),
                             (.tooShort, .somebodyElse), (.unavailable, .somebodyElse)] {
            XCTAssertEqual(speaker(WhoseWords.voice(check), else: .somebodyElse), far, "\(check)")
        }
        XCTAssertEqual(speaker(WhoseWords.voice(.tooShort), else: .user), .user)
        XCTAssertEqual(speaker(WhoseWords.voice(.rejected(score: 0.3)), else: .user), .somebodyElse)
    }
}
