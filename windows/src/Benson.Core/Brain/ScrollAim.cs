using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>What a scroll did. Without that, the next picture looking the same is a riddle to the model.</summary>
internal static class ScrollAim
{
    internal const string NothingMoved = "nothing moved";

    /// <summary>A page answers the wheel within this time.</summary>
    internal const int AnswerMs = 180;

    /// <summary>Scrolling on for this many turns gets the hint to try another way after all.</summary>
    internal const int MostInARow = 8;

    internal static string Result(bool moved) =>
        moved ? "scrolled" : $"scrolled, but {NothingMoved}: it is at the end already, or nothing scrolls there";

    /// <summary>Nothing but scrolling, and the view went along. Reading on takes as many scrolls as it takes.</summary>
    internal static bool IsScrollingOn(IReadOnlyList<ActionStep> actions, IReadOnlyList<string> results) =>
        actions.Any(a => a.Op == "scroll") && actions.All(a => a.Op == "scroll" || WaitPolicy.OnlyWaits(a.Op)) &&
        !results.Any(r => r.Contains(NothingMoved, StringComparison.Ordinal));
}
