using Wpf = System.Windows;
using WpfAnim = System.Windows.Media.Animation;
using WpfControls = System.Windows.Controls;
using WpfMedia = System.Windows.Media;
using WpfShapes = System.Windows.Shapes;

namespace Benson.Windows.UI;

/// <summary>
/// The button that is the answer: green with a tick for a yes, red with a cross for a no, drawn one stroke after the other.
/// It lies over the button.
/// </summary>
internal sealed class TickView : WpfControls.Border
{
    private const double DrawMs = 200;
    /// <summary>Each with its length, in the thickness of the line, as dashes are measured.</summary>
    private readonly (WpfShapes.Polyline Line, double Length)[] _strokes;
    private bool _isShown;

    public TickView(double cornerRadius, bool isSmall = false, bool isCross = false)
    {
        double height = isSmall ? 9 : 12, width = isCross ? height : isSmall ? 12 : 16, thickness = isSmall ? 2.2 : 2.8;
        Wpf.Point[][] strokes = isCross
            ? [[new(0, 0), new(width, height)], [new(width, 0), new(0, height)]]
            : [[new(0, height * 0.55), new(width * 0.36, height), new(width, 0)]];
        _strokes = [.. strokes.Select(points =>
        {
            double length = points.Zip(points.Skip(1), (a, b) => (b - a).Length).Sum() / thickness + 0.1;
            return (new WpfShapes.Polyline
            {
                Points = [.. points],
                Stroke = WpfHelpers.WhiteBrush,
                StrokeThickness = thickness,
                StrokeStartLineCap = WpfMedia.PenLineCap.Round,
                StrokeEndLineCap = WpfMedia.PenLineCap.Round,
                StrokeLineJoin = WpfMedia.PenLineJoin.Round,
                StrokeDashArray = [length, length]
            }, length);
        })];
        var drawing = new WpfControls.Grid { HorizontalAlignment = Wpf.HorizontalAlignment.Center, VerticalAlignment = Wpf.VerticalAlignment.Center };
        foreach (var (line, _) in _strokes) drawing.Children.Add(line);
        CornerRadius = new Wpf.CornerRadius(cornerRadius);
        Background = WpfHelpers.HexBrush(isCross ? "#FFDE3D38" : "#FF21B35C");
        Child = drawing;
        IsHitTestVisible = false;
        Visibility = Wpf.Visibility.Collapsed;
    }

    /// <param name="still">Windows is set to show no animations: the drawing is just there.</param>
    public void Show(bool isShown, bool still)
    {
        if (isShown == _isShown) return;
        _isShown = isShown;
        Visibility = isShown ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        bool draws = isShown && !still;
        for (int i = 0; i < _strokes.Length; i++)
        {
            var (line, length) = _strokes[i];
            line.StrokeDashOffset = draws ? length : 0;
            line.BeginAnimation(WpfShapes.Shape.StrokeDashOffsetProperty, draws
                ? new WpfAnim.DoubleAnimation(length, 0, TimeSpan.FromMilliseconds(DrawMs / _strokes.Length))
                {
                    BeginTime = TimeSpan.FromMilliseconds(i * DrawMs / _strokes.Length),
                    EasingFunction = new WpfAnim.QuadraticEase { EasingMode = WpfAnim.EasingMode.EaseOut }
                }
                : null);
        }
    }
}
