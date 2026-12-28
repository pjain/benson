using Benson.Core.Ink;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Brain;

/// <summary>
/// Puts marks exactly onto what they mark: the control or the text that the model names. The shapes of a diagram stay
/// where they were put, even when its words can also be read somewhere on the screen.
/// </summary>
public static class DrawingTargets
{
    /// <summary>Text that is further away than this is another one with the same words.</summary>
    private const double Reach = 160;

    /// <param name="lines">Text that was read in the picture the model has. Null when nobody has read it yet.</param>
    /// <param name="controlAt">Where the control with this number is, in that picture.</param>
    /// <param name="search">Reads the screen for some words, the ones nearest to a point. Only used without <paramref name="lines"/>.</param>
    public static async Task<List<HUDDrawing>> PlaceAsync(
        IReadOnlyList<PlanAnnotation>? asked, CapturedFrame? frame, ModelCoordinateSpace space,
        IReadOnlyList<OcrLine>? lines, Func<int, RectD?> controlAt, bool privacyEnabled, Func<string, PointD, Task<RectD?>>? search = null)
    {
        var specs = new List<PlanAnnotation>();
        var drawings = new List<HUDDrawing>();
        foreach (var spec in (asked ?? []).Take(16))
        {
            if (OrchestratorHelpers.MapDrawings([spec], frame, space) is not [var drawing]) continue;
            specs.Add(spec);
            drawings.Add(drawing);
        }
        IReadOnlyList<OcrLine> read = frame is { LogicalBounds.IsEmpty: false } && lines is not null ? lines : [];
        bool NamesTarget(int i) =>
            specs[i].AxId is not null || !string.IsNullOrWhiteSpace(specs[i].TargetText) || !string.IsNullOrWhiteSpace(specs[i].EndTargetText);
        async Task<HUDDrawing> There(int i) =>
            await OnTargetAsync(specs[i], drawings[i], Find, controlAt, frame).ConfigureAwait(false)
            ?? OrchestratorHelpers.SnapDrawingsToOcr([drawings[i]], frame, read, privacyEnabled, NamesTarget(i))[0];
        async Task<RectD?> Find(string? text, PointD near)
        {
            string words = (text ?? string.Empty).Trim();
            if (words.Length < 2 || frame is null) return null;
            RectD? found = null;
            if (read.Count > 0) found = PrivacyRedactor.SearchLines(read, words, frame.LogicalBounds, privacyEnabled, near)?.Frame;
            else if (lines is null && search is not null) found = await search(words, near).ConfigureAwait(false);
            return found is { } place && place.Center.DistanceTo(near) <= Reach ? place : null;
        }

        var placed = new List<HUDDrawing>();
        for (int i = 0; i < drawings.Count; i++)
        {
            var there = NamesTarget(i) ? await There(i).ConfigureAwait(false) : drawings[i];
            placed.Add(there == drawings[i] ? there : there with { IsOnTarget = true });
        }
        if (InkPage.IsDiagram(placed)) return placed;
        for (int i = 0; i < drawings.Count; i++)
            if (!NamesTarget(i)) placed[i] = await There(i).ConfigureAwait(false);
        return placed;
    }

    /// <summary>The drawing on the control or the text it is about. Null when there is none.</summary>
    private static async Task<HUDDrawing?> OnTargetAsync(
        PlanAnnotation spec, HUDDrawing item, Func<string?, PointD, Task<RectD?>> find, Func<int, RectD?> controlAt, CapturedFrame? frame)
    {
        RectD? control = spec.AxId is { } number && controlAt(number) is { Width: >= 4, Height: >= 4 } box ? box : null;
        // Without a target its own name may be what it is about.
        string? wanted = spec.TargetText ?? (spec.Label is { Length: <= 48 } && item.Kind != HUDDrawingKind.Label ? spec.Label : null);

        if (item.Kind is HUDDrawingKind.Arrow or HUDDrawingKind.Line)
        {
            PointD start = new(item.X, item.Y), end = new(item.EndX ?? item.X, item.EndY ?? item.Y);
            RectD? atStart = null, atEnd = null;
            if (!string.IsNullOrWhiteSpace(spec.EndTargetText))
            {
                atStart = await find(wanted, start).ConfigureAwait(false);
                atEnd = await find(spec.EndTargetText, end).ConfigureAwait(false);
            }
            else
            {
                atEnd = await find(wanted, end).ConfigureAwait(false);
                if (atEnd is null) atStart = await find(wanted, start).ConfigureAwait(false);
            }
            if (control is { } known)
            {
                if (known.Center.DistanceTo(end) <= known.Center.DistanceTo(start) && atEnd is null) atEnd = known;
                else atStart ??= known;
            }
            if (atStart is null && atEnd is null) return null;
            if (atStart is { } first) start = EdgeOf(first, end);
            if (atEnd is { } last) end = EdgeOf(last, start);
            return item with { X = start.X, Y = start.Y, EndX = item.EndX is null ? null : end.X, EndY = item.EndY is null ? null : end.Y };
        }

        bool isCentered = item.Kind is HUDDrawingKind.Circle or HUDDrawingKind.Ripple or HUDDrawingKind.Label;
        var middle = isCentered ? new PointD(item.X, item.Y) : new PointD(item.X + item.Width * 0.5, item.Y + item.Height * 0.5);
        if ((control ?? await find(wanted, middle).ConfigureAwait(false)) is not { } target) return null;

        RectD Inside(RectD r)
        {
            if (frame is null || frame.LogicalBounds.IsEmpty) return r;
            var bounds = frame.LogicalBounds;
            return r.Intersect(bounds is { Width: > 24, Height: > 24 } ? bounds.InsetBy(8, 8) : bounds);
        }
        switch (item.Kind)
        {
            case HUDDrawingKind.Box:
            case HUDDrawingKind.Highlight:
            {
                var r = Inside(item.Kind == HUDDrawingKind.Box ? target.InsetBy(-8, -5) : target.InsetBy(-4, -2));
                return r is { Width: >= 8, Height: >= 12 }
                    ? item with { X = r.X, Y = r.Y, EndX = item.EndX is null ? null : r.Right, EndY = item.EndY is null ? null : r.Bottom, Width = r.Width, Height = r.Height }
                    : null;
            }
            case HUDDrawingKind.Underline:
            {
                var r = Inside(target);
                return r is { Width: >= 8, Height: >= 4 }
                    ? item with { X = r.X, Y = r.Y, EndX = r.Right, EndY = r.Bottom, Width = r.Width, Height = r.Height }
                    : null;
            }
            case HUDDrawingKind.Circle:
            {
                var r = Inside(target) is { Width: >= 8, Height: >= 12 } seen ? seen : target;
                return item with { X = r.MidX, Y = r.MidY, EndX = null, EndY = null, Width = Math.Clamp(r.Width, 24, 1200), Height = Math.Clamp(r.Height, 24, 900) };
            }
            default:
            {
                var r = Inside(target) is { Width: >= 8, Height: >= 8 } seen ? seen : target;
                return item with { X = r.MidX, Y = r.MidY };
            }
        }
    }

    /// <summary>The point just outside of it that is nearest to another one.</summary>
    private static PointD EdgeOf(RectD r, PointD toward)
    {
        var around = r.InsetBy(-4, -4);
        return new PointD(Math.Clamp(toward.X, around.Left, around.Right), Math.Clamp(toward.Y, around.Top, around.Bottom));
    }
}
