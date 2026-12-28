using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>
/// What the model is told of the drawings on screen. The screenshots leave them out, so without this it says that there is
/// no drawing, or that it cleared one that is still there.
/// </summary>
/// <param name="Status">Benson's own words, with numbers only.</param>
/// <param name="List">Every shape with its words. The words can come from the screen, so they are data to the model.</param>
public sealed record DrawingsNote(string Status, string List);

/// <summary>The rules for Benson's drawings: what stays when more is drawn, for how long, and where they go when they are moved.</summary>
public static class DrawingsOnScreen
{
    /// <summary>Seconds that drawing takes at most.</summary>
    public const double LongestDrawing = 2.6;

    /// <param name="justDrawn">They were drawn for the request that is still being worked on.</param>
    /// <returns>Null when nothing is drawn.</returns>
    public static DrawingsNote? Describe(IReadOnlyList<HUDDrawing> items, CapturedFrame? frame, ModelCoordinateSpace space, bool justDrawn = false)
    {
        if (items.Count == 0) return null;
        string? At(double x, double y) =>
            frame is null || frame.LogicalBounds.Contains(x, y) ? OrchestratorHelpers.TellPoint(frame, new PointD(x, y), space) : null;

        var box = BoundsOf(items);
        string status = "YOUR DRAWINGS ARE ON SCREEN; the screenshot leaves them out. "
            + (At(box.MidX, box.MidY) is { } center
                ? $"Shapes: {items.Count}, center: {center}. `move_drawings` with x, y puts that center there. "
                : $"Shapes: {items.Count}, on another display. ")
            + "`clear_drawings` removes them. `annotate` adds to them; to change one, clear and draw again."
            + (justDrawn ? " You drew them for this request and the user sees them: don't draw them again. If nothing is missing, `more_steps: false`." : string.Empty);

        string Line(HUDDrawing item)
        {
            string from = At(item.X, item.Y) ?? "off screen";
            string? to = item is { EndX: { } endX, EndY: { } endY } ? At(endX, endY) : null;
            if (to is null && item.Kind is HUDDrawingKind.Box or HUDDrawingKind.Highlight) to = At(item.X + item.Width, item.Y + item.Height);
            var parts = new[] { item.Kind.ToString().ToLowerInvariant(), to is null ? from : $"{from}-{to}", item.ColorHex, item.Label is null ? null : $"\"{item.Label}\"" };
            return string.Join(' ', parts.Where(part => part is not null));
        }
        return new DrawingsNote(status, "YOUR DRAWINGS:\n" + string.Join('\n', items.Take(40).Select(Line)));
    }

    /// <summary>A drawing of its own (a diagram, a sketch), not a mark or two on something that is on screen.</summary>
    public static bool IsPicture(IReadOnlyList<HUDDrawing> items) => items.Count(item => !item.IsOnTarget) >= 3;

    /// <summary>
    /// What stays of the drawings on screen when new ones are added. Marks give way to the next ones. A picture stays, so
    /// that a label or some arrows can be added to it, unless the new one is drawn over it.
    /// </summary>
    public static IReadOnlyList<HUDDrawing> Kept(IReadOnlyList<HUDDrawing> old, IReadOnlyList<HUDDrawing> added, bool sameTask)
    {
        if (!IsPicture(old) && (!sameTask || old.Any(item => item.IsOnTarget))) return [.. old.Where(item => item.Persist)];
        var named = added.Where(item => Words(item) is not null).ToList();
        if (IsPicture(added))
        {
            bool again = named.Select(Words).Intersect(old.Select(Words)).Count() >= 2;
            if (again || old.Any(o => Words(o) is not null && named.Any(n => Collide(n, o)))) return [];
        }
        return [.. old.Where(o => Words(o) is null || !named.Any(n => n.Kind == o.Kind && Collide(n, o)))];
    }

    private static string? Words(HUDDrawing item) =>
        item.Kind is HUDDrawingKind.Arrow or HUDDrawingKind.Line or HUDDrawingKind.Underline || string.IsNullOrEmpty(item.Label) ? null : item.Label.ToLowerInvariant();

    /// <summary>Two shapes with words in one place can't both be read.</summary>
    private static bool Collide(HUDDrawing a, HUDDrawing b)
    {
        RectD one = AreaOf(a), other = AreaOf(b);
        return one.Intersect(other).Area > 0.3 * Math.Min(one.Area, other.Area);
    }

    /// <summary>Long enough to look at a mark, or to read a picture.</summary>
    public static double SecondsToLook(IReadOnlyList<HUDDrawing> items)
    {
        // Drawing takes a moment itself: the time to look at it starts after that.
        double drawing = Math.Min(LongestDrawing, items.Count * 0.4);
        if (!IsPicture(items)) return 8 + drawing;
        int words = items.Sum(item => (item.Label ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length);
        return Math.Clamp(15 + words * 1.5, 30, 120) + drawing;
    }

    /// <summary>The place that one takes on the screen, in the coordinates of the whole desktop.</summary>
    public static RectD AreaOf(HUDDrawing item)
    {
        switch (item.Kind)
        {
            case HUDDrawingKind.Box:
            case HUDDrawingKind.Highlight:
                return new RectD(item.X, item.Y, Math.Max(28, item.Width), Math.Max(20, item.Height));
            case HUDDrawingKind.Underline:
            {
                double left = Math.Min(item.X, item.EndX ?? item.X), wide = item.EndX is { } end ? Math.Abs(end - item.X) : item.Width;
                double bottom = item.EndY is { } low ? Math.Max(item.Y, low) : item.Y + Math.Max(0, item.Height);
                return new RectD(left, item.Y, Math.Max(24, wide), Math.Max(12, bottom - item.Y + 8));
            }
            case HUDDrawingKind.Circle:
            {
                double w = Math.Max(32, item.Width) * 1.25 + 10, h = Math.Max(32, item.Height) * 1.25 + 10;
                return new RectD(item.X - w * 0.5, item.Y - h * 0.5, w, h);
            }
            case HUDDrawingKind.Ripple:
            {
                double w = Math.Max(32, item.Width), h = Math.Max(32, item.Height);
                return new RectD(item.X - w * 0.5, item.Y - h * 0.5, w, h);
            }
            case HUDDrawingKind.Arrow:
            case HUDDrawingKind.Line:
            {
                bool isArrow = item.Kind == HUDDrawingKind.Arrow;
                double endX = item.EndX ?? item.X + (isArrow ? 70 : 90), endY = item.EndY ?? item.Y + (isArrow ? 45 : 0);
                return new RectD(Math.Min(item.X, endX), Math.Min(item.Y, endY), Math.Max(12, Math.Abs(endX - item.X)), Math.Max(12, Math.Abs(endY - item.Y)));
            }
            default:
                return new RectD(item.X - 100, item.Y - 20, 200, 40);
        }
    }

    /// <summary>Around all of them.</summary>
    public static RectD BoundsOf(IReadOnlyList<HUDDrawing> items) =>
        items.Count == 0 ? RectD.Empty : items.Select(AreaOf).Aggregate((all, next) => all.Union(next));

    /// <summary>
    /// How far to move them so that their center gets to <paramref name="target"/>, or as near to it as the display it is on allows.
    /// </summary>
    public static (double Dx, double Dy) Shift(IReadOnlyList<HUDDrawing> items, PointD target, IReadOnlyList<RectD> displays)
    {
        var box = BoundsOf(items);
        if (box.IsEmpty) return (0, 0);
        double dx = target.X - box.MidX, dy = target.Y - box.MidY;
        int at = -1;
        for (int i = 0; i < displays.Count && at < 0; i++) if (displays[i].Contains(target)) at = i;
        for (int i = 0; i < displays.Count && at < 0; i++) if (displays[i].Intersects(box)) at = i;
        if (at < 0) return (dx, dy);
        var area = displays[at].InsetBy(12, 12);
        // What is wider than the display can only be centered on it.
        static double Keep(double move, double low, double high, double from, double to) =>
            high - low > to - from ? (from + to - low - high) / 2 : Math.Min(Math.Max(move, from - low), to - high);
        return (Keep(dx, box.Left, box.Right, area.Left, area.Right), Keep(dy, box.Top, box.Bottom, area.Top, area.Bottom));
    }
}
