import XCTest
@testable import JarvisCore

/// Whose voice it is. Windows and Linux have the same tests (CallerVoiceTests).
final class CallerVoiceTests: XCTestCase {
    private func at(_ degrees: Double, seconds: Double = 2) -> CallerVoice.Heard {
        CallerVoice.Heard(voice: [Float(cos(degrees * .pi / 180)), Float(sin(degrees * .pi / 180))], seconds: seconds)
    }

    func testTheVoiceDecidesWhereItIsSure() {
        let cases: [(SpeechLoudness.Speaker, Double, Double, SpeechLoudness.Speaker, String)] = [
            (.somebodyElse, 60, 1.0, .user, "the same voice counts however quiet it is"),
            (.user, 88, 1.5, .somebodyElse, "another voice does not count however loud it is"),
            (.user, 88, 1.4, .user, "but not after a word or two"),
            (.somebodyElse, 80, 3, .somebodyElse, "in doubt a quiet voice is somebody else"),
            (.user, 80, 3, .user, "in doubt a loud voice is the user"),
            (.maybe, 80, 3, .maybe, "in doubt it stays a maybe"),
        ]
        for (byLoudness, degrees, seconds, who, why) in cases {
            var caller = CallerVoice()
            XCTAssertEqual(caller.whoSpoke(byLoudness, at(degrees, seconds: seconds)), byLoudness, "with nothing to compare, the loudness decides")
            caller.took(at(0), called: true)
            XCTAssertEqual(caller.whoSpoke(byLoudness, at(degrees, seconds: seconds)), who, why)
            XCTAssertEqual(caller.whoSpoke(byLoudness, nil), byLoudness)
        }
    }

    func testAVoiceThatIsKnownWellIsToldFromOthersMoreSurely() {
        var caller = CallerVoice()
        caller.took(at(0), called: true)
        caller.took(at(0), called: false)
        XCTAssertEqual(caller.whoSpoke(.user, at(80, seconds: 2)), .user, "two commands are too few")
        caller.took(at(0), called: false)
        XCTAssertEqual(caller.whoSpoke(.user, at(80, seconds: 2)), .somebodyElse)
        XCTAssertEqual(caller.whoSpoke(.user, at(80, seconds: 1.9)), .user, "and so is a short sentence")
        XCTAssertEqual(caller.whoSpoke(.user, at(77, seconds: 2)), .user)
    }

    /// Somebody else's sentence ended at 100 s, at -36 dB, and none of these words have Benson's name in them.
    func testWhatFollowsOthersIsTheirsUnlessItIsTheUsersVoice() {
        typealias Who = SpeechLoudness.Speaker
        let cases: [(byLoudness: Who, voice: CallerVoice.Heard?, loudness: Float, began: Double, who: Who, why: String)] = [
            (.user, nil, -31, 101.2, .somebodyElse, "somewhat louder, and too short to know the voice by"),
            (.user, at(80, seconds: 1.3), -29, 102.8, .somebodyElse, "the voice does not settle it"),
            (.maybe, nil, -27, 100.6, .somebodyElse, "much louder than theirs, and yet softer than the user is"),
            (.user, nil, -26, 100.4, .user, "somebody much closer speaks up"),
            (.user, nil, -31, 103.4, .user, "some time later"),
            (.maybe, nil, -36, 104.0, .maybe, "some time later, softly"),
            (.user, at(40, seconds: 0.5), -34, 100.3, .user, "half a second shows that it is the user"),
            (.maybe, at(70, seconds: 0.7), -37, 100.9, .maybe, "also a soft one, which stays a maybe"),
            (.user, at(89, seconds: 0.7), -26, 100.4, .user, "but never that it is somebody else"),
            (.somebodyElse, at(40, seconds: 0.7), -41, 100.3, .somebodyElse, "nor that it is the user from across the room"),
            (.somebodyElse, at(40, seconds: 1.1), -41, 100.3, .user, "a second does"),
        ]
        var caller = CallerVoice()
        caller.took(at(0), called: true)
        let others = OthersHeard(loudness: -36, until: 100)
        for c in cases {
            XCTAssertEqual(caller.whoSpoke(c.byLoudness, c.voice, loudness: c.loudness, began: c.began, after: others, othersLastHeard: 100, isAnswer: false),
                           c.who, c.why)
            XCTAssertEqual(caller.whoSpoke(c.byLoudness, c.voice, loudness: c.loudness, began: c.began, after: others, othersLastHeard: 100, isAnswer: true),
                           caller.whoSpoke(c.byLoudness, c.voice), "Benson has asked: \(c.why)")
            XCTAssertEqual(caller.whoSpoke(c.byLoudness, c.voice, loudness: c.loudness, began: c.began, after: nil, othersLastHeard: nil, isAnswer: false),
                           caller.whoSpoke(c.byLoudness, c.voice), "nobody else was heard: \(c.why)")
        }
    }

    func testWithNoVoiceToCompareOnlyTheLoudnessTellsWhoGoesOn() {
        let nobody = CallerVoice(), others = OthersHeard(loudness: -36, until: 100)
        for (byLoudness, loudness, who) in [(SpeechLoudness.Speaker.user, Float(-35), SpeechLoudness.Speaker.user), (.maybe, -34, .somebodyElse), (.maybe, -30, .maybe)] {
            XCTAssertEqual(nobody.whoSpoke(byLoudness, at(0), loudness: loudness, began: 101, after: others, othersLastHeard: 100, isAnswer: false), who)
        }
    }

    /// With others around, one second is enough to tell that it is not the user, also after a command of the user's.
    func testAPlainlyOtherVoiceIsKnownSoonerWhileOthersAreAround() {
        var caller = CallerVoice()
        caller.took(at(0), called: true)
        func who(_ degrees: Double, _ seconds: Double, began: Double) -> SpeechLoudness.Speaker {
            caller.whoSpoke(.user, at(degrees, seconds: seconds), loudness: -20, began: began, after: nil, othersLastHeard: 100, isAnswer: false)
        }
        XCTAssertEqual(who(88, 1.1, began: 118), .somebodyElse)
        XCTAssertEqual(who(88, 1.1, began: 131), .user, "that was a while ago")
        XCTAssertEqual(who(88, 0.9, began: 118), .user, "too short")
        XCTAssertEqual(who(82, 1.1, began: 118), .user, "not plain enough")
    }

    func testAShortWordTeachesNothingAboutTheVoice() throws {
        var caller = CallerVoice()
        caller.took(at(0, seconds: 0.6), called: true)
        XCTAssertFalse(caller.isKnown)
        caller.took(at(0), called: true)
        caller.took(at(90, seconds: 0.6), called: true)
        XCTAssertEqual(try XCTUnwrap(caller.likeness(at(0))), 1, accuracy: 0.001, "the caller stays the caller")
        XCTAssertFalse(caller.isTheCaller(at(0, seconds: 0.6)), "enough to follow others, not to go on with a command")
        XCTAssertTrue(caller.isTheCaller(at(0, seconds: 1)))
    }

    func testOnlyACallByNameChangesWhoseVoiceItIs() throws {
        var caller = CallerVoice()
        XCTAssertNil(caller.likeness(at(0)), "nobody has called yet")
        caller.took(at(0), called: true)
        XCTAssertEqual(try XCTUnwrap(caller.likeness(at(20))), 0.94, accuracy: 0.01)
        caller.took(at(95), called: false)
        XCTAssertEqual(try XCTUnwrap(caller.likeness(at(0))), 1, accuracy: 0.001, "somebody else's words do not blur it")
        caller.took(at(20), called: false)
        XCTAssertEqual(try XCTUnwrap(caller.likeness(at(10))), 1, accuracy: 0.001, "each command makes it surer")
        caller.took(at(95), called: true)
        XCTAssertEqual(try XCTUnwrap(caller.likeness(at(95))), 1, accuracy: 0.001, "somebody else called")
        caller.forget()
        XCTAssertFalse(caller.isKnown)
    }

    func testTheVoiceIsTheLastFiveCommands() throws {
        var caller = CallerVoice()
        caller.took(at(0), called: true)
        for _ in 0..<5 { caller.took(at(60), called: false) }
        XCTAssertEqual(try XCTUnwrap(caller.likeness(at(60))), 1, accuracy: 0.001)
        caller.took(CallerVoice.Heard(voice: [0, 0], seconds: 2), called: false)
        caller.took(nil, called: true)
        XCTAssertEqual(try XCTUnwrap(caller.likeness(at(60))), 1, accuracy: 0.001, "nothing heard changes nothing")
        XCTAssertNil(caller.likeness(CallerVoice.Heard(voice: [1, 0, 0], seconds: 2)), "from another model")
    }

    func testOnlyTheVoiceInFrontIsListenedTo() {
        let user = SpeechLoudnessTests.speech(1.5, 6_000), others = SpeechLoudnessTests.speech(2, 500, seed: 3)
        let quiet = [Int16](repeating: 0, count: 16_000)
        XCTAssertEqual(Double(CallerVoice.speech(quiet + user + quiet).count) / 16_000, 1.5, accuracy: 0.3)
        let front = CallerVoice.speech(others + user + others)
        XCTAssertEqual(Double(front.count) / 16_000, 1.5, accuracy: 0.4, "the talk behind it is left out")
        XCTAssertEqual(SpeechLoudness.of(front), SpeechLoudness.of(user), accuracy: 1.5)
        XCTAssertTrue(CallerVoice.speech(SpeechLoudnessTests.speech(0.6, 6_000)).isEmpty, "too little to know a voice by")
    }

    @MainActor
    func testTheModelWorksWithoutVoiceID() {
        let model = SpeakerVerifierController.shared, wasEnabled = model.isEnabled
        defer { model.noteModel(loaded: false); model.isEnabled = wasEnabled }
        for on in [false, true] {
            model.isEnabled = on
            model.noteModel(loaded: true)
            XCTAssertTrue(model.canTellVoices, "Voice ID \(on ? "on" : "off")")
        }
        model.noteModel(loaded: false)
        XCTAssertFalse(model.canTellVoices)
    }
}
