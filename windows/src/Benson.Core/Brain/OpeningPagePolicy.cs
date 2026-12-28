using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>
/// A site the user named is opened while they are still speaking. When it has not loaded by the time the command is
/// complete, the command goes to the model at once. Until the page is there, only steps that do not need to see it run.
/// Pure, so it is unit-tested; the waiting is in the orchestrator.
/// </summary>
public static class OpeningPagePolicy
{
    /// <summary>
    /// A page counts as loading for this long after the browser was told to open it. It is the longest wait for a page
    /// in the loop as well: Windows and Linux do not say when a page has loaded.
    /// </summary>
    public const int LoadingMs = 1500;

    /// <summary>
    /// A page that comes this soon after the request was sent is worth asking again with the page in view. Later than
    /// that, the answer that is on its way comes sooner than a new one would.
    /// </summary>
    public const int AskAgainWithinMs = 500;

    public static string Note(string label) =>
        $"OPENING NOW: {label}. It is already loading in front, but you cannot see it yet and it is not in the list below. " +
        "DO NOT open that same page again. If a direct address gets to what was asked, use open_url with it. " +
        "If you need to see the page first, reply with no actions and more_steps:true.";

    /// <summary>What the next look says about the page.</summary>
    public static string ArrivalNote(string label, bool ok) =>
        ok ? $"OK open_url: {label} is open now" : $"ERR open_url: {label} could not be opened";

    /// <summary>True for steps that work without seeing the page: they go somewhere, or search without touching the screen.</summary>
    public static bool RunsUnseen(string op) => op is "open_url" or "open_app" or "web_search" or "fetch_url";

    /// <summary>Waiting is Benson's part here, so such a step is left out and does not hold up the ones after it.</summary>
    public static bool IsWait(string op) => op is "wait_for" or "wait_ms";

    /// <summary>
    /// The part of an answer that can run before the page is there. A click, a key or text meant for a page the model
    /// has not seen never runs: the model gets to look first.
    /// </summary>
    public static ModelPlanResponse Runnable(ModelPlanResponse plan)
    {
        var steps = plan.Actions.Where(a => !IsWait(a.Op)).ToList();
        var kept = steps.TakeWhile(a => RunsUnseen(a.Op)).ToList();
        bool cut = kept.Count < steps.Count;
        bool done = plan.Done && !cut;
        return plan with
        {
            Say = cut ? null : plan.Say,
            Annotate = cut ? null : plan.Annotate,
            Actions = kept,
            Done = done,
            NeedScreenshot = plan.NeedScreenshot || cut || (kept.Count == 0 && !done),
        };
    }
}
