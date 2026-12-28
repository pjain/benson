import Foundation

/// A site the user named is opened while they are still speaking. When it has not loaded by the time the command is
/// complete, the command goes to the model at once. Until the page is there, only steps that do not need to see it run.
/// Pure, so it is unit-tested; the waiting is in the orchestrator.
public enum OpeningPagePolicy {
    /// A page that loads this soon after the request was sent is worth asking again with the page in view. Later than
    /// that, the answer that is on its way comes sooner than a new one would.
    public static let askAgainWithinMs = 500

    public static func note(for label: String) -> String {
        "OPENING NOW: \(label). It is already loading in front, but you cannot see it yet and it is not in the list below. "
            + "DO NOT open that same page again. If a direct address gets to what was asked, use open_url with it. "
            + "If you need to see the page first, reply with no actions and more_steps:true."
    }

    /// What the next look says about the page.
    public static func arrivalNote(label: String, ok: Bool) -> String {
        ok ? "OK open_url: \(label) is open now" : "ERR open_url: \(label) could not be opened"
    }

    /// True for steps that work without seeing the page: they go somewhere, or search without touching the screen.
    public static func runsUnseen(_ op: String) -> Bool {
        ["open_url", "open_app", "web_search", "fetch_url"].contains(op)
    }

    /// Waiting is Benson's part here, so such a step is left out and does not hold up the ones after it.
    public static func isWait(_ op: String) -> Bool { op == "wait_for" || op == "wait_ms" }

    /// The part of an answer that can run before the page is there. A click, a key or text meant for a page the model
    /// has not seen never runs: the model gets to look first.
    public static func runnable(_ plan: ModelPlanResponse) -> ModelPlanResponse {
        let steps = plan.actions.filter { !isWait($0.op) }
        let kept = Array(steps.prefix { runsUnseen($0.op) })
        let cut = kept.count < steps.count
        let done = plan.done && !cut
        return ModelPlanResponse(
            say: cut ? nil : plan.say,
            annotate: cut ? nil : plan.annotate,
            actions: kept,
            done: done,
            need_screenshot: plan.need_screenshot || cut || (kept.isEmpty && !done),
            ignore: plan.ignore,
            sleep_listening: plan.sleep_listening,
            outline: plan.outline,
            tells_how: plan.tells_how,
            expect: cut ? nil : plan.expect
        )
    }
}
