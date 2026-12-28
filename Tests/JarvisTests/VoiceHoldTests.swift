import XCTest
@testable import JarvisCore

/// "Wait" and "no" while a task runs: speech holds new actions; a correction re-plans; anything else carries on.
final class VoiceHoldTests: XCTestCase {

    func testCorrectionsAndAnswersAreRecognized() {
        for text in ["no", "nope", "wait", "no the other one", "not that one", "the other one", "actually open the second one",
                     "hold on", "wait a second", "yes", "yeah", "ok", "the blue one", "um no", "benson stop scrolling",
                     "go back", "never mind", "wrong one", "the first one", "instead use safari"] {
            XCTAssertTrue(VoiceHoldPolicy.startsLikeCorrection(text), text)
        }
        for text in ["did you see the game", "I think we should leave", "she said the meeting moved", "good morning",
                     "yeah so anyway I told him", "okay we need to talk about the budget", "how are you doing today",
                     "I told Benson about it yesterday"] {
            XCTAssertFalse(VoiceHoldPolicy.startsLikeCorrection(text), text)
        }
    }

    func testShortCorrectionsPassTheShortWordGate() {
        XCTAssertTrue(VoiceHoldPolicy.isShortCorrection("no"))
        XCTAssertTrue(VoiceHoldPolicy.isShortCorrection("yes"))
        XCTAssertTrue(VoiceHoldPolicy.isShortCorrection("not that one"))
        XCTAssertFalse(VoiceHoldPolicy.isShortCorrection("top"), "a lone word that is no cue stays dropped")
        XCTAssertFalse(VoiceHoldPolicy.isShortCorrection("uh"))
        XCTAssertFalse(VoiceHoldPolicy.isShortCorrection("no I want you to open the report in numbers please"))
        // All the way to the task: the last look for noise dropped them again.
        for answer in ["no", "No.", "yes", "okay", "wait"] {
            XCTAssertFalse(WakeAndSTTManager.isNoiseMidTask(answer, wakeWord: "benson"), answer)
        }
        for noise in ["um", "uh", "hmm", "Benson", "or"] {
            XCTAssertTrue(WakeAndSTTManager.isNoiseMidTask(noise, wakeWord: "benson"), noise)
        }
    }

    func testNoiseWithoutWordsCarriesOn() {
        XCTAssertEqual(VoiceHoldPolicy.decide(utterance: "", heldMs: 300, ended: false), .hold)
        XCTAssertEqual(VoiceHoldPolicy.decide(utterance: "", heldMs: VoiceHoldPolicy.noWordsReleaseMs, ended: false), .release("no words"))
        XCTAssertEqual(VoiceHoldPolicy.decide(utterance: "um", heldMs: 1000, ended: false), .release("no words"))
    }

    func testOtherSpeechCarriesOnAfterAFewWords() {
        XCTAssertEqual(VoiceHoldPolicy.decide(utterance: "did you", heldMs: 600, ended: false), .hold)
        XCTAssertEqual(VoiceHoldPolicy.decide(utterance: "did you see", heldMs: 900, ended: false), .release("not a correction"))
        XCTAssertEqual(VoiceHoldPolicy.decide(utterance: "thanks", heldMs: 1500, ended: true), .release("not a correction"))
        XCTAssertEqual(VoiceHoldPolicy.decide(utterance: "hmm", heldMs: 400, ended: false), .hold)
    }

    func testACorrectionHoldsUntilItEndsThenRedirects() {
        XCTAssertEqual(VoiceHoldPolicy.decide(utterance: "no the other", heldMs: 900, ended: false), .hold)
        XCTAssertEqual(VoiceHoldPolicy.decide(utterance: "no the other one", heldMs: 1800, ended: true), .redirect)
        XCTAssertEqual(VoiceHoldPolicy.decide(utterance: "wait", heldMs: 1400, ended: true), .redirect)
        // A correction that never ends still re-plans, at the cap.
        XCTAssertEqual(VoiceHoldPolicy.decide(utterance: "actually", heldMs: VoiceHoldPolicy.maxCorrectionHoldMs, ended: false), .redirect)
    }

    func testAnAnswerWordOnlyCountsWhenTheUtteranceIsShort() {
        XCTAssertEqual(VoiceHoldPolicy.decide(utterance: "yeah", heldMs: 500, ended: false), .hold)
        XCTAssertEqual(VoiceHoldPolicy.decide(utterance: "yeah", heldMs: 1300, ended: true), .redirect)
        XCTAssertEqual(VoiceHoldPolicy.decide(utterance: "yeah so anyway", heldMs: 1100, ended: false), .release("not a correction"))
    }

    func testTalkAboutBensonIsNotACorrection() {
        XCTAssertEqual(VoiceHoldPolicy.decide(utterance: "I told Benson about it yesterday", heldMs: 1500, ended: false), .release("not a correction"))
        XCTAssertEqual(VoiceHoldPolicy.decide(utterance: "benson the other one", heldMs: 1500, ended: true), .redirect)
    }

    func testWithoutOpenMicOnlyTheWakeWordSteers() {
        XCTAssertEqual(VoiceHoldPolicy.decide(utterance: "no the other one", heldMs: 1500, ended: false, wakeWordRequired: true), .release("not a correction"))
        XCTAssertEqual(VoiceHoldPolicy.decide(utterance: "benson no the other one", heldMs: 1500, ended: true, wakeWordRequired: true), .redirect)
    }

    func testThirdPersonSpeechCarriesOn() {
        XCTAssertEqual(VoiceHoldPolicy.decide(utterance: "if I say benson open youtube", heldMs: 900, ended: false), .release("not meant for Benson"))
    }

    func testTheTopBarSaysListeningWhileHolding() {
        func title(_ phase: JarvisPhase, holding: Bool) -> String {
            StatusPillController.resolvedStatusTitle(
                phase: phase, liveStatusText: "Clicking", isScreenRecording: false, recordingCountdown: nil,
                isGuideActive: false, guideProgressLabel: "", isHoldingForVoice: holding
            )
        }
        XCTAssertEqual(title(.acting, holding: true), "Listening")
        XCTAssertEqual(title(.thinking, holding: true), "Listening")
        XCTAssertEqual(title(.acting, holding: false), "Clicking")
        XCTAssertEqual(title(.confirming, holding: true), "Waiting for you", "a confirmation card keeps its own label")
    }

    // MARK: When a hold starts

    func testSoundWithoutWordsNeverStartsAHold() {
        XCTAssertFalse(VoiceHoldPolicy.shouldStartHold(heard: "", onsetMsAfterCommit: nil), "a voice-activity onset alone")
        XCTAssertFalse(VoiceHoldPolicy.shouldStartHold(heard: "um", onsetMsAfterCommit: nil))
        XCTAssertFalse(VoiceHoldPolicy.shouldStartHold(heard: "uh hmm", onsetMsAfterCommit: 3000), "fillers are no words")
        XCTAssertFalse(VoiceHoldPolicy.shouldStartHold(heard: "a", onsetMsAfterCommit: 3000), "single letters come out of noise")
        XCTAssertTrue(VoiceHoldPolicy.shouldStartHold(heard: "no", onsetMsAfterCommit: nil))
        XCTAssertTrue(VoiceHoldPolicy.shouldStartHold(heard: "did", onsetMsAfterCommit: 3000), "a real word may still turn into a correction")
    }

    func testTheCommandsOwnTailStartsNothing() {
        XCTAssertFalse(VoiceHoldPolicy.shouldStartHold(heard: "beats", onsetMsAfterCommit: 150), "the command's last word again")
        XCTAssertFalse(VoiceHoldPolicy.shouldStartHold(heard: "please", onsetMsAfterCommit: 300))
        XCTAssertFalse(VoiceHoldPolicy.shouldStartHold(heard: "and play lofi", onsetMsAfterCommit: 400))
        XCTAssertFalse(VoiceHoldPolicy.shouldStartHold(heard: "thanks", onsetMsAfterCommit: -50), "speech from before the commit")
        // A correction right after the command still holds at its first word.
        XCTAssertTrue(VoiceHoldPolicy.shouldStartHold(heard: "no", onsetMsAfterCommit: 200))
        XCTAssertTrue(VoiceHoldPolicy.shouldStartHold(heard: "wait", onsetMsAfterCommit: 100))
        XCTAssertTrue(VoiceHoldPolicy.shouldStartHold(heard: "the other one", onsetMsAfterCommit: 300))
        XCTAssertTrue(VoiceHoldPolicy.shouldStartHold(heard: "benson the other one", onsetMsAfterCommit: 300))
        // Later speech is no tail.
        XCTAssertTrue(VoiceHoldPolicy.shouldStartHold(heard: "beats", onsetMsAfterCommit: VoiceHoldPolicy.commandTailMs))
    }

    func testChatterAlreadyUnderWayStartsNothing() {
        XCTAssertFalse(VoiceHoldPolicy.shouldStartHold(heard: "did you see the game", onsetMsAfterCommit: nil), "it would carry on at once")
        XCTAssertTrue(VoiceHoldPolicy.shouldStartHold(heard: "no I meant the other one", onsetMsAfterCommit: nil))
    }

    func testWithoutOpenMicOnlyTheWakeWordStartsAHold() {
        XCTAssertFalse(VoiceHoldPolicy.shouldStartHold(heard: "no the other one", onsetMsAfterCommit: nil, wakeWordRequired: true))
        XCTAssertTrue(VoiceHoldPolicy.shouldStartHold(heard: "benson", onsetMsAfterCommit: nil, wakeWordRequired: true))
        XCTAssertTrue(VoiceHoldPolicy.shouldStartHold(heard: "benson no", onsetMsAfterCommit: nil, wakeWordRequired: true))
    }

    // MARK: A new instruction

    /// Every state from the first word to the last: new actions wait, and the end leads to a new plan.
    private func assertHoldsToTheEnd(_ text: String, file: StaticString = #filePath, line: UInt = #line) {
        let words = text.split(separator: " ")
        for n in 1...words.count {
            let partial = words.prefix(n).joined(separator: " ")
            XCTAssertEqual(VoiceHoldPolicy.decide(utterance: partial, heldMs: n * 280, ended: false), .hold,
                           "\"\(partial)\" of \"\(text)\"", file: file, line: line)
        }
        XCTAssertEqual(VoiceHoldPolicy.decide(utterance: text, heldMs: words.count * 280 + 800, ended: true), .redirect, text, file: file, line: line)
    }

    func testANewInstructionHoldsUntilTheSentenceEnds() {
        for text in ["open Spotify instead", "search for flights to Rome", "can you close the window on the left",
                     "okay now scroll down to the reviews", "I want you to reply to Emma first", "please find the invoice from March",
                     "just click the second result", "also download the attachment", "sorry use the other account"] {
            assertHoldsToTheEnd(text)
        }
    }

    func testAnInstructionHeardInOnePieceStillStartsAHold() {
        XCTAssertTrue(VoiceHoldPolicy.shouldStartHold(heard: "open Spotify instead", onsetMsAfterCommit: nil))
        XCTAssertTrue(VoiceHoldPolicy.shouldStartHold(heard: "can you go to the other tab", onsetMsAfterCommit: 4000))
        XCTAssertFalse(VoiceHoldPolicy.shouldStartHold(heard: "open Spotify instead", onsetMsAfterCommit: nil, wakeWordRequired: true))
    }

    func testAnInstructionThatNeverEndsLetsGoAtTheCap() {
        let long = "write a letter to Sam that says"
        XCTAssertEqual(VoiceHoldPolicy.decide(utterance: long, heldMs: VoiceHoldPolicy.maxCorrectionHoldMs - 100, ended: false), .hold)
        XCTAssertEqual(VoiceHoldPolicy.decide(utterance: long, heldMs: VoiceHoldPolicy.maxCorrectionHoldMs, ended: false), .release("held too long"))
    }

    func testTalkThatOnlyStartsLikeAnInstructionCarriesOn() {
        for text in ["look I told him already", "right so today we", "yeah so anyway I", "I want a sandwich", "I would like that very much",
                     "okay we need to talk"] {
            let words = text.split(separator: " ")
            let released = (1...words.count).first { n in
                VoiceHoldPolicy.decide(utterance: words.prefix(n).joined(separator: " "), heldMs: n * 280, ended: false) != .hold
            }
            XCTAssertNotNil(released, text)
            XCTAssertLessThanOrEqual(released ?? 99, 5, text)
        }
        XCTAssertEqual(VoiceHoldPolicy.decide(utterance: "open Spotify instead", heldMs: 900, ended: false, wakeWordRequired: true),
                       .release("not a correction"), "without open mic only the wake word steers")
    }

    /// Sentences written after the rule was done and not used to shape it.
    func testInstructionsAndTalkTheRuleWasNotWrittenFor() {
        for text in ["play some jazz in the kitchen", "zoom in on the map of Berlin", "could you translate the last paragraph into Spanish",
                     "turn the brightness down a bit", "now switch to the second tab", "take me to the checkout page",
                     "mute the meeting while I talk", "actually could you sort them by price", "and then email it to Emma",
                     "yeah so can you open the other document", "set a timer for twelve minutes", "wait no drag it to the left side",
                     "I'd like you to compare both offers", "maybe try the one below it", "hey could you rename that folder to invoices"] {
            let hold = VoiceRegressionHarness.replayVoiceHold(text)
            XCTAssertTrue(hold.redirected, text)
            XCTAssertFalse(hold.releasedMidSentence, text)
        }
        for text in ["Sam is coming over at eight", "what do you want for dinner tonight", "I was just about to call you",
                     "she never opens her emails", "we should open a window in here", "so I said close the door behind you",
                     "it started raining so we went home", "you can play outside after lunch", "my phone was on mute all day",
                     "the bus was full again this morning", "have you seen my keys anywhere", "yesterday he sent me the wrong address",
                     "look we need to talk about this", "right so the meeting is at ten", "good luck with the exam tomorrow"] {
            let hold = VoiceRegressionHarness.replayVoiceHold(text)
            XCTAssertFalse(hold.redirected, text)
            XCTAssertLessThanOrEqual(hold.heldMs, 1500, text)
        }
    }

    /// "Open the ... settings page": the pause is long enough to count as the end, then the speaker goes on.
    func testAPauseInTheMiddleDoesNotEndTheHold() {
        for text in ["open the settings page of this app", "no the other one next to it"] {
            let words = text.split(separator: " ").count
            let paused = VoiceRegressionHarness.replayVoiceHold(text, gapsMs: [120, 1300] + Array(repeating: 500, count: words - 3))
            XCTAssertTrue(paused.redirected, text)
            XCTAssertFalse(paused.releasedMidSentence, text)
        }
    }

    // MARK: Replay

    func testReplayTimesTheHold() {
        let noise = VoiceRegressionHarness.replayVoiceHold("")
        XCTAssertFalse(noise.redirected)
        XCTAssertEqual(noise.heldMs, 0, "noise starts no hold")
        XCTAssertEqual(VoiceRegressionHarness.replayVoiceHold("", holdStartsOnWords: false).heldMs, VoiceHoldPolicy.noWordsReleaseMs,
                       "the old rule held about a second on noise")
        let chat = VoiceRegressionHarness.replayVoiceHold("did you see the game last night")
        XCTAssertFalse(chat.redirected)
        XCTAssertLessThanOrEqual(chat.heldMs, 800, "three words in, Benson carries on")
        let fix = VoiceRegressionHarness.replayVoiceHold("no the other one")
        XCTAssertTrue(fix.redirected)
        let quickFix = VoiceRegressionHarness.replayVoiceHold("no", onsetMsAfterCommit: 200)
        XCTAssertTrue(quickFix.redirected, "a correction right after the command still re-plans")
        let tail = VoiceRegressionHarness.replayVoiceHold("please", onsetMsAfterCommit: 250)
        XCTAssertEqual(tail.heldMs, 0, "the command's own tail holds nothing")
        XCTAssertGreaterThan(VoiceRegressionHarness.replayVoiceHold("please", onsetMsAfterCommit: 250, holdStartsOnWords: false).heldMs, 900)
    }

    /// False holds on the shared voice corpus: nothing said to someone else (or about Benson) reads as a
    /// correction, and it holds actions for about a second at most. Noise and the tail of the command just given
    /// hold nothing at all.
    func testCorpusFalseHolds() throws {
        let url = URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("Resources/Shared/\(VoiceRegressionHarness.corpusFileName)")
        let corpus = try VoiceRegressionHarness.decodeCorpus(try Data(contentsOf: url))
        let before = VoiceRegressionHarness.holdReport(corpus, holdStartsOnWords: false)
        let report = VoiceRegressionHarness.holdReport(corpus)
        print("VOICEHOLD before (onset starts the hold): \(before.summary)")
        print("VOICEHOLD after (first word starts the hold): \(report.summary)")
        XCTAssertEqual(report.falseRedirects, [], "speech not meant for Benson read as a correction")
        XCTAssertLessThanOrEqual(report.notForBensonMaxMs, 1500)
        // New instructions said mid-task are for Benson: actions wait until the sentence ends and its text has
        // arrived. The longest is one of eight words with a thinking pause of over a second.
        XCTAssertLessThanOrEqual(report.commandsMaxMs, 7000)
        // Questions change nothing about the running task and keep the short hold.
        XCTAssertEqual(report.commandsCutOff, ["what does that mean", "what is this error on line twelve"])
        XCTAssertEqual(report.noiseHolds, 0, "noise and the command's own tail must not hold actions")
        XCTAssertEqual(before.noiseHolds, before.noiseCount, "the old rule held on every one of them")
        XCTAssertLessThanOrEqual(report.notForBensonP50Ms, before.notForBensonP50Ms)
        XCTAssertLessThanOrEqual(report.commandsP50Ms, before.commandsP50Ms)
        // The corrections in the corpus's open-mic list still read as corrections.
        for text in corpus.openMicCommands where ["no the other one", "the blue one"].contains(text) {
            XCTAssertTrue(VoiceRegressionHarness.replayVoiceHold(text).redirected, text)
        }
    }
}
