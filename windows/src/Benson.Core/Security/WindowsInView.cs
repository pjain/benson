using Benson.Core.Abstractions;
using Benson.Core.Models;

namespace Benson.Core.Security;

/// <summary>
/// What shows of each window, going by where the windows are. A window with something else all over it can't be in a picture
/// of the screen.
/// </summary>
public static class WindowsInView
{
    /// <param name="Parts">The parts with no other window over them.</param>
    public sealed record Shown(WindowOnScreen Window, IReadOnlyList<RectD> Parts);

    /// <summary>The windows of which something shows.</summary>
    /// <param name="fromTop">Front to back.</param>
    public static List<Shown> Of(IReadOnlyList<WindowOnScreen> fromTop)
    {
        var shown = new List<Shown>();
        for (int place = 0; place < fromTop.Count; place++)
            if (Parts(fromTop, place) is { Count: > 0 } parts) shown.Add(new(fromTop[place], parts));
        return shown;
    }

    /// <summary>What shows of the windows that are not to be in a picture.</summary>
    public static List<RectD> PartsOf(IReadOnlyList<WindowOnScreen> fromTop, Func<WindowOnScreen, bool> isLeftOut)
    {
        var parts = new List<RectD>();
        for (int place = 0; place < fromTop.Count; place++)
            if (isLeftOut(fromTop[place])) parts.AddRange(Parts(fromTop, place));
        return parts;
    }

    private static List<RectD> Parts(IReadOnlyList<WindowOnScreen> fromTop, int place)
    {
        List<RectD> parts = fromTop[place].Frame.IsEmpty ? [] : [fromTop[place].Frame];
        for (int above = 0; above < place && parts.Count > 0; above++)
            if (fromTop[above].Covers) parts = [.. parts.SelectMany(part => Rest(part, fromTop[above].Frame))];
        return parts;
    }

    private static IEnumerable<RectD> Rest(RectD part, RectD other)
    {
        var covered = part.Intersect(other);
        if (covered.IsEmpty) return [part];
        return new RectD[]
        {
            new(part.X, part.Y, part.Width, covered.Y - part.Y),
            new(part.X, covered.Bottom, part.Width, part.Bottom - covered.Bottom),
            new(part.X, covered.Y, covered.X - part.X, covered.Height),
            new(covered.Right, covered.Y, part.Right - covered.Right, covered.Height)
        }.Where(static r => !r.IsEmpty);
    }
}
