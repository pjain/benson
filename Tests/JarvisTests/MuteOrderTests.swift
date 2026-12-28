import XCTest
@testable import JarvisCore

/// "Mute" is done at once, like "stop". What it must never do is take a sentence for it that is about something else.
final class MuteOrderTests: XCTestCase {
    private func order(_ said: String, name: String = "benson") -> MuteOrder? { MuteOrder(said, wakeWord: name) }

    func testMutingItselfInTheWaysPeopleSayIt() {
        for said in [
            "mute yourself", "Mute yourself.", "Benson, mute yourself", "mute yourself, Benson", "Mute yourself Benson.", "please mute yourself", "can you mute yourself", "could you please mute yourself?",
            "by the way, mute yourself", "okay, mute yourself now", "just mute yourself please", "mute your microphone", "mute the mic", "mute my mic"
        ] { XCTAssertEqual(order(said), .itself, said) }
        for said in ["mute", "Mute.", "Benson, mute", "mute, Benson", "okay mute", "mute please", "Mute now."] { XCTAssertEqual(order(said), .alone, said) }
    }

    func testAnotherNameWorksTheSame() {
        for said in ["Athena, mute yourself", "mute yourself, Athena", "Mute yourself Athena.", "hey Athena, mute yourself"] { XCTAssertEqual(order(said, name: "athena"), .itself, said) }
        XCTAssertEqual(order("Athena, mute", name: "athena"), .alone)
        XCTAssertEqual(order("mute, Athena", name: "hey athena"), .alone)
    }

    func testEverythingElseGoesToTheModel() {
        for said in [
            "", "mute the video", "mute the tab", "mute this", "mute Spotify", "mute the Mac", "mute it", "mute my mic in Zoom", "mute me in the call", "mute yourself when I'm in a call",
            "mute yourself and open Notes", "don't mute yourself", "unmute", "unmute yourself", "should I mute yourself", "how do I mute you", "quite mute", "the notch gets quite mute",
            "she said mute yourself", "is it on mute", "open Notes and mute yourself", "write mute yourself", "mute button", "press mute"
        ] { XCTAssertNil(order(said), said) }
    }

    func testAMutedOneIsTypedTo() {
        for said in ["unmute", "Unmute yourself", "Benson, unmute", "unmute your microphone"] { XCTAssertNotNil(MuteOrder(said, verb: "unmute", wakeWord: "benson"), said) }
        for said in ["unmute the video", "mute", "unmute me in Zoom"] { XCTAssertNil(MuteOrder(said, verb: "unmute", wakeWord: "benson"), said) }
    }

    /// In a meeting or on a call it is said softly, so that nobody else hears it. Only another voice speaks against it.
    func testItMayBeSaidSoftly() {
        func voice(_ degrees: Double, seconds: Double) -> CallerVoice.Heard {
            CallerVoice.Heard(voice: [Float(cos(degrees * .pi / 180)), Float(sin(degrees * .pi / 180))], seconds: seconds)
        }
        var caller = CallerVoice()
        caller.took(voice(0, seconds: 2), called: true)
        func isLeftOut(_ said: String, _ loudness: Float = -52, _ heard: CallerVoice.Heard? = nil, after others: OthersHeard? = nil) -> Bool {
            let usual = WhoseWords.loudnessToCompare(-30, for: said, wakeWord: "benson")
            let who = caller.whoSpoke(SpeechLoudness.whoSpoke(loudness, usual: usual), heard, loudness: loudness, began: 100, after: others,
                                      othersLastHeard: others?.until, isAnswer: false)
            return SpeechLoudness.isLeftOut(who, noticed: true, hasName: false, stops: false)
        }
        for said in ["mute yourself", "Mute.", "please mute the microphone"] {
            for loudness: Float in [-30, -34, -39, -52] { XCTAssertFalse(isLeftOut(said, loudness), "\(said) at \(loudness)") }
        }
        for said in ["mute the video", "open the calendar", "she said mute yourself"] { XCTAssertTrue(isLeftOut(said), said) }

        let mute = "mute yourself", talk = OthersHeard(loudness: -50, until: 99)
        XCTAssertTrue(isLeftOut(mute, -52, voice(88, seconds: 1.6)), "another voice")
        XCTAssertTrue(isLeftOut(mute, -52, after: talk), "somebody across the room talks on")
        XCTAssertFalse(isLeftOut(mute, -52, voice(40, seconds: 0.7), after: talk), "half a second shows that it is the user")
        XCTAssertFalse(isLeftOut(mute, -40, after: talk), "somebody much closer speaks up")
    }

    func testTheSentenceMayStillGoOn() {
        XCTAssertLessThan(MuteOrder.itself.quietMs, MuteOrder.alone.quietMs, "after \"mute\" alone \"the video\" may follow")
        XCTAssertLessThanOrEqual(MuteOrder.alone.quietMs, 300)
    }
}
