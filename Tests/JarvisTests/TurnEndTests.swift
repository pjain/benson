import XCTest
@testable import JarvisCore

/// When a turn ends: the end of speech counted from the audio, and the fallback timer.
final class TurnEndTests: XCTestCase {

    func testTheWindowsAndLinuxLexiconIsTheSame() throws {
        let windows = VoiceLexicon.repoSharedDirectory.deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("windows/resources/Shared/voice-lexicon.json")
        XCTAssertEqual(try Data(contentsOf: VoiceLexicon.repoSharedDirectory.appendingPathComponent("voice-lexicon.json")),
                       try Data(contentsOf: windows))
    }

    // MARK: - Fallback timer

    func testTheFallbackTimerStandsBackWhilePausesAreHeard() {
        func more(pause: Int = 0, heard: Int = 9_999, target: Int = 460, resumed: Int? = nil, text: Int = 850, fallback: Int = 850) -> Int? {
            VoiceEndpointPolicy.fallbackExtensionMs(
                pauseMs: pause, msSincePauseHeard: heard, targetMs: target, msSinceResumed: resumed, msSinceText: text, fallbackMs: fallback)
        }
        XCTAssertEqual(more(pause: 360, heard: 20), 200, "a pause that is still too short runs on")
        XCTAssertEqual(more(resumed: 100), 750, "the speaker went on and the words are not here yet")
        XCTAssertNil(more(), "a loud room: no pause was ever heard")
        XCTAssertNil(more(pause: 470, heard: 20), "the pause is long enough")
        XCTAssertNil(more(resumed: 900, text: 1_700), "a noise, not words")
        XCTAssertNil(more(pause: 200, heard: 20, text: 1_900), "sounds that come and go never hold a command for long")
        XCTAssertEqual(more(pause: 1_000, heard: 20, target: 2_200, text: 2_500, fallback: 850), 1_300, "words that must go on keep their wait")
    }

    // MARK: - Speech during the hand-over

    func testWhatWasSaidDuringTheHandOverIsHeardToo() {
        func start(muted: Int64 = 0, committed: Int64 = 48_000, speech: Int64) -> Int64? {
            WakeAndSTTManager.startOfWhatFollowed(mutedUntil: muted, committedUntil: committed, lastSpeech: speech)
        }
        XCTAssertEqual(start(speech: 52_800), 48_000, "went on while the command was handed over")
        XCTAssertEqual(start(muted: 50_000, speech: 52_800), 50_000, "Benson's own sound is left out")
        XCTAssertNil(start(speech: 48_000))
        XCTAssertNil(start(speech: 31_000))
        XCTAssertNil(start(muted: 60_000, speech: 52_800))
    }

    func testASoundAfterTheCommandAddsNothing() {
        XCTAssertTrue(WakeAndSTTManager.addsNothing(to: "Open het bericht.", "open het bericht"))
        XCTAssertTrue(WakeAndSTTManager.addsNothing(to: "¿Qué hora es?", "Qué hora es"))
        XCTAssertFalse(WakeAndSTTManager.addsNothing(to: "Open het bericht.", "Open het bericht van de school."))
        XCTAssertFalse(WakeAndSTTManager.addsNothing(to: "Remind me", "Remind Lee"))
    }

    func testTheBeginningIsHeardAgainOnlyWhenItIsStillThere() {
        func whole(end: Int64 = 90_000, usableFrom: Int64 = 0) -> Bool {
            WakeAndSTTManager.isWhole(commandStart: 1_000, end: end, usableFrom: usableFrom, kept: 262_144)
        }
        XCTAssertTrue(whole())
        XCTAssertTrue(whole(usableFrom: 1_000))
        XCTAssertFalse(whole(usableFrom: 40_000), "Benson's own sound, or others who talked, came in between")
        XCTAssertFalse(whole(end: 300_000), "too long ago")
    }

    // MARK: - End of speech from the audio

    func testQuietAudioEndsSpeechBeforeSileroSaysSo() {
        func quiet(_ rms: Float, after seconds: Double, probability: Float = 0.99, blockEndedAfter block: Double = 0.05) -> Bool {
            WakeAndSTTManager.hasGoneQuiet(
                rms: rms, hold: 0.002, lastLoudAt: 100, now: 100 + seconds,
                silero: .init(isReady: true, isVoiceActive: true, probability: probability, updatedAt: 100 + block))
        }
        XCTAssertTrue(quiet(0.0005, after: 0.16), "Silero's block still holds the last word")
        XCTAssertTrue(quiet(0.0005, after: 0.10), "a pause begins")
        XCTAssertFalse(quiet(0.0005, after: 0.06), "a gap between two words")
        XCTAssertFalse(quiet(0.0100, after: 0.16), "loud again")
        XCTAssertFalse(quiet(0.0005, after: 0.40, probability: 0.9, blockEndedAfter: 0.38), "a soft voice that Silero still hears")
        XCTAssertTrue(quiet(0.0005, after: 0.40, probability: 0.05, blockEndedAfter: 0.38))
        XCTAssertFalse(WakeAndSTTManager.hasGoneQuiet(
            rms: 0, hold: 0.002, lastLoudAt: 0, now: 100, silero: .init(isReady: true, isVoiceActive: true, probability: 1, updatedAt: 100)))
    }
}
