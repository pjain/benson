import XCTest
@testable import JarvisCore

/// Whose speech it is, by how loud it is. Windows and Linux have the same tests (SpeechLoudnessTests).
final class SpeechLoudnessTests: XCTestCase {
    /// Something like speech: syllables of four in a second, with a gap after each.
    static func speech(_ seconds: Double, _ amplitude: Double, seed: UInt64 = 1) -> [Int16] {
        var state = seed &* 0x9E37_79B9_7F4A_7C15
        return (0..<Int(seconds * 16_000)).map { i in
            state = state &* 6_364_136_223_846_793_005 &+ 1_442_695_040_888_963_407
            let t = Double(i) / 16_000
            let syllable = max(0, sin(2 * .pi * 4 * t))
            return Int16(amplitude * syllable * sin(2 * .pi * 180 * t)) + Int16(state >> 60) % 7 - 3
        }
    }

    private func quiet(_ seconds: Double) -> [Int16] { Self.speech(seconds, 0, seed: 2) }

    func testWhoeverIsFurtherAwayIsSomebodyElse() {
        let usual = SpeechLoudness.of(Self.speech(2, 6_000))
        let cases: [(Double, SpeechLoudness.Speaker)] = [
            (1.0, .user), (1.6, .user), (0.8, .user), (0.55, .maybe), (0.3, .somebodyElse), (0.08, .somebodyElse),
        ]
        for (times, who) in cases {
            XCTAssertEqual(SpeechLoudness.whoSpoke(SpeechLoudness.of(Self.speech(1.5, 6_000 * times)), usual: usual), who, "\(times)")
        }
    }

    /// What a television or a person across the room asks for is not opened while they are still talking.
    func testNothingIsOpenedEarlyForSomebodyFurtherAway() {
        let usual = SpeechLoudness.of(Self.speech(2, 6_000))
        func opens(_ words: String, _ times: Double, addressed: Bool = false, exchange: Bool = true, usual: Float?) -> Bool {
            WakeAndSTTManager.areSurelyForBenson(words, isAddressed: addressed, isExchangeGoingOn: exchange,
                                                 loudness: SpeechLoudness.of(Self.speech(1.5, 6_000 * times)), usual: usual)
        }
        for words in ["open the calendar", "can you go to YouTube", "show me my messages"] {
            XCTAssertEqual(OpenMicAddressee.assess(words), .addressed, words)
            XCTAssertTrue(opens(words, 1, usual: usual), words)
            XCTAssertTrue(opens(words, 0.55, usual: usual), "a little softer may still be the user")
            XCTAssertFalse(opens(words, 0.2, usual: usual), words)
            XCTAssertTrue(opens(words, 0.2, addressed: true, usual: usual), "with the name or the key it counts from anyone")
            XCTAssertTrue(opens(words, 0.2, usual: nil), "nothing to compare with yet")
            XCTAssertFalse(opens(words, 1, exchange: false, usual: usual), "nobody has spoken with Benson lately")
        }
        XCTAssertFalse(opens("she told me about it yesterday", 1, usual: usual), "it asks for nothing")
    }

    func testTheNameStopAndSleepCountHoweverSoftlyTheyAreSaid() {
        func leftOut(_ who: SpeechLoudness.Speaker, noticed: Bool = false, hasName: Bool = false, stops: Bool = false) -> Bool {
            SpeechLoudness.isLeftOut(who, noticed: noticed, hasName: hasName, stops: stops)
        }
        XCTAssertTrue(leftOut(.somebodyElse))
        XCTAssertFalse(leftOut(.somebodyElse, noticed: true, hasName: true))
        XCTAssertFalse(leftOut(.somebodyElse, noticed: true, stops: true))
        XCTAssertFalse(leftOut(.maybe))
        XCTAssertTrue(leftOut(.maybe, noticed: true))
        XCTAssertFalse(leftOut(.user, noticed: true), "the user spoke up in the middle of it")
    }

    func testSilenceAroundTheWordsAndASingleClickDoNotCount() {
        let plain = SpeechLoudness.of(Self.speech(1.2, 5_000))
        XCTAssertEqual(SpeechLoudness.of(quiet(1.5) + Self.speech(1.2, 5_000) + quiet(0.6)), plain, accuracy: 1)
        var clicked = Self.speech(1.2, 5_000)
        for i in 0..<160 { clicked[i] = 30_000 }
        XCTAssertEqual(SpeechLoudness.of(clicked), plain, accuracy: 1.5)
    }

    func testWithNothingToCompareWithItIsTheUser() {
        XCTAssertEqual(SpeechLoudness.whoSpoke(SpeechLoudness.of(Self.speech(1, 300)), usual: nil), .user)
        XCTAssertEqual(SpeechLoudness.whoSpoke(SpeechLoudness.of(quiet(0.1)), usual: SpeechLoudness.of(Self.speech(1, 6_000))), .user,
                       "too short to tell")
        XCTAssertEqual(SpeechLoudness.whoSpoke(SpeechLoudness.of(Self.speech(1, 300)), usual: SpeechLoudness.of([])), .user)
    }

    // MARK: Who is in front of the microphone

    private func track(_ parts: [Int16]...) -> LoudnessTrack {
        var track = LoudnessTrack()
        var at: Int64 = 0
        for part in parts {
            let speaks = part.contains { $0 > 50 }
            for i in stride(from: 0, to: part.count - 319, by: 320) {
                at += 320
                Array(part[i..<(i + 320)]).withUnsafeBufferPointer { track.append($0, end: at, isSpeech: speaks) }
            }
        }
        return track
    }

    func testAVoiceThatBeginsMuchLouderThanTheTalkBeforeItIsNoticed() {
        let others = Self.speech(3, 1_500), user = Self.speech(0.3, 6_000, seed: 4)
        let now = Int64(others.count + user.count)
        XCTAssertEqual(track(others, user).louderVoice(now: now, earliest: 0), now - 13 * 320)
        XCTAssertNil(track(Self.speech(3, 5_000), user).louderVoice(now: now, earliest: 0), "the same voice goes on")
        XCTAssertNil(track(quiet(3), user).louderVoice(now: now, earliest: 0), "after silence nothing has to be left out")
        XCTAssertNil(track(others, user).louderVoice(now: now, earliest: Int64(others.count - 3_200)), "hardly anything was said before")
    }

    /// "Benson, open the calendar", and somebody across the room goes on: nothing is opened early for their words.
    func testAQuieterVoiceAfterAPauseIsSomebodyElse() {
        func ends(_ parts: [Int16]...) -> Bool {
            var track = LoudnessTrack()
            let all = parts.flatMap { $0 }
            all.withUnsafeBufferPointer { track.append($0, end: Int64(all.count), isSpeech: true) }
            return track.endsWithSomebodyElse(from: 0, to: Int64(all.count))
        }
        let user = Self.speech(1.5, 6_000), others = Self.speech(1, 1_800, seed: 3)
        XCTAssertTrue(ends(user, quiet(0.4), others))
        XCTAssertFalse(ends(user, quiet(0.4), Self.speech(1, 5_000, seed: 3)), "the user goes on")
        XCTAssertFalse(ends(user, quiet(0.4), Self.speech(1, 3_300, seed: 3)), "a little softer may still be the user")
        XCTAssertFalse(ends(others, quiet(0.4), user), "the user spoke last")
        XCTAssertFalse(ends(user))
        XCTAssertFalse(ends(user, quiet(1)))
        XCTAssertFalse(ends(others), "nobody to compare with")
        XCTAssertFalse(ends(quiet(1)))
    }

    /// What anybody says right after their last words goes with them.
    func testWhoWasLeftOutMayGoOn() {
        let others = OthersHeard(loudness: -36, until: 100)
        XCTAssertTrue(others.goOn(-36, from: 100.5))
        XCTAssertTrue(others.goOn(-41, from: 102.9), "a word can be softer")
        XCTAssertTrue(others.goOn(-34, from: 100.2))
        XCTAssertFalse(others.goOn(-30, from: 100.5), "a louder voice")
        XCTAssertFalse(others.goOn(-36, from: 103.5), "too long ago")
    }

    func testAPauseInACommandIsAPauseAlsoWhileSomebodyElseTalks() {
        func pause(below: Float) -> Double {
            var front = FrontVoice()
            var now = 100.0, pause = 0.0
            for _ in 0..<100 { now += 0.02; XCTAssertNil(front.isSomebodyElse(rms: 0.1, isSpeech: true, pauseBelow: below, now: now)) }
            let last = now
            for _ in 0..<25 {
                now += 0.02
                if let stopped = front.isSomebodyElse(rms: 0.012, isSpeech: true, pauseBelow: below, now: now) {
                    XCTAssertEqual(stopped, last, accuracy: 0.001)
                    pause = now - stopped
                }
            }
            return pause
        }
        XCTAssertEqual(pause(below: 0.02), 0.5, accuracy: 0.03)
        XCTAssertEqual(pause(below: 0), 0, "as before, when it is not known yet how loud the user is")
    }
}
