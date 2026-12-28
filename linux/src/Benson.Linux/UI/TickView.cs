using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;

namespace Benson.Linux.UI;

/// <summary>
/// The button that is the answer: green with a tick for a yes, red with a cross for a no, drawn one stroke after the other.
/// It lies over the button.
/// </summary>
internal sealed class TickView : Border
{
    private const double DrawMs = 200;
    /// <summary>Each with its length, in the thickness of the line, as dashes are measured.</summary>
    private readonly (Polyline Line, double Length)[] _strokes;

    public TickView(double cornerRadius, bool isSmall = false, bool isCross = false)
    {
        IsCross = isCross;
        double height = isSmall ? 9 : 12, width = isCross ? height : isSmall ? 12 : 16, thickness = isSmall ? 2.2 : 2.8;
        Point[][] strokes = isCross
            ? [[new(0, 0), new(width, height)], [new(width, 0), new(0, height)]]
            : [[new(0, height * 0.55), new(width * 0.36, height), new(width, 0)]];
        _strokes = [.. strokes.Select(points =>
        {
            double length = points.Zip(points.Skip(1), Point.Distance).Sum() / thickness + 0.1;
            return (new Polyline
            {
                Points = [.. points],
                Stroke = UiKit.White,
                StrokeThickness = thickness,
                StrokeLineCap = PenLineCap.Round,
                StrokeJoin = PenLineJoin.Round,
                StrokeDashArray = [length, length]
            }, length);
        })];
        var drawing = new Panel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (line, _) in _strokes) drawing.Children.Add(line);
        CornerRadius = new CornerRadius(cornerRadius);
        Background = UiKit.Hex(isCross ? "#FFDE3D38" : "#FF21B35C");
        Child = drawing;
        IsHitTestVisible = false;
        IsVisible = false;
    }

    public bool IsCross { get; }

    /// <param name="still">The desktop is set to show no animations: the drawing is just there.</param>
    public void Show(bool isShown, bool still)
    {
        if (isShown == IsVisible) return;
        IsVisible = isShown;
        bool draws = isShown && !still;
        var time = TimeSpan.FromMilliseconds(DrawMs / _strokes.Length);
        for (int i = 0; i < _strokes.Length; i++)
        {
            var (line, length) = _strokes[i];
            line.Transitions = null;
            line.StrokeDashOffset = draws ? length : 0;
            if (!draws) continue;
            line.Transitions = [new DoubleTransition { Property = Shape.StrokeDashOffsetProperty, Delay = i * time, Duration = time, Easing = new QuadraticEaseOut() }];
            line.StrokeDashOffset = 0;
        }
    }
}
