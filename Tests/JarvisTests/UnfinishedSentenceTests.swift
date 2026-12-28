import Foundation
import XCTest
@testable import JarvisCore

/// A pause in the middle of a sentence: what counts as the rest of it, and that nothing runs before it is over.
final class UnfinishedSentenceTests: XCTestCase {
    /// It reads like talk about someone or something else, because it is what the message says. So it goes by who says it
    /// and how soon, never by the words before it or its own.
    func testTheRestOfAMessageNeedsNoName() {
        for gap in [0.0, 1.6, 2.0, 2.8] { XCTAssertTrue(WakeAndSTTManager.isTheRest(gap: gap, isTheCaller: true), "\(gap) s") }
        XCTAssertFalse(WakeAndSTTManager.isTheRest(gap: 12, isTheCaller: true), "too late to be the same sentence")
        XCTAssertFalse(WakeAndSTTManager.isTheRest(gap: 0.5, isTheCaller: false), "somebody else, or a voice that is not known")
        XCTAssertGreaterThan(WakeAndSTTManager.restSeconds, WakeAndSTTManager.continuationMergeWindowSeconds)
    }

    func testOnlyAVoiceThatIsKnownIsTheCallers() {
        var caller = CallerVoice()
        let own = CallerVoice.Heard(voice: [1, 0, 0], seconds: 2), other = CallerVoice.Heard(voice: [0, 1, 0], seconds: 2)
        XCTAssertFalse(caller.isTheCaller(own), "nobody called yet")
        caller.took(own, called: true)
        XCTAssertTrue(caller.isTheCaller(own))
        XCTAssertFalse(caller.isTheCaller(other))
        XCTAssertFalse(caller.isTheCaller(nil), "too little was said to know it")
    }

    /// The recognizer can write the end of a command once more while the voice pack is still at it.
    func testALateUpdateThatRepeatsTheCommandAddsNothing() throws {
        func update(_ text: String) -> EarlybirdUpdate { EarlybirdUpdate(time: 1, text: text, words: [], guess: []) }
        let repeated = try XCTUnwrap(LateWords(update("benson water the plants on the"), generation: 4))
        XCTAssertFalse(repeated.wereSaidAfterCommand(heardSpeechSince: false, generationNow: 4), "nobody has spoken since")
        XCTAssertFalse(repeated.wereSaidAfterCommand(heardSpeechSince: true, generationNow: 5), "a sound came after it, and the recognizer has started over")
        let more = try XCTUnwrap(LateWords(update("and close the window"), generation: 5))
        XCTAssertTrue(more.wereSaidAfterCommand(heardSpeechSince: true, generationNow: 5))
        XCTAssertNil(LateWords(update(""), generation: 5))
    }

    // MARK: - Nothing runs while the user is still talking

    func testALongSentenceHoldsUntilItEnds() {
        let rest = "and then we should look at the second page as well since the numbers there do not match the ones on the first"
        for heldMs in stride(from: 1_000, through: 45_000, by: 4_000) {
            XCTAssertEqual(VoiceHoldPolicy.decide(utterance: rest, heldMs: heldMs, ended: false, continuesCommand: true), .hold, "\(heldMs) ms")
            XCTAssertEqual(VoiceHoldPolicy.decide(utterance: "no wait \(rest)", heldMs: heldMs, ended: false), .hold, "\(heldMs) ms")
            XCTAssertTrue(VoiceHoldPolicy.continuesAfterPause(heldMs: heldMs))
        }
        XCTAssertEqual(VoiceHoldPolicy.decide(utterance: rest, heldMs: 30_000, ended: true, continuesCommand: true), .redirect)
        XCTAssertGreaterThan(VoiceHoldPolicy.openSentenceGraceSeconds, VoiceHoldPolicy.steeringGraceSeconds)
    }
}
