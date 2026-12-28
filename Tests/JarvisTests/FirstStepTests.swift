import Foundation
import os
import XCTest
@testable import JarvisCore

/// What may happen before the model has seen the page or the final words are in: a page that is still opening, a draft
/// of the first step, and instant searches.
final class FirstStepTests: XCTestCase {
    private func step(_ op: String, _ target: String? = nil) -> ActionStep { ActionStep(op: op, target: target) }

    // MARK: - A page that is still opening

    func testOnlyStepsThatNeedNoPageRunBeforeItIsThere() {
        for op in ["open_url", "open_app", "web_search", "fetch_url"] { XCTAssertTrue(OpeningPagePolicy.runsUnseen(op), op) }
        for op in ["click", "press", "ax_press", "ocr_click", "type_text", "ax_set_value", "key", "hotkey", "scroll", "drag", "cdp_eval", "run_shell"] {
            XCTAssertFalse(OpeningPagePolicy.runsUnseen(op), op)
        }
    }

    func testADirectAddressRunsAndFinishes() {
        let plan = OpeningPagePolicy.runnable(ModelPlanResponse(actions: [step("open_url"), step("wait_for")], done: true, expect: "Canal"))
        XCTAssertEqual(plan.actions.map(\.op), ["open_url"])
        XCTAssertTrue(plan.done)
        XCTAssertFalse(plan.need_screenshot)
        XCTAssertEqual(plan.expect, "Canal")
    }

    func testAStepForAnUnseenPageIsDroppedAndTheModelLooks() {
        let blind = OpeningPagePolicy.runnable(ModelPlanResponse(say: "Starred it.", actions: [step("wait_ms"), step("click")], done: true, expect: "Starred"))
        XCTAssertTrue(blind.actions.isEmpty)
        XCTAssertFalse(blind.done)
        XCTAssertTrue(blind.need_screenshot)
        XCTAssertNil(blind.say)
        XCTAssertNil(blind.expect)

        let mixed = OpeningPagePolicy.runnable(ModelPlanResponse(actions: [step("open_url"), step("press", "Buy now"), step("open_url")], done: true))
        XCTAssertEqual(mixed.actions.map(\.op), ["open_url"], "nothing after the dropped step runs either")
        XCTAssertFalse(mixed.done)
    }

    func testAnAnswerThatOnlyWantsToLookGetsTheLook() {
        let plan = OpeningPagePolicy.runnable(ModelPlanResponse(actions: [], done: false))
        XCTAssertTrue(plan.need_screenshot)
        let answer = OpeningPagePolicy.runnable(ModelPlanResponse(say: "It opened in 1914.", actions: [], done: true))
        XCTAssertFalse(answer.need_screenshot)
        XCTAssertEqual(answer.say, "It opened in 1914.")
        XCTAssertTrue(OpeningPagePolicy.runnable(ModelPlanResponse(done: true, ignore: true)).ignore)
    }

    func testStreamedStepsStopAtTheFirstThatNeedsThePage() {
        let gate = OpenMicActionGate(open: true, pageUnseen: true)
        XCTAssertTrue(gate.offer(step("wait_for")).isEmpty)
        XCTAssertEqual(gate.offer(step("open_url")).map(\.op), ["open_url"])
        XCTAssertTrue(gate.offer(step("press", "Send")).isEmpty)
        XCTAssertTrue(gate.offer(step("open_url")).isEmpty)

        let held = OpenMicActionGate(open: false, pageUnseen: true)
        XCTAssertTrue(held.offer(step("open_url")).isEmpty)
        XCTAssertTrue(held.offer(step("click")).isEmpty)
        XCTAssertEqual(held.release().map(\.op), ["open_url"], "steps held for the open microphone are kept")

        let seen = OpenMicActionGate(open: true)
        XCTAssertEqual(seen.offer(step("press", "Send")).map(\.op), ["press"])
    }

    @MainActor
    func testAPageThatComesAtOnceDropsTheAnswerAndALateOneDoesNot() async {
        func isDropped(pageAfterMs: UInt64, opens: Bool = true, isUsed: Bool = false) async -> Bool {
            let answer = IncomingAnswer()
            let page = Task<ToolExecResult, Never> {
                try? await Task.sleep(nanoseconds: pageAfterMs * 1_000_000)
                return ToolExecResult(ok: opens, output: "")
            }
            answer.watch(page, forMs: 400)
            if isUsed { answer.use() }
            _ = await page.value
            try? await Task.sleep(nanoseconds: 50_000_000)
            return answer.isDropped
        }
        let soon = await isDropped(pageAfterMs: 20), late = await isDropped(pageAfterMs: 600)
        let failed = await isDropped(pageAfterMs: 20, opens: false), used = await isDropped(pageAfterMs: 20, isUsed: true)
        XCTAssertTrue(soon, "the model is asked again with the page in view")
        XCTAssertFalse(late, "the answer that is on its way comes sooner than a new one")
        XCTAssertFalse(failed)
        XCTAssertFalse(used, "what has begun is finished first")
    }

    func testTheNoteNamesThePageAndForbidsOpeningItAgain() {
        let note = OpeningPagePolicy.note(for: "Etsy (https://www.etsy.com)")
        XCTAssertTrue(note.contains("Etsy (https://www.etsy.com)"))
        XCTAssertTrue(note.contains("DO NOT open that same page again"))
        XCTAssertTrue(note.contains("more_steps:true"))
        let split = TaskStateLedger.partitionResults([OpeningPagePolicy.arrivalNote(label: "Etsy", ok: true), OpeningPagePolicy.arrivalNote(label: "Etsy", ok: false)])
        XCTAssertEqual(split.trustedStatus, ["OK open_url", "ERR open_url"])
    }

    // MARK: - Drafts

    func testADraftNeedsTheSameWordsSpelledTheSame() {
        let key = JarvisOrchestrator.draftKey(for:)
        XCTAssertEqual(key("open the lease, and scroll to page four"), key("Open the lease and scroll to page four."))
        XCTAssertEqual(key("What\u{2019}s on today?"), key("what's on today"))
        XCTAssertNotEqual(key("tell Bo the desk's here"), key("Tell Bo the desks here"))
        XCTAssertNotEqual(key("write to priya"), key("write to Priya"))
        XCTAssertNotEqual(key("send it to Ann"), key("send it to Anna"))
        XCTAssertNotEqual(key("delete the first"), key("delete the first two"))
        XCTAssertNotEqual(key("pay 10.50"), key("pay 1050"))
    }

    func testADraftDoesNothingUntilItsWordsAreConfirmed() {
        let ran = OSAllocatedUnfairLock(initialState: [String]())
        let dropped = SpeculativeStreamBridge()
        for op in ["press", "type_text", "key", "open_url"] { dropped.onStep(step(op)) }
        dropped.cancel()
        dropped.onStep(step("press", "Send"))
        dropped.promote(to: { s in ran.withLock { $0.append(s.op) } })
        XCTAssertEqual(ran.withLock { $0 }, [], "a draft for other words never runs, not even when it is promoted late")

        let used = SpeculativeStreamBridge()
        used.onStep(step("press"))
        XCTAssertEqual(ran.withLock { $0 }, [])
        used.promote(to: { s in ran.withLock { $0.append(s.op) } })
        used.onStep(step("key"))
        XCTAssertEqual(ran.withLock { $0 }, ["press", "key"])
    }

    // MARK: - Instant searches

    func testASearchIsInstantOnlyWhenItIsTheWholeRequest() {
        for whole in ["search youtube for whale songs", "go to reddit and search for bike repair", "google how tall is K2", "search Wikipedia for Marie Curie."] {
            XCTAssertNotNil(JarvisOrchestrator.resolveDirectSearchURL(from: whole), whole)
        }
        for more in ["open YouTube and play the newest cooking video", "go to YouTube and play whale songs", "search youtube for whale songs and start the second one",
                     "search amazon for a kettle, then put the cheapest in my cart", "google the weather in Oslo and read it to me",
                     "search wikipedia for Marie Curie. Open the page about her prizes", "search reddit for salt and pepper"] {
            XCTAssertNil(JarvisOrchestrator.resolveDirectSearchURL(from: more), more)
        }
    }

    func testAnUnclearSearchIsNotCutInHalf() {
        XCTAssertNil(PageLoadPolicy.siteSearch(in: "go to Google Maps and find a petrol station"), "Maps is not Google")
        XCTAssertNil(PageLoadPolicy.siteSearch(in: "search Google Maps for a pharmacy"))
        XCTAssertNil(PageLoadPolicy.siteSearch(in: "open Reddit Recap and look up last year"))
        XCTAssertEqual(PageLoadPolicy.siteSearch(in: "go to youtube.com, search for knitting")?.query, "knitting")
        XCTAssertEqual(PageLoadPolicy.siteSearch(in: "please open Reddit and find bread recipes")?.query, "bread recipes")
        XCTAssertNil(PageLoadPolicy.siteSearch(in: "open YouTube and search for salt and pepper"), "the model decides what belongs together")
        XCTAssertEqual(PageLoadPolicy.siteSearch(in: "open YouTube and search for whale songs and play the first")?.query, "whale songs")
        XCTAssertEqual(PageLoadPolicy.siteSearch(in: "open YouTube and search for whale songs")?.query, "whale songs")
    }

    func testANameWithAnotherStepBehindItIsNotOpenedAsAName() {
        XCTAssertEqual(Tier0Phrases.namedTarget(fromCommand: "open critter"), "critter")
        XCTAssertNil(Tier0Phrases.namedTarget(fromCommand: "open critter and mute it"))
        XCTAssertNil(Tier0Phrases.namedTarget(fromCommand: "open critter, mute it"))
    }

    /// While a name is still being said, its first word alone must not open another site.
    func testAHalfHeardNameOpensNothing() {
        func opens(_ text: String) -> SpeculativeTarget? { WakeAndSTTManager.extractSpeculativeTarget(from: text) }
        XCTAssertNil(opens("go to google"))
        XCTAssertNil(opens("go to google doc"))
        XCTAssertNil(opens("go to google docs"))
        XCTAssertEqual(opens("go to google docs and"), .url("https://docs.google.com", label: "Google Docs"))
        XCTAssertNil(opens("open amazon mus"))
        XCTAssertEqual(opens("go to wikipedia and"), .url("https://en.wikipedia.org", label: "Wikipedia"))
        XCTAssertEqual(opens("pull up youtube search whale"), .url("https://youtube.com", label: "YouTube"))
    }

    /// What the last word is does not decide how long the command waits.
    func testACommandEndingInASmallWordIsNotHeldOpen() {
        let context = VoiceEndpointPolicy.Context(usingEarlybird: true, isSteering: false, isLiveDictating: false, isPureLiveScroll: false)
        func wait(_ text: String) -> Int { VoiceEndpointPolicy.targetSilenceMs(for: text, context: context) }
        for (ending, plain) in [("switch the subtitles on", "switch the subtitles over"), ("let everybody else in", "let everybody else go"),
                                ("which folder does this belong to", "which folder does this belong inside"),
                                ("tell me who this song is by", "tell me who this song is"), ("dim it and leave it on", "dim it and leave it"),
                                ("rename this folder and", "rename this folder now"), ("play the next", "play the song"), ("find the cheapest", "find the shop")] {
            XCTAssertEqual(wait(ending), wait(plain), ending)
            XCTAssertEqual(VoiceEndpointPolicy.fallbackSilenceMs(for: ending), VoiceEndpointPolicy.fallbackSilenceMs(for: plain), ending)
        }
        // "And" after a scroll leads on to something else, so the page does not scroll at once.
        XCTAssertTrue(VoiceEndpointPolicy.isCompleteInstantCommand("scroll down a bit"))
        XCTAssertFalse(VoiceEndpointPolicy.isCompleteInstantCommand("scroll down a bit and"))
    }

    func testADraftGoesAheadOfASiteThatIsOpening() {
        func opening(_ command: String, early: String) -> SpeculativeTarget? {
            guard let target = WakeAndSTTManager.extractSpeculativeTarget(from: early) else { XCTFail("no target in \(early)"); return nil }
            return JarvisOrchestrator.draftOpening(target, for: command)
        }
        XCTAssertNotNil(opening("go to Reddit and open my saved posts", early: "go to Reddit and"))
        XCTAssertNotNil(opening("open GitHub and show what is waiting for me", early: "open GitHub and"))
        XCTAssertNil(opening("read me the second message", early: "go to Reddit and"), "the site of another sentence")
        XCTAssertNil(opening("open YouTube and search for slow bread", early: "open YouTube and"), "Benson opens those results itself")
        XCTAssertNil(JarvisOrchestrator.draftOpening(.app("Notes"), for: "open Notes and write a list"), "an app has to be there first")
    }

    // MARK: Half a sentence, by the model's word

    func testNothingAfterKeepListeningPasses() {
        let gate = OpenMicActionGate(open: true)
        XCTAssertTrue(gate.offer(ActionStep(op: SpokenPause.op)).isEmpty)
        XCTAssertTrue(gate.offer(ActionStep(op: "press", label: "Send")).isEmpty)
        XCTAssertTrue(gate.release().isEmpty)

        let plan = ModelPlanResponse(actions: [ActionStep(op: SpokenPause.op), ActionStep(op: "key", key: "return")], done: false)
        XCTAssertTrue(SpokenPause.asksToKeepListening(plan))
        XCTAssertEqual(SpokenPause.withoutWaiting(plan).actions.map(\.op), ["key"])
        XCTAssertFalse(SpokenPause.withoutWaiting(plan).done)
    }

    // The step is in the schema, so it can come for a typed command too: that is asked about once more, and never waits.
    func testTheModelCanTakeTheStep() throws {
        let props = try XCTUnwrap(JarvisPrompts.executeBatchJSONSchema["properties"] as? [String: Any])
        let items = try XCTUnwrap((props["actions"] as? [String: Any])?["items"] as? [String: Any])
        let op = try XCTUnwrap((items["properties"] as? [String: Any])?["op"] as? [String: Any])
        XCTAssertEqual((op["enum"] as? [String])?.first, SpokenPause.op)
        XCTAssertTrue(try XCTUnwrap(op["description"] as? String).contains("`\(SpokenPause.op)`"))
    }

    func testItIsAskedAgainOnceWhenNothingRanYet() {
        let plan = ModelPlanResponse(actions: [ActionStep(op: SpokenPause.op)], done: false)
        XCTAssertTrue(SpokenPause.asksAgain(plan, turn: 1, saidAll: false, stepsTaken: 0))
        XCTAssertFalse(SpokenPause.asksAgain(plan, turn: 1, saidAll: true, stepsTaken: 0), "once")
        XCTAssertFalse(SpokenPause.asksAgain(plan, turn: 1, saidAll: false, stepsTaken: 1), "something ran")
        XCTAssertFalse(SpokenPause.asksAgain(plan, turn: 2, saidAll: false, stepsTaken: 0))
        XCTAssertFalse(SpokenPause.asksAgain(ModelPlanResponse(actions: [ActionStep(op: "key", key: "return")], done: false),
                                             turn: 1, saidAll: false, stepsTaken: 0))
    }

    func testWhatARequestSaysAboutThePause() {
        XCTAssertNil(SpokenPause.note(isSpoken: false, saidAll: false, heardAfter: nil), "a typed command is whole")
        XCTAssertEqual(SpokenPause.note(isSpoken: true, saidAll: false, heardAfter: nil), SpokenPause.mayGoOnNote)
        for isSpoken in [true, false] { XCTAssertEqual(SpokenPause.note(isSpoken: isSpoken, saidAll: true, heardAfter: nil), SpokenPause.saidAllNote) }
        let after = SpokenPause.heardAfterNote("the kettle is on")
        XCTAssertEqual(SpokenPause.note(isSpoken: true, saidAll: false, heardAfter: "the kettle is on"), after)
        XCTAssertEqual(SpokenPause.note(isSpoken: true, saidAll: true, heardAfter: "the kettle is on"), "\(after) \(SpokenPause.saidAllNote)")
    }

    func testTheModelIsToldThatASpokenCommandMayGoOn() {
        func ask(_ note: String?) -> [String] {
            JarvisOrchestrator.composeTurnText(
                command: "open the drawing I got from", preOpenedNote: nil, turn: 1, defaultBrowser: "Safari",
                desktop: DesktopContextSnapshot(
                    appName: "Notes", bundleID: "com.apple.Notes", pid: 1, windowTitle: "Notes", windowFrame: .zero,
                    screenSize: CGSize(width: 1_000, height: 800), elements: [], secureFieldRects: [], elapsedMs: 0),
                cdpSummary: nil, frame: nil, cursorGlobal: .zero, previousResults: [], liveSteering: [], unchangedStreak: 0,
                repetitionHint: nil, shellAllowed: false, backgroundMode: false, privacyEnabled: true, pauseNote: note
            ).components(separatedBy: "\n\n")
        }
        XCTAssertEqual(ask(SpokenPause.mayGoOnNote)[1], SpokenPause.mayGoOnNote, "right under the command, outside of what the screen says")
        XCTAssertEqual(ask(SpokenPause.saidAllNote)[1], SpokenPause.saidAllNote)
        XCTAssertFalse(ask(nil).contains { $0.contains("middle of the sentence") }, "a typed command is whole")
    }

    /// Earlybird writes "Mullen, a gallon to a year" for "Ouvre le calendrier": no request is made of that.
    func testTheLiveWordsAreOnlyWordsInEnglish() {
        func plan(_ language: String) -> SpeechLanguagePlan {
            SpeechLanguagePlan.resolve(preferredLanguages: [language], appleLocale: { $0 })
        }
        XCTAssertTrue(plan("en-GB").liveWordsFit(fromEarlybird: true))
        for language in ["de-DE", "pt-BR", "ja-JP"] {
            XCTAssertFalse(plan(language).liveWordsFit(fromEarlybird: true), language)
            XCTAssertTrue(plan(language).liveWordsFit(fromEarlybird: false), "Apple's recognizer listens in \(language)")
        }
    }

    func testLateLiveWordsDoNotDropADraftTheFinalPassWillJudge() {
        XCTAssertFalse(WakeAndSTTManager.lateWordsDropDraft(finalPassOut: true, draftsOnLiveWordsOnly: false))
        XCTAssertTrue(WakeAndSTTManager.lateWordsDropDraft(finalPassOut: false, draftsOnLiveWordsOnly: false))
        XCTAssertTrue(WakeAndSTTManager.lateWordsDropDraft(finalPassOut: true, draftsOnLiveWordsOnly: true))
    }

    // MARK: - How often one look is asked about

    func testTheSecondAnswerIsWaitedForAndTheOneAfterItIsTaken() {
        var asks = GivenUpAsks()
        XCTAssertFalse(asks.nextIsWaitedFor)
        XCTAssertTrue(asks.nextMayGoStale)
        asks.add()
        XCTAssertTrue(asks.nextIsWaitedFor)
        XCTAssertTrue(asks.nextMayGoStale)
        asks.add()
        XCTAssertFalse(asks.nextMayGoStale, "on a page that never rests")
        XCTAssertEqual(asks.count, 2)
    }

    /// Given up because the page came: that page was not asked about yet, so it has all its tries.
    func testARequestFromBeforeThePageUsesUpNoTry() {
        var asks = GivenUpAsks()
        asks.add()
        asks.wereBeforeThePage()
        XCTAssertFalse(asks.nextIsWaitedFor)
        XCTAssertTrue(asks.nextMayGoStale)
        XCTAssertEqual(asks.count, 1, "it was paid for")
        asks.add()
        XCTAssertTrue(asks.nextIsWaitedFor)
        XCTAssertTrue(asks.nextMayGoStale)
        asks.add()
        XCTAssertFalse(asks.nextMayGoStale)
    }

    func testARequestThatWasNeverSentIsNotCounted() {
        var asks = GivenUpAsks()
        asks.add()
        asks.wereBeforeThePage()
        asks.add()
        asks.takeBack()
        XCTAssertEqual(asks.count, 1)
        XCTAssertFalse(asks.nextIsWaitedFor)
        XCTAssertTrue(asks.nextMayGoStale)
    }
}
