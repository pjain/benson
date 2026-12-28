using Benson.Core.Ink;
using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>Benson's own drawings, as the model asks for them and is told of them.</summary>
public sealed partial class JarvisOrchestrator
{
    /// <summary>Draws what the model asked for, exactly on what it marks. More for the same task adds to what is there.</summary>
    /// <param name="shown">The window as the model saw it, for the controls it names by number.</param>
    /// <returns>
    /// What was drawn, and what the model is told: the screenshots leave Benson's drawings out, so this is how it knows
    /// that they are there, and how big.
    /// </returns>
    private async Task<(List<HUDDrawing> Drawn, string? Told)> DrawAsync(
        IReadOnlyList<PlanAnnotation>? asked, CapturedFrame? frame, ModelCoordinateSpace space, AccessibilitySnapshot shown, Guid task, CancellationToken ct)
    {
        if (asked is not { Count: > 0 }) return ([], null);
        var drawn = await PlaceDrawingsAsync(asked, frame, space, shown, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (drawn.Count == 0 || !IsActiveTask(task)) return ([], null);
        _state.Draw(drawn, task);
        string all = asked.Count > drawn.Count ? $" of {asked.Count}" : string.Empty;
        string told = $"drew {drawn.Count}{all} shapes, and the user sees them";
        _state.AppendLog($"Drawing: {told}, {_state.Drawings.Count} on screen");
        return (drawn, told + SizesOfWords(drawn, frame, space));
    }

    /// <summary>One step of the kind `annotate`. The first of a reply decides what stays of the drawings before it, the others add to it.</summary>
    private async Task<SingleExecResult> DrawStepAsync(PlanAnnotation asked, StepRun run, CapturedFrame? frame, ModelCoordinateSpace space, CancellationToken ct)
    {
        var drawn = await PlaceDrawingsAsync([asked], frame, space, run.Watch.Seen, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (drawn.Count == 0) return new(false, "Invalid annotation coordinates");
        if (run.HasDrawn) _state.AddDrawings(drawn);
        else _state.Draw(drawn, CurrentTask());
        run.HasDrawn = true;
        return new(true, $"drew {asked.Kind} on screen, and the user sees it" + SizesOfWords(drawn, frame, space));
    }

    private Task<List<HUDDrawing>> PlaceDrawingsAsync(
        IReadOnlyList<PlanAnnotation> asked, CapturedFrame? frame, ModelCoordinateSpace space, AccessibilitySnapshot shown, CancellationToken ct)
    {
        bool privacyEnabled = _state.EnablePrivacyShield;
        var lines = frame is { DHash: not 0 } ? _vision.CachedOcrLinesForFrame(frame.DHash, frame.LogicalBounds) : null;
        return DrawingTargets.PlaceAsync(asked, frame, space, lines, number => shown.Nodes.FirstOrDefault(n => n.Number == number)?.Frame, privacyEnabled, Search);

        async Task<RectD?> Search(string words, PointD near)
        {
            try { return (await _vision.FindTextOnScreenAsync(words, privacyEnabled, near, ct: ct).ConfigureAwait(false))?.Frame; }
            catch (Exception ex) when (ex is not OperationCanceledException) { return null; }
        }
    }

    /// <summary>What words that stand on their own really measure, so that the model doesn't say they are bigger when they are not.</summary>
    private string SizesOfWords(IReadOnlyList<HUDDrawing> drawn, CapturedFrame? frame, ModelCoordinateSpace space)
    {
        if (_state.MeasureInk is not { } measure || InkPage.IsDiagram(drawn)) return string.Empty;
        var (sx, sy) = OrchestratorHelpers.ModelScaleFactors(frame, space);
        if (sx <= 0 || sy <= 0) return string.Empty;
        var sizes = new List<string>();
        foreach (var item in drawn.Where(item => item is { Kind: HUDDrawingKind.Label, Label.Length: > 0 }).Take(3))
        {
            var z = measure(item.Label!, InkPage.LettersFilling(item, measure) ?? InkPage.WordSize - 2);
            sizes.Add(OrchestratorHelpers.FormatModelPoint(new PointD(z.Width / sx, z.Height / sy), space));
        }
        return sizes.Count == 0 ? string.Empty
            : $". The words measure {string.Join(", ", sizes)}; `width` and `height` of a label make them bigger or smaller";
    }

    /// <summary>The step `move_drawings`: their center goes to a place, or as near to it as the display allows.</summary>
    private SingleExecResult MoveDrawings(ActionStep step, StepRun run, CapturedFrame? frame, ModelCoordinateSpace space)
    {
        if (_state.Drawings.Count == 0) return new(false, "nothing is drawn on screen");
        if (step.X is not { } x || step.Y is not { } y || !double.IsFinite(x) || !double.IsFinite(y))
            return new(false, "missing `x`, `y`: where the center of the drawings goes");
        var to = frame is { EncodedSize: { Width: > 0, Height: > 0 } } ? OrchestratorHelpers.ToLogicalPoint(frame, x, y, space) : new PointD(x, y);
        IReadOnlyList<RectD> displays = _state.GetDisplays?.Invoke() ?? (frame is null ? [] : [frame.LogicalBounds]);
        var (dx, dy) = DrawingsOnScreen.Shift(_state.Drawings, to, displays);
        if (double.Hypot(dx, dy) < 1) return new(true, "the drawings are already as far that way as the screen allows");
        _state.MoveDrawings(dx, dy);
        return new(true, $"moved the drawings, center now {run.PlaceInWords(DrawingsOnScreen.BoundsOf(_state.Drawings).Center)}");
    }

    /// <summary>What the model is told of the drawings with every new look at the screen. Null when there are none in sight.</summary>
    private DrawingsNote? NoteOnDrawings(CapturedFrame? frame, ModelCoordinateSpace space, Guid task) =>
        DrawingsOnScreen.Describe(_state.DrawingsInSight, frame, space, justDrawn: HasDrawnFor(task));

    private bool HasDrawnFor(Guid task) => _state.Drawings.Count > 0 && Equals(_state.DrawingsMadeBy, task);
}
