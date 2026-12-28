using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Benson.Core.Ink;
using Benson.Core.Models;

namespace Benson.Linux.UI;

/// <summary>Shows a page of ink on one monitor. What is new on it is drawn stroke by stroke, and a drawing that was moved slides there.</summary>
internal sealed class InkView : Control
{
    private const double SlideSeconds = 0.35;
    /// <summary>What makes ink readable on any background: soft edges of the opposite brightness, so much wider and so strong.</summary>
    private static readonly (double Grow, double Strength)[] Edges = [(3.4, 0.07), (2.2, 0.11), (1.1, 0.18)];

    private sealed class Piece(InkPart part)
    {
        public InkPart Part { get; } = part;
        /// <summary>The shapes to fill: three soft edges and the ink. For words only the ink.</summary>
        public Geometry?[] Shapes { get; set; } = [];
        public double Shown { get; set; } = -1;
        /// <summary>Of words, without the turn.</summary>
        public Rect Area { get; set; }
    }

    private readonly List<Piece> _pieces = [];
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch _clock = new();
    private InkPage _page = InkPage.Empty;
    private PointD _cameFrom;
    private bool _keepsStill;

    public InkView()
    {
        IsHitTestVisible = false;
        _timer.Tick += (_, _) =>
        {
            if (Seconds >= Math.Max(_page.Seconds, _cameFrom == PointD.Zero ? 0 : SlideSeconds)) _timer.Stop();
            InvalidateVisual();
        };
    }

    private double Seconds => _keepsStill ? double.MaxValue : _clock.Elapsed.TotalSeconds;

    /// <param name="cameFrom">Where a drawing that was moved was before, seen from where it is now.</param>
    /// <param name="keepsStill">The user asked the system for less movement.</param>
    public void Show(InkPage page, PointD cameFrom, bool keepsStill)
    {
        (_page, _cameFrom, _keepsStill) = (page, cameFrom, keepsStill);
        _pieces.Clear();
        foreach (var part in page.Parts) _pieces.Add(new Piece(part));
        _clock.Restart();
        if (keepsStill || page.Parts.Count == 0) _timer.Stop();
        else _timer.Start();
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (_pieces.Count == 0) return;
        double seconds = Seconds, slid = Math.Clamp(seconds / SlideSeconds, 0, 1), left = 1 - slid * slid * (3 - 2 * slid);
        using var place = context.PushTransform(Matrix.CreateTranslation(_cameFrom.X * left, _cameFrom.Y * left));
        foreach (var piece in _pieces)
        {
            double progress = piece.Part.Progress(seconds);
            if (progress == piece.Shown) continue;
            piece.Shown = progress;
            Prepare(piece, progress);
        }
        // Every soft edge lies under all of the ink, so that no line fades where it meets another.
        foreach (var piece in _pieces) Draw(context, piece, isEdge: true);
        foreach (var piece in _pieces) Draw(context, piece, isEdge: false);
    }

    private static void Prepare(Piece piece, double progress)
    {
        switch (piece.Part.Shape)
        {
            case InkStroke stroke:
                piece.Shapes = [.. Edges.Select(edge => GeometryOf(stroke.Line, progress, edge.Grow)), GeometryOf(stroke.Line, progress, 0)];
                break;
            case InkWords words when piece.Shapes.Length == 0:
            {
                var text = TextOf(words.Text, words.Size);
                double top = words.Center.Y - text.Height / 2, wide = text.Width + 24;
                piece.Shapes = [text.BuildGeometry(new Point(words.Center.X - text.MaxTextWidth / 2, top))];
                piece.Area = new Rect(words.Center.X - wide / 2, top - 12, wide, text.Height + 24);
                break;
            }
        }
    }

    private static void Draw(DrawingContext context, Piece piece, bool isEdge)
    {
        var part = piece.Part;
        if (piece.Shown <= 0) return;
        var other = part.OnDark ? Colors.Black : Colors.White;
        double strength = part.OnDark ? 1 : 2.2;
        var color = Color.FromRgb((byte)Math.Round(part.Color.Red * 255), (byte)Math.Round(part.Color.Green * 255), (byte)Math.Round(part.Color.Blue * 255));
        switch (part.Shape)
        {
            case InkStroke when isEdge:
                for (int i = 0; i < Edges.Length; i++)
                    if (piece.Shapes[i] is { } edge) context.DrawGeometry(new SolidColorBrush(other, Edges[i].Strength * strength), null, edge);
                break;
            case InkStroke:
                if (piece.Shapes[^1] is { } line) context.DrawGeometry(new SolidColorBrush(color), null, line);
                break;
            case InkWords words when piece.Shapes[0] is { } letters:
            {
                using var turn = context.PushTransform(TurnAround(words.Center.X, words.Center.Y, words.Tilt));
                using var soFar = context.PushClip(piece.Area.WithWidth(piece.Area.Width * piece.Shown));
                if (!isEdge)
                {
                    context.DrawGeometry(new SolidColorBrush(color), null, letters);
                    break;
                }
                foreach (var (grow, share) in Edges)
                    context.DrawGeometry(null, new Pen(new SolidColorBrush(other, Math.Min(1, share * strength * 1.4)), grow * 2, lineJoin: PenLineJoin.Round), letters);
                break;
            }
            case InkWash wash when !isEdge:
            {
                var r = new Rect(wash.Area.X, wash.Area.Y, wash.Area.Width, wash.Area.Height);
                double round = Math.Min(7, r.Height * 0.3);
                using var turn = context.PushTransform(TurnAround(wash.Area.MidX, wash.Area.MidY, -0.004));
                using var soFar = context.PushClip(r.WithWidth(r.Width * piece.Shown));
                context.DrawRectangle(new SolidColorBrush(color, part.OnDark ? 0.34 : 0.45), null, r, round, round);
                break;
            }
        }
    }

    private static Matrix TurnAround(double x, double y, double radians) =>
        Matrix.CreateTranslation(-x, -y) * Matrix.CreateRotation(radians) * Matrix.CreateTranslation(x, y);

    private static StreamGeometry GeometryOf(InkLine line, double progress, double grow)
    {
        var geometry = new StreamGeometry();
        using var context = geometry.Open();
        context.SetFillRule(FillRule.NonZero);
        foreach (var shape in line.Outline(progress, grow))
        {
            context.BeginFigure(new Point(shape[0].X, shape[0].Y), isFilled: true);
            for (int i = 1; i < shape.Count; i++) context.LineTo(new Point(shape[i].X, shape[i].Y));
            context.EndFigure(isClosed: true);
        }
        return geometry;
    }

    // ---------------- handwriting ----------------

    /// <summary>No Linux has a handwriting font for certain. Without one of these the words are in its usual font.</summary>
    private static readonly string[] HandwritingFonts =
        ["Patrick Hand", "Caveat Brush", "Comic Neue", "Comic Relief", "Humor Sans", "Purisa", "Segoe Print", "Comic Sans MS"];

    private static readonly Lazy<Typeface> Handwriting = new(() =>
    {
        try
        {
            var installed = FontManager.Current.SystemFonts.Select(font => font.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (HandwritingFonts.FirstOrDefault(installed.Contains) is { } name) return new Typeface(new FontFamily(name));
        }
        catch { }
        return new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.Medium);
    });

    /// <summary>The room that handwritten words take.</summary>
    public static SizeD TextSize(string text, double size)
    {
        var written = TextOf(text, size);
        return new SizeD(Math.Ceiling(written.Width), Math.Ceiling(written.Height));
    }

    /// <summary>Its lines are centered in <see cref="FormattedText.MaxTextWidth"/>.</summary>
    private static FormattedText TextOf(string text, double size) => new(
        text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Handwriting.Value, size, Brushes.White)
    {
        MaxTextWidth = size * InkPage.WidestWords,
        TextAlignment = TextAlignment.Center
    };
}
