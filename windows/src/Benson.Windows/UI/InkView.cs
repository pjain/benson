using System.Diagnostics;
using System.Globalization;
using Benson.Core.Ink;
using Benson.Core.Models;
using Wpf = System.Windows;
using WpfAnim = System.Windows.Media.Animation;
using WpfMedia = System.Windows.Media;
using WpfThreading = System.Windows.Threading;

namespace Benson.Windows.UI;

/// <summary>Shows a page of ink on one monitor. What is new on it is drawn stroke by stroke, and a drawing that was moved slides there.</summary>
internal sealed class InkView : Wpf.FrameworkElement
{
    private const double SlideSeconds = 0.35;
    /// <summary>What makes ink readable on any background: soft edges of the opposite brightness, so much wider and so strong.</summary>
    private static readonly (double Grow, double Strength)[] Edges = [(3.4, 0.07), (2.2, 0.11), (1.1, 0.18)];
    private static readonly WpfMedia.FontFamily Handwriting = new("Segoe Print, Ink Free, Segoe UI");

    private sealed class Piece(InkPart part)
    {
        public InkPart Part { get; } = part;
        public WpfMedia.DrawingVisual Edge { get; } = new();
        public WpfMedia.DrawingVisual Ink { get; } = new();
        public WpfMedia.Geometry? Letters { get; set; }
        public double Shown { get; set; } = -1;
    }

    private readonly WpfMedia.VisualCollection _visuals;
    private readonly List<Piece> _pieces = [];
    private readonly WpfMedia.TranslateTransform _place = new();
    private readonly WpfThreading.DispatcherTimer _timer;
    private readonly Stopwatch _clock = new();
    private InkPage _page = InkPage.Empty;
    private PointD _cameFrom;

    public InkView()
    {
        _visuals = new WpfMedia.VisualCollection(this);
        IsHitTestVisible = false;
        RenderTransform = _place;
        _timer = new WpfThreading.DispatcherTimer(WpfThreading.DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += (_, _) => Paint(_clock.Elapsed.TotalSeconds);
    }

    protected override int VisualChildrenCount => _visuals.Count;

    protected override WpfMedia.Visual GetVisualChild(int index) => _visuals[index];

    /// <param name="cameFrom">Where a drawing that was moved was before, seen from where it is now.</param>
    /// <param name="keepsStill">The user asked the system for less movement.</param>
    public void Show(InkPage page, PointD cameFrom, bool keepsStill)
    {
        _timer.Stop();
        _page = page;
        _cameFrom = cameFrom;
        if (page.Parts.Count == 0)
        {
            if (keepsStill || _pieces.Count == 0) Clear();
            else FadeOut();
            return;
        }
        BeginAnimation(OpacityProperty, null);
        Clear();
        foreach (var part in page.Parts) _pieces.Add(new Piece(part));
        // Every soft edge lies under all of the ink, so that no line fades where it meets another.
        foreach (var piece in _pieces) _visuals.Add(piece.Edge);
        foreach (var piece in _pieces) _visuals.Add(piece.Ink);
        _clock.Restart();
        Paint(keepsStill ? double.MaxValue : 0);
    }

    private void Clear()
    {
        _visuals.Clear();
        _pieces.Clear();
    }

    private void FadeOut()
    {
        var fade = new WpfAnim.DoubleAnimation(0, new Wpf.Duration(TimeSpan.FromMilliseconds(200)));
        fade.Completed += (_, _) => { if (_page.Parts.Count == 0) Clear(); };
        BeginAnimation(OpacityProperty, fade);
    }

    private void Paint(double seconds)
    {
        double slid = Math.Clamp(seconds / SlideSeconds, 0, 1), left = 1 - slid * slid * (3 - 2 * slid);
        _place.X = _cameFrom.X * left;
        _place.Y = _cameFrom.Y * left;
        foreach (var piece in _pieces)
        {
            double progress = piece.Part.Progress(seconds);
            if (progress == piece.Shown) continue;
            piece.Shown = progress;
            using var edge = piece.Edge.RenderOpen();
            using var ink = piece.Ink.RenderOpen();
            if (progress > 0) Draw(piece, progress, edge, ink);
        }
        bool isOver = seconds >= Math.Max(_page.Seconds, _cameFrom == PointD.Zero ? 0 : SlideSeconds);
        if (isOver) _timer.Stop();
        else if (!_timer.IsEnabled) _timer.Start();
    }

    private static void Draw(Piece piece, double progress, WpfMedia.DrawingContext edge, WpfMedia.DrawingContext ink)
    {
        var part = piece.Part;
        var color = WpfMedia.Color.FromRgb((byte)Math.Round(part.Color.Red * 255), (byte)Math.Round(part.Color.Green * 255), (byte)Math.Round(part.Color.Blue * 255));
        var other = part.OnDark ? WpfMedia.Colors.Black : WpfMedia.Colors.White;
        double strength = part.OnDark ? 1 : 2.2;
        switch (part.Shape)
        {
            case InkStroke stroke:
                foreach (var (grow, share) in Edges)
                    edge.DrawGeometry(WpfHelpers.BrushOf(other, share * strength), null, GeometryOf([stroke.Line], progress, grow));
                ink.DrawGeometry(WpfHelpers.BrushOf(color), null, GeometryOf([stroke.Line], progress));
                break;
            case InkWords words:
            {
                var text = TextOf(words.Text, words.Size);
                double height = text.Height, width = text.MaxTextWidth;
                double left = words.Center.X - width / 2, top = words.Center.Y - height / 2;
                piece.Letters ??= WpfHelpers.Freeze(text.BuildGeometry(new Wpf.Point(left, top)));
                double wide = text.Width + 24;
                var soFar = new WpfMedia.RectangleGeometry(new Wpf.Rect(words.Center.X - wide / 2, top - 12, wide * progress, height + 24));
                foreach (var context in new[] { edge, ink })
                {
                    context.PushTransform(new WpfMedia.RotateTransform(words.Tilt * 180 / Math.PI, words.Center.X, words.Center.Y));
                    if (progress < 1) context.PushClip(soFar);
                }
                foreach (var (grow, share) in Edges)
                {
                    var pen = new WpfMedia.Pen(WpfHelpers.BrushOf(other, Math.Min(1, share * strength * 1.4)), grow * 2) { LineJoin = WpfMedia.PenLineJoin.Round };
                    edge.DrawGeometry(null, pen, piece.Letters);
                }
                ink.DrawGeometry(WpfHelpers.BrushOf(color), null, piece.Letters);
                break;
            }
            case InkWash wash:
            {
                var r = new Wpf.Rect(wash.Area.X, wash.Area.Y, wash.Area.Width, wash.Area.Height);
                double round = Math.Min(7, r.Height * 0.3);
                ink.PushTransform(new WpfMedia.RotateTransform(-0.004 * 180 / Math.PI, r.X + r.Width / 2, r.Y + r.Height / 2));
                if (progress < 1) ink.PushClip(new WpfMedia.RectangleGeometry(new Wpf.Rect(r.X, r.Y, r.Width * progress, r.Height)));
                ink.DrawRoundedRectangle(WpfHelpers.BrushOf(color, part.OnDark ? 0.34 : 0.45), null, r, round, round);
                break;
            }
        }
    }

    /// <summary>The first part of some strokes as one shape to fill.</summary>
    public static WpfMedia.Geometry GeometryOf(IEnumerable<InkLine> lines, double progress = 1, double grow = 0)
    {
        var geometry = new WpfMedia.StreamGeometry { FillRule = WpfMedia.FillRule.Nonzero };
        using (var context = geometry.Open())
        {
            foreach (var shape in lines.SelectMany(line => line.Outline(progress, grow)))
            {
                context.BeginFigure(PointOf(shape[0]), isFilled: true, isClosed: true);
                context.PolyLineTo(shape.Skip(1).Select(PointOf).ToList(), isStroked: false, isSmoothJoin: false);
            }
        }
        geometry.Freeze();
        return geometry;
    }

    private static Wpf.Point PointOf(PointD p) => new(p.X, p.Y);

    /// <summary>The room that handwritten words take.</summary>
    public static SizeD TextSize(string text, double size)
    {
        var written = TextOf(text, size);
        return new SizeD(Math.Ceiling(written.Width), Math.Ceiling(written.Height));
    }

    /// <summary>Its lines are centered in <see cref="WpfMedia.FormattedText.MaxTextWidth"/>.</summary>
    private static WpfMedia.FormattedText TextOf(string text, double size) => new(
        text, CultureInfo.CurrentUICulture, Wpf.FlowDirection.LeftToRight,
        new WpfMedia.Typeface(Handwriting, Wpf.FontStyles.Normal, Wpf.FontWeights.Normal, Wpf.FontStretches.Normal), size, WpfMedia.Brushes.White, 1)
    {
        MaxTextWidth = size * InkPage.WidestWords,
        TextAlignment = Wpf.TextAlignment.Center,
        // The font asks for nearly twice its size, which leaves the lines of a box far apart.
        LineHeight = size * 1.35
    };
}
