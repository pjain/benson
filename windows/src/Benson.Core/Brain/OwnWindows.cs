namespace Benson.Core.Brain;

/// <summary>
/// "Close your settings": Benson's own windows with a close button. The bar stays, and Benson goes on. Pressing and typing in
/// these windows stays off limits for the model.
/// </summary>
internal static class OwnWindows
{
    /// <summary>What the model is told about closing them.</summary>
    /// <param name="stillOpen">The titles of those that something in front of them keeps open.</param>
    public static (string Text, bool Ok) Told(int closed, IReadOnlyList<string> stillOpen) => (closed, stillOpen) switch
    {
        (_, [var title, ..]) => ($"your own window \"{title}\" is still open: something in front of it has to be finished first, and only the user can do that", false),
        (0, _) => ("you have no window of your own open", false),
        _ => ($"closed your own window{(closed == 1 ? string.Empty : "s")}", true)
    };
}
