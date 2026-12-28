using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>The bar stays where it was dragged to on each display, always in full view, and follows the display in use.</summary>
[TestFixture]
public sealed class TopBarPositionTests
{
    // A laptop with a taskbar of 48, and a larger display at 150% to the right of it.
    private static readonly TopBarScreen Laptop = new("laptop", new RectD(0, 0, 1512, 982), new RectD(0, 0, 1512, 934));
    private static readonly TopBarScreen External = new("external", new RectD(1512, 0, 2560, 1440), new RectD(1512, 0, 2560, 1368), 1.5);
    private static readonly TopBarScreen[] Both = [Laptop, External];
    private static readonly SizeD BarSize = new(276, 36);
    private static readonly PointD OnLaptop = new(700, 500), OnExternal = new(2600, 700);

    private static readonly TopBarSpot TopLeft = new(StatusPillPlacement.TopLeft), TopRight = new(StatusPillPlacement.TopRight);

    private NameCheckTests.TempFolder _folder = null!;
    private AppState _state = null!;
    private TopBarPlacer _placer = null!;

    [SetUp]
    public void SetUp()
    {
        _folder = new NameCheckTests.TempFolder();
        _state = _folder.NewState(new InMemorySecretStore());
        _placer = new TopBarPlacer(_state);
    }

    [TearDown]
    public void TearDown() => _folder.Dispose();

    private static RectD Bar(TopBarSpot spot, TopBarScreen screen) => TopBarGeometry.BarFrame(spot, BarSize, screen);

    private static RectD Moved(RectD bar, double x, double y) => bar with { X = bar.X + x, Y = bar.Y + y };

    private static void AssertInside(RectD rect, RectD bounds) => Assert.Multiple(() =>
    {
        Assert.That(rect.Left, Is.GreaterThanOrEqualTo(bounds.Left));
        Assert.That(rect.Right, Is.LessThanOrEqualTo(bounds.Right));
        Assert.That(rect.Top, Is.GreaterThanOrEqualTo(bounds.Top));
        Assert.That(rect.Bottom, Is.LessThanOrEqualTo(bounds.Bottom));
    });

    [Test]
    public void TheSlotsAreAlongTheTop()
    {
        foreach (var screen in Both)
        {
            Assert.That(Bar(TopBarSpot.TopCenter, screen).MidX, Is.EqualTo(screen.Frame.MidX).Within(1));
            Assert.That(Bar(TopLeft, screen).MidX, Is.EqualTo(screen.Frame.Left + 200 * screen.Scale).Within(1));
            Assert.That(Bar(TopRight, screen).MidX, Is.EqualTo(screen.Frame.Right - 200 * screen.Scale).Within(1));
            foreach (var spot in TopBarSpot.SnapSpots) Assert.That(Bar(spot, screen).Top, Is.EqualTo(screen.WorkArea.Top + 10 * screen.Scale));
        }
        Assert.That(Bar(TopBarSpot.TopCenter, External).Width, Is.EqualTo(276 * 1.5));
    }

    [Test]
    public void EachDisplayRemembersItsOwnSpot()
    {
        _state.StatusPillPlacement = "topRight";
        Assert.That(_state.TopBarSpotOn("laptop"), Is.EqualTo(TopRight), "the old setting counts where the bar was never moved");
        _state.MoveTopBar("laptop", new TopBarSpot(null, 0.1, 0.8));
        _state.MoveTopBar("external", TopLeft);
        Assert.That(_state.TopBarSpotOn("laptop"), Is.EqualTo(new TopBarSpot(null, 0.1, 0.8)));
        Assert.That(_state.TopBarSpotOn("external"), Is.EqualTo(TopLeft));
        Assert.That(_state.TopBarSpotOn("projector"), Is.EqualTo(TopRight));
        Assert.That(_state.IsTopBarAtTopCenter, Is.False);

        _state.ResetTopBarPosition();
        Assert.That(_state.IsTopBarAtTopCenter, Is.True);
        foreach (string display in new[] { "laptop", "external", "projector" })
            Assert.That(_state.TopBarSpotOn(display), Is.EqualTo(TopBarSpot.TopCenter));
    }

    [Test]
    public void ASpotIsReadAsItWasWritten()
    {
        foreach (var spot in new[] { TopBarSpot.TopCenter, TopLeft, TopRight, new TopBarSpot(null, 0.25, 0.5), new TopBarSpot(null, 1, 0) })
            Assert.That(TopBarSpot.Read(spot.Written), Is.EqualTo(spot));
        Assert.That(TopBarSpot.Read("nonsense"), Is.EqualTo(TopBarSpot.TopCenter));
        Assert.That(TopBarSpot.Read(null), Is.EqualTo(TopBarSpot.TopCenter));
    }

    [Test]
    public void ASpotSurvivesAnotherResolution()
    {
        var area = TopBarGeometry.Bounds(Laptop);
        var dropped = new RectD(area.Right - 276, area.MidY - 18, 276, 36);
        var spot = TopBarGeometry.SpotOf(dropped, Laptop);
        Assert.That(spot.Slot, Is.Null);
        Assert.That((spot.X, spot.Y), Is.EqualTo((1.0, 0.5)));
        Assert.That(Bar(spot, Laptop).Left, Is.EqualTo(dropped.Left).Within(1));

        var larger = new TopBarScreen("laptop", new RectD(0, 0, 1800, 1169), new RectD(0, 0, 1800, 1121));
        var moved = Bar(spot, larger);
        Assert.That(moved.Right, Is.EqualTo(TopBarGeometry.Bounds(larger).Right));
        Assert.That(moved.MidY, Is.EqualTo(TopBarGeometry.Bounds(larger).MidY).Within(2));
    }

    [Test]
    public void TheBarIsAlwaysFullyOnTheDisplay()
    {
        var area = TopBarGeometry.Bounds(Laptop);
        foreach (var (x, y) in new[] { (-500.0, 2000.0), (3000, -400), (700, 990), (700, 10), (-10, 500), (1600, 500) })
        {
            var proposed = new RectD(x, y, 276, 36);
            AssertInside(TopBarGeometry.DraggedBarFrame(proposed, Laptop), area);
            AssertInside(Bar(TopBarGeometry.SpotOf(proposed, Laptop), Laptop), area);
        }
        foreach (var spot in new[] { new TopBarSpot(null, 7, -3), new TopBarSpot(null, -1, 9), new TopBarSpot(null, double.NaN, 0.5), TopLeft, TopRight })
            AssertInside(Bar(spot, Laptop), area);

        // The taskbar on the left pushes the left slot along.
        var barLeft = new TopBarScreen("left", new RectD(0, 0, 1512, 982), new RectD(120, 0, 1392, 982));
        AssertInside(Bar(TopLeft, barLeft), TopBarGeometry.Bounds(barLeft));
        Assert.That(TopBarGeometry.Clamp(new RectD(50, 0, 900, 10), new RectD(0, 0, 500, 100)).Left, Is.Zero, "too wide, it keeps to the left");
    }

    [Test]
    public void NearASlotItSnaps()
    {
        var center = Bar(TopBarSpot.TopCenter, Laptop);
        Assert.That(TopBarGeometry.DraggedBarFrame(Moved(center, 15, 12), Laptop), Is.EqualTo(center));
        Assert.That(TopBarGeometry.SpotOf(Moved(center, 15, 12), Laptop), Is.EqualTo(TopBarSpot.TopCenter));
        var far = Moved(center, 40, 0);
        Assert.That(TopBarGeometry.DraggedBarFrame(far, Laptop), Is.EqualTo(far));
        var spot = TopBarGeometry.SpotOf(far, Laptop);
        Assert.That((spot.Slot, spot.Y), Is.EqualTo(((StatusPillPlacement?)null, 0.0)), "still along the top");
        Assert.That(TopBarGeometry.SpotOf(Moved(Bar(TopLeft, Laptop), -10, 10), Laptop), Is.EqualTo(TopLeft));
        Assert.That(TopBarGeometry.SpotOf(Moved(Bar(TopRight, Laptop), 12, 0), Laptop), Is.EqualTo(TopRight));
        Assert.That(TopBarGeometry.SnapSpot(new RectD(600, 400, 276, 36), Laptop), Is.Null);
    }

    [Test]
    public void CardsOpenAboveTheBarInTheLowerHalf()
    {
        bool Above(TopBarSpot spot) => TopBarGeometry.CardsOpenAbove(Bar(spot, Laptop), Laptop);
        Assert.That(Above(TopBarSpot.TopCenter), Is.False);
        Assert.That(Above(new TopBarSpot(null, 0.8, 0.3)), Is.False);
        Assert.That(Above(new TopBarSpot(null, 0.2, 0.7)), Is.True);
        Assert.That(Above(new TopBarSpot(null, 0.5, 1)), Is.True);
    }

    [Test]
    public void TheWindowHoldsTheBarInItsPlace()
    {
        var window = new SizeD(384, 300);
        var high = new TopBarPlace(External, Bar(TopBarSpot.TopCenter, External), OpensAbove: false);
        var corner = TopBarGeometry.WindowOrigin(high, window, content: 276, above: 4, below: 28);
        Assert.That(corner.Y + 4 * 1.5, Is.EqualTo(high.Bar.Top).Within(1));
        Assert.That(corner.X + 192 * 1.5, Is.EqualTo(high.Bar.MidX).Within(1));

        var low = new TopBarPlace(Laptop, Bar(new TopBarSpot(null, 0.5, 1), Laptop), OpensAbove: true);
        corner = TopBarGeometry.WindowOrigin(low, window, content: 276, above: 4, below: 28);
        Assert.That(corner.Y + 300 - 28, Is.EqualTo(low.Bar.Bottom).Within(1), "it grows upwards");

        // A card that is wider than the bar moves in from the edge of the display.
        Assert.That(TopBarGeometry.CenteringOffset(456, 900, 140), Is.EqualTo(-88));
        Assert.That(TopBarGeometry.CenteringOffset(456, 140, 900), Is.EqualTo(88));
        Assert.That(TopBarGeometry.CenteringOffset(276, 600, 600), Is.Zero);
    }

    [Test]
    public void ItStaysOnItsDisplayUntilItIsReleased()
    {
        Assert.That(_placer.Place(Both, OnExternal, BarSize)?.Screen.Key, Is.EqualTo("external"), "the display in use");
        Assert.That(_placer.Place(Both, OnLaptop, BarSize)?.Screen.Key, Is.EqualTo("external"), "it does not jump while it is busy");
        _placer.Release();
        Assert.That(_placer.Place(Both, OnLaptop, BarSize)?.Screen.Key, Is.EqualTo("laptop"));
        _placer.Release();
        _placer.Place(Both, OnExternal, BarSize);
        Assert.That(_placer.Place([Laptop], new PointD(-999, -999), BarSize)?.Screen.Key, Is.EqualTo("laptop"), "its display is gone");
        _placer.Release();
        Assert.That(_placer.Place(Both, null, BarSize)?.Screen.Key, Is.EqualTo("laptop"), "the main one when the pointer is not known");
        Assert.That(_placer.Place([], OnLaptop, BarSize), Is.Null);
        Assert.That(TopBarGeometry.ScreenIndex(new PointD(1500, 1200), [Laptop.Frame, External.Frame]), Is.EqualTo(1), "between two displays the nearest one counts");
    }

    [Test]
    public void APressIsAClickUntilItMoves()
    {
        var at = _placer.Place(Both, OnLaptop, BarSize)!.Value.Bar;
        var press = at.Center;
        _placer.Press(press);
        Assert.That(_placer.Move(new PointD(press.X + 3, press.Y + 3), Both), Is.False);
        Assert.That(_placer.Drop(), Is.False, "a click");
        Assert.That(_placer.Move(new PointD(press.X + 300, press.Y + 300), Both), Is.False, "nothing is pressed any more");

        _placer.Press(press);
        Assert.That(_placer.Move(new PointD(press.X + 100, press.Y + 300), Both), Is.True);
        Assert.That(_placer.IsDragging, Is.True);
        Assert.That(_placer.Place(Both, OnExternal, BarSize)?.Bar, Is.EqualTo(Moved(at, 100, 300)), "under the pointer, whatever else happens");
        Assert.That(_placer.Drop(), Is.True);
        Assert.That(_state.TopBarSpotOn("laptop").Slot, Is.Null);
        var dropped = _placer.Place(Both, OnExternal, BarSize)!.Value.Bar;
        Assert.That(dropped.Left, Is.EqualTo(at.Left + 100).Within(1), "and there it stays");
        Assert.That(dropped.Top, Is.EqualTo(at.Top + 300).Within(1));
    }

    [Test]
    public void ItCanBeDraggedToAnotherDisplay()
    {
        var at = _placer.Place(Both, OnLaptop, BarSize)!.Value.Bar;
        _placer.Press(at.Center);
        Assert.That(_placer.Move(new PointD(2700, 700), Both), Is.True);
        var there = _placer.Place(Both, new PointD(2700, 700), BarSize)!.Value;
        Assert.That(there.Screen.Key, Is.EqualTo("external"));
        Assert.That(there.Bar.Width, Is.EqualTo(276 * 1.5), "as large as things are there");
        Assert.That((there.Bar.MidX, there.Bar.MidY), Is.EqualTo((2700.0, 700.0)), "with the pointer where it took hold of it");
        _placer.Drop();
        Assert.That(_state.TopBarSpotOn("external").Slot, Is.Null);
        Assert.That(_state.TopBarSpotOn("laptop"), Is.EqualTo(TopBarSpot.TopCenter));
    }
}
