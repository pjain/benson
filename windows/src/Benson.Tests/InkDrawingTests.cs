using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Benson.Core.Brain;
using Benson.Core.Ink;
using Benson.Core.Models;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>How a drawing is laid out and drawn. The Mac has the same tests (InkDrawingTests).</summary>
[TestFixture]
public sealed class InkDrawingTests
{
    private static readonly SizeD Screen = new(1512, 982);

    private static SizeD Size(string text, double size)
    {
        var lines = text.Split('\n');
        return new SizeD(lines.Max(line => line.Length) * size * 0.5, lines.Length * size * 1.3);
    }

    private static InkPage Page(IReadOnlyList<HUDDrawing> items, double luminance = 0.1, IReadOnlySet<Guid>? drawn = null) =>
        InkPage.Compose(items, Screen, drawn, Size, _ => luminance);

    private static HUDDrawing Make(
        HUDDrawingKind kind, double x, double y, double? endX = null, double? endY = null, double width = 48, double height = 48,
        string? label = null, string? color = null) =>
        new(Id($"{kind} {x} {y} {endX} {endY} {width} {height} {label} {color}"), kind, x, y, endX, endY, width, height, label, color);

    /// <summary>How a line wobbles comes from the id of its drawing: the same one in every run, so that no run is unlucky.</summary>
    private static Guid Id(FormattableString drawing) => new(MD5.HashData(Encoding.UTF8.GetBytes(drawing.ToString(CultureInfo.InvariantCulture))));

    private static HUDDrawing Label(string text, double x, double y, string? color = null) => Make(HUDDrawingKind.Label, x, y, label: text, color: color);

    private static HUDDrawing Box(double x, double y, double w, double h, string? color = null, string? label = null) =>
        Make(HUDDrawingKind.Box, x, y, width: w, height: h, label: label, color: color);

    private static HUDDrawing Arrow(double x, double y, double endX, double endY, string? label = null) =>
        Make(HUDDrawingKind.Arrow, x, y, endX, endY, label: label);

    private static RectD Bounds(InkPart part) => part.Shape switch
    {
        InkStroke stroke => stroke.Line.Area(),
        InkWords words => Around(words),
        InkWash wash => wash.Area,
        _ => RectD.Empty
    };

    private static RectD Around(InkWords words)
    {
        var z = Size(words.Text, words.Size);
        return new RectD(words.Center.X - z.Width / 2, words.Center.Y - z.Height / 2, z.Width, z.Height);
    }

    private static InkPart Part(InkPage page, HUDDrawing item, string name) => page.Parts.First(part => part.Id == $"{item.Id}-{name}");

    private static IReadOnlyList<PointD> Shaft(InkPage page, HUDDrawing item) => ((InkStroke)Part(page, item, "arrow0").Shape).Line.Points;

    private static bool Holds(RectD outer, RectD inner) => outer.Contains(inner.X, inner.Y) && outer.Contains(inner.Right, inner.Bottom);

    // ---------------- what the model asks for ----------------

    /// <summary>A flow in a row, as a model lays it out: boxes of one size, words of different lengths, an arrow back to the start.</summary>
    private static List<HUDDrawing> Flow()
    {
        string[] words = ["Read widely", "Notice good\nphrases", "Practice\nspeaking out loud", "Record &\nreview", "Speak"];
        string[] colors = ["blue", "green", "orange", "purple", "blue"];
        List<HUDDrawing> items = [Label("How to become articulate", 756, 250)];
        for (int i = 0; i < words.Length; i++)
        {
            double x = 140 + i * 250;
            items.Add(Box(x, 400, 180, 90, colors[i]));
            items.Add(Label(words[i], x + 90, 445));
            if (i > 0) items.Add(Arrow(x - 65, 445, x - 5, 445));
        }
        items.Add(Arrow(1230, 500, 230, 500));
        items.Add(Label("repeat every day", 756, 560));
        return items;
    }

    private static List<HUDDrawing> Marks() =>
    [
        Make(HUDDrawingKind.Circle, 300, 300, width: 60, height: 60, label: "Start here", color: "red"),
        Box(600, 260, 220, 80, "blue", label: "Your price"),
        Arrow(980, 420, 1180, 300, label: "Then this"),
        Make(HUDDrawingKind.Underline, 300, 600, width: 260, height: 20, color: "green"),
        Make(HUDDrawingKind.Highlight, 640, 600, width: 300, height: 26, color: "yellow"),
        Make(HUDDrawingKind.Line, 1000, 600, 1300, 640)
    ];

    /// <summary>
    /// A diagram with every step as the name of its box, as a model also asks for it: wide boxes close together, and
    /// arrows that start inside a box.
    /// </summary>
    private static List<HUDDrawing> NamedColumn()
    {
        string[] steps = ["Read widely and aloud", "Practice speaking daily", "Get feedback and record yourself", "Refine vocabulary and clarity"];
        string[] colors = ["blue", "green", "orange", "purple"];
        List<HUDDrawing> items = [Label("How to become articulate", 756, 353, "blue")];
        for (int i = 0; i < steps.Length; i++)
        {
            double y = 386 + i * 107;
            items.Add(Box(496, y, 520, 86, colors[i], label: steps[i]));
            if (i > 0) items.Add(Arrow(756, y - 92, 756, y + 2));
        }
        return items;
    }

    private static List<HUDDrawing> Branches() =>
    [
        Box(660, 220, 190, 80, "blue"), Label("Is it urgent?", 755, 260),
        Box(420, 480, 160, 80, "green"), Label("Do it now", 500, 520),
        Box(930, 480, 160, 80, "orange"), Label("Plan it", 1010, 520),
        Arrow(720, 300, 520, 475), Arrow(800, 300, 1000, 475), Label("yes", 580, 380), Label("no", 940, 380)
    ];

    // ---------------- layout ----------------

    [Test]
    public void TheNameOfADiagramsBoxStandsInTheBox()
    {
        var items = NamedColumn();
        var page = Page(items);
        var frames = new List<RectD>();
        foreach (var item in items.Where(item => item.Kind == HUDDrawingKind.Box))
        {
            RectD frame = Bounds(Part(page, item, "box")), words = Bounds(Part(page, item, "words"));
            Assert.That(Holds(frame.InsetBy(6, 4), words), Is.True, $"{item.Label}: {words} in {frame}");
            Assert.That(page.Parts.Count(part => part.Id == $"{item.Id}-words"), Is.EqualTo(1), "written once");
            Assert.That(frame.Width, Is.LessThan(460), "the box fits its words");
            frames.Add(frame);
        }
        foreach (var (a, b) in frames.Zip(frames.Skip(1))) Assert.That(b.Top - a.Bottom, Is.GreaterThan(14), "room for an arrow");
        // The title is a title: above everything, with its line.
        Assert.That(Bounds(Part(page, items[0], "words")).Bottom, Is.LessThan(frames[0].Top));
        Assert.That(Part(page, items[0], "title line"), Is.Not.Null);
    }

    [Test]
    public void MarksOnTheScreenStayWhereTheyAre()
    {
        // "Drag this here": an arrow between two things that were found on the screen is no diagram.
        HUDDrawing file = Box(200, 300, 260, 44, "blue", label: "This file"), place = Box(900, 500, 300, 160, "green", label: "Drop it here");
        var drag = Arrow(462, 322, 898, 560);
        Assert.That(InkPage.IsDiagram([file, place, drag]), Is.True);
        file = file with { IsOnTarget = true };
        place = place with { IsOnTarget = true };
        Assert.That(InkPage.IsDiagram([file, place, drag]), Is.False);
        var page = Page([file, place, drag]);
        foreach (var item in new[] { file, place })
        {
            RectD r = Bounds(Part(page, item, "box")), words = Bounds(Part(page, item, "words"));
            Assert.That(r.MidX, Is.EqualTo(item.X + item.Width / 2).Within(8));
            Assert.That(r.Width, Is.EqualTo(item.Width).Within(16));
            Assert.That(words.MidY, Is.LessThan(item.Y), "the name stands above what is marked");
        }
        Assert.That(InkPage.IsDiagram(Marks()), Is.False);
        Assert.That(file.MovedBy(5, 5).IsOnTarget, Is.True);
    }

    [Test]
    public void BoxesFitTheirWordsAndStandInLine()
    {
        var items = Flow();
        var page = Page(items);
        var rects = new List<RectD>();
        foreach (var item in items.Where(item => item.Kind == HUDDrawingKind.Box))
        {
            RectD r = Bounds(Part(page, item, "box")), words = Bounds(Part(page, item, "words"));
            Assert.That(Holds(r.InsetBy(6, 6), words), Is.True, $"{words} in {r}");
            Assert.That(Holds(new RectD(0, 0, Screen.Width, Screen.Height), r), Is.True);
            rects.Add(r);
        }
        var gaps = new List<double>();
        foreach (var (a, b) in rects.Zip(rects.Skip(1)))
        {
            Assert.That(a.MidY, Is.EqualTo(b.MidY).Within(6));
            Assert.That(a.Height, Is.EqualTo(b.Height).Within(9));
            gaps.Add(b.Left - a.Right);
        }
        Assert.That(gaps.Min(), Is.GreaterThan(24));
        Assert.That(gaps.Max() - gaps.Min(), Is.LessThan(9));
    }

    [Test]
    public void WordsInABoxAreNotWrittenTwice()
    {
        var words = Page(Flow()).Parts.Select(part => part.Shape).OfType<InkWords>().Select(shape => shape.Text).ToList();
        Assert.That(words, Is.Unique);
        Assert.That(words, Has.Count.EqualTo(7));
    }

    [Test]
    public void TheWordsOfAFrameAroundBoxesAreWritten()
    {
        List<HUDDrawing> items = [Box(300, 200, 700, 400), .. Branches().Take(4), Label("All of it", 380, 215)];
        items[1] = items[1] with { X = 500, Y = 300 };
        items[2] = items[2] with { X = 595, Y = 340 };
        var words = Page(items).Parts.Select(part => part.Shape).OfType<InkWords>().Select(shape => shape.Text);
        Assert.That(words, Is.EquivalentTo(new[] { "Is it urgent?", "Do it now", "All of it" }));
    }

    [Test]
    public void ArrowsRunFromEdgeToEdgeAndAroundWhatIsBetween()
    {
        var items = Flow();
        var page = Page(items);
        var boxes = items.Where(item => item.Kind == HUDDrawingKind.Box).Select(item => Bounds(Part(page, item, "box")).InsetBy(5, 5)).ToList();
        foreach (var item in items.Where(item => item.Kind == HUDDrawingKind.Arrow))
            Assert.That(Shaft(page, item).Any(p => boxes.Any(b => b.Contains(p))), Is.False, "an arrow goes through a box");
        var back = Bounds(Part(page, items.Last(item => item.Kind == HUDDrawingKind.Arrow), "arrow0"));
        Assert.That(back.Bottom, Is.GreaterThan(boxes.Max(b => b.Bottom) + 30));
        Assert.That(Bounds(Part(page, items[^1], "words")).Top, Is.GreaterThan(back.Bottom), "the words stay clear of the arrow");
    }

    [Test]
    public void WordsBesideArrowsStayApart()
    {
        var items = Branches();
        var page = Page(items);
        var words = page.Parts.Select(part => part.Shape).OfType<InkWords>().Select(Around).ToList();
        Assert.That(words, Has.Count.EqualTo(5));
        for (int i = 0; i < words.Count; i++)
            for (int k = i + 1; k < words.Count; k++) Assert.That(words[i].Intersects(words[k]), Is.False, $"{words[i]} {words[k]}");
        RectD yes = Bounds(Part(page, items[8], "words")), no = Bounds(Part(page, items[9], "words"));
        Assert.That(yes.Right, Is.LessThan(no.Left));
        foreach (var item in items.Where(item => item.Kind == HUDDrawingKind.Arrow))
            Assert.That(Shaft(page, item).Any(p => yes.InsetBy(2, 4).Contains(p) || no.InsetBy(2, 4).Contains(p)), Is.False, "words on an arrow");
    }

    [TestCase(1180, 300)]
    [TestCase(700, 300)]
    [TestCase(980, 700)]
    [TestCase(985, 120)]
    [TestCase(1300, 425)]
    public void AnArrowStartsAtItsWords(double x, double y)
    {
        var item = Arrow(980, 420, x, y, label: "Then this");
        var page = Page([item]);
        var words = Bounds(Part(page, item, "words"));
        Assert.That(Shaft(page, item).Any(p => words.InsetBy(2, 4).Contains(p)), Is.False);
        Assert.That(words.Center.DistanceTo(new PointD(980, 420)), Is.LessThan(80));
    }

    [Test]
    public void MarksStayWhereTheyWereAskedFor()
    {
        var items = Marks();
        var page = Page(items);
        var box = Bounds(Part(page, items[1], "box"));
        Assert.That(box.MidX, Is.EqualTo(710).Within(5));
        Assert.That(box.MidY, Is.EqualTo(300).Within(5));
        Assert.That(box.Width, Is.EqualTo(220).Within(12));
        Assert.That(box.Height, Is.EqualTo(80).Within(12));
        var circle = Bounds(Part(page, items[0], "circle"));
        Assert.That(Holds(circle, new RectD(275, 275, 50, 50)), Is.True);
        Assert.That(circle.MidX, Is.EqualTo(300).Within(8));
        Assert.That(Shaft(page, items[2])[^1].DistanceTo(new PointD(1180, 300)), Is.LessThan(5));
        Assert.That(page.Parts.Count(part => part.Shape is InkWords), Is.EqualTo(3));
    }

    [Test]
    public void WordsFillTheSpaceTheyWereGiven()
    {
        var small = Label("Hello", 700, 500);
        var big = small with { Width = 600, Height = 300, FillsItsSize = true };
        Assert.That(((InkWords)Part(Page([small]), small, "words").Shape).Size, Is.EqualTo(InkPage.WordSize - 2));
        var words = Bounds(Part(Page([big]), big, "words"));
        Assert.That(words.Width, Is.EqualTo(576.9).Within(1), "as high as it may be");
        Assert.That(words.Height, Is.EqualTo(300).Within(1));
        Assert.That(words.MidX, Is.EqualTo(700).Within(1));
    }

    // ---------------- drawing ----------------

    [Test]
    public void OneThingAfterTheOther()
    {
        var page = Page(Flow());
        Assert.That(page.Parts[0].Id, Does.EndWith("words"), "the title comes first");
        foreach (var (a, b) in page.Parts.Zip(page.Parts.Skip(1))) Assert.That(b.Start, Is.EqualTo(a.Start + a.Duration).Within(0.001));
        Assert.That(page.Seconds, Is.LessThanOrEqualTo(DrawingsOnScreen.LongestDrawing + 0.001));
        Assert.That(Page([.. Marks().Take(1)]).Seconds, Is.LessThan(1));
        var last = page.Parts[^1];
        Assert.That(last.Progress(last.Start), Is.Zero);
        Assert.That(last.Progress(page.Seconds), Is.EqualTo(1).Within(0.001));
    }

    [Test]
    public void WhatIsAlreadyDrawnIsNotDrawnAgain()
    {
        var items = Marks();
        var page = Page(items, drawn: items.Take(5).Select(item => item.Id).ToHashSet());
        Assert.That(page.Parts.Where(part => !part.Id.StartsWith(items[5].Id.ToString(), StringComparison.Ordinal)).All(part => part.Progress(0) == 1), Is.True);
        Assert.That(page.Parts[^1].Start, Is.Zero);
    }

    [Test]
    public void AMovedDrawingSlidesAndIsNotDrawnAgain()
    {
        var items = Marks();
        var store = new InkPageStore();
        bool Update(IReadOnlyList<HUDDrawing> now) => store.Update(now, Screen, Size, _ => 0.1);
        Assert.That(Update(items), Is.True);
        Assert.That(store.Page.Seconds, Is.GreaterThan(0));
        Assert.That(Update([.. items]), Is.False, "nothing new");
        Assert.That(Update([.. items.Select(item => item.MovedBy(40, -20))]), Is.True);
        Assert.That(store.Page.Seconds, Is.Zero);
        Assert.That(store.CameFrom, Is.EqualTo(new PointD(-40, 20)));
        Assert.That(Update([]), Is.True);
        Assert.That(store.Page.Parts, Is.Empty);
    }

    [Test]
    public void TheSameDrawingAlwaysLooksTheSame()
    {
        var items = Flow();
        Assert.That(Page(items).Parts.Select(Bounds), Is.EqualTo(Page(items).Parts.Select(Bounds)));
    }

    [Test]
    public void AStrokeGrowsFromItsStart()
    {
        var line = new InkPen(Guid.NewGuid()).Line(new PointD(0, 0), new PointD(300, 0));
        Assert.That(line.Outline(0), Is.Empty);
        double Reach(double progress) => line.Outline(progress).SelectMany(shape => shape).Max(p => p.X);
        Assert.That(Reach(0.5), Is.EqualTo(150).Within(12));
        Assert.That(Reach(1), Is.EqualTo(300).Within(6));
        Assert.That(line.Outline(1, grow: 3).SelectMany(shape => shape).Max(p => p.Y), Is.GreaterThan(line.Area().Bottom + 2));
    }

    [Test]
    public void InkShowsUpOnDarkAndLight()
    {
        foreach (string? name in new[] { null, "blue", "green", "yellow", "red", "purple", "pink", "orange", "white", "black", "#222222", "#F4F4F4", "#3366FF" })
        {
            Assert.That((InkColor.Named(name, onDark: true) ?? InkColor.Main(onDark: true)).Luminance, Is.GreaterThan(0.42), name);
            Assert.That((InkColor.Named(name, onDark: false) ?? InkColor.Main(onDark: false)).Luminance, Is.LessThan(0.56), name);
        }
        Assert.That(InkColor.Named("a nice one", onDark: true), Is.Null);
    }

    [TestCase(0, 0)]
    [TestCase(1, 900)]
    [TestCase(4000, 2)]
    [TestCase(28, 22)]
    public void StrokesSurviveOddShapes(double w, double h)
    {
        var page = Page(
        [
            Box(-50, -50, w, h), Make(HUDDrawingKind.Circle, 5, 5, width: w, height: h), Arrow(10, 10, 10, 10, label: "Here"),
            Make(HUDDrawingKind.Underline, 3, 970, width: w, height: h)
        ]);
        foreach (var part in page.Parts)
        {
            var r = Bounds(part);
            Assert.That(double.IsFinite(r.X) && double.IsFinite(r.Y) && double.IsFinite(r.Width), Is.True, part.Id);
            Assert.That(r.IsEmpty && part.Id.EndsWith("box", StringComparison.Ordinal), Is.False, $"{w} x {h}");
        }
        Assert.That(Page([]).Parts, Is.Empty);
    }
}
