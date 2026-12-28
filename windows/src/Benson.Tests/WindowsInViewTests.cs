using Benson.Core.Abstractions;
using Benson.Core.Accessibility;
using Benson.Core.Models;
using Benson.Core.Security;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>
/// Which windows show in a picture of the screen, and what Benson does about a browser that has a bank page in one of them. The
/// Mac has the same tests (WindowsInViewTests).
/// </summary>
[TestFixture]
public sealed class WindowsInViewTests
{
    private static readonly RectD Screen = new(0, 0, 1_500, 900);

    private static WindowOnScreen Window(int id, RectD frame, bool covers = true) => new(new RunningAppInfo(id, "App", "app", id), frame, Covers: covers);

    private static List<WindowsInView.Shown> Shown(params RectD[] fromTop) => WindowsInView.Of([.. fromTop.Select((frame, i) => Window(i + 1, frame))]);

    private static int[] Ids(List<WindowsInView.Shown> shown) => [.. shown.Select(s => (int)s.Window.App.MainWindowHandle)];

    private static double Area(WindowsInView.Shown shown) => shown.Parts.Sum(p => p.Width * p.Height);

    [Test]
    public void AWindowBehindAnotherDoesNotShow() => Assert.That(Ids(Shown(Screen, new(100, 100, 500, 500))), Is.EqualTo(new[] { 1 }));

    [Test]
    public void WindowsSideBySideBothShow()
    {
        RectD left = new(0, 0, 750, 900), right = new(750, 0, 750, 900);
        var shown = Shown(left, right);
        Assert.That(Ids(shown), Is.EqualTo(new[] { 1, 2 }));
        Assert.That(shown[1].Parts, Is.EqualTo(new[] { right }));
    }

    [Test]
    public void OnlyThePartThatShowsCounts()
    {
        var front = new RectD(200, 200, 400, 300);
        var shown = Shown(front, Screen);
        Assert.That(shown, Has.Count.EqualTo(2));
        Assert.That(Area(shown[1]), Is.EqualTo(1_500 * 900 - 400 * 300));
        Assert.That(shown[1].Parts.All(p => p.Intersect(front).IsEmpty), Is.True, "what is painted over must not reach into the window in front");
    }

    [Test]
    public void TwoWindowsTogetherCanHideAThird() =>
        Assert.That(Ids(Shown(new(0, 0, 800, 900), new(700, 0, 800, 900), Screen)), Is.EqualTo(new[] { 1, 2 }));

    /// <summary>What lies behind a window that is see-through can be in the picture.</summary>
    [Test]
    public void ASeeThroughWindowHidesNothing()
    {
        var shown = WindowsInView.Of([Window(1, Screen, covers: false), Window(2, Screen)]);
        Assert.That(Ids(shown), Is.EqualTo(new[] { 1, 2 }));
        Assert.That(Area(shown[1]), Is.EqualTo(1_500 * 900));
    }

    [Test]
    public void OnlyWhatShowsOfAHiddenWindowIsPaintedOver()
    {
        RectD front = new(0, 0, 1_000, 900), bank = new(600, 0, 900, 900);
        Assert.That(WindowsInView.PartsOf([Window(1, front), Window(2, bank)], static w => w.App.Pid == 2), Is.EqualTo(new[] { new RectD(1_000, 0, 500, 900) }), "the app in use stays readable");
        Assert.That(WindowsInView.PartsOf([Window(1, front, covers: false), Window(2, bank)], static w => w.App.Pid == 2), Is.EqualTo(new[] { bank }));
        Assert.That(WindowsInView.PartsOf([Window(1, Screen), Window(2, bank)], static w => w.App.Pid == 2), Is.Empty);
        Assert.That(WindowsInView.PartsOf([Window(1, front), Window(2, bank)], static _ => false), Is.Empty);
    }

    // ---------------- what happens to the browser ----------------

    private static readonly Dictionary<IntPtr, SensitiveSiteMatch> Nothing = [], ABank = new() { [7] = SensitiveSiteMatch.BuiltIn };

    [Test]
    public void ABrowserInUseStaysInUseWhenOnlyItsOtherWindowShowsABank()
    {
        var (hide, paintOver) = SensitiveSiteGuard.Verdict(isInUse: true, page: null, ABank);
        Assert.That(hide, Is.Null);
        Assert.That(paintOver, Is.EqualTo(new IntPtr[] { 7 }));
    }

    [Test]
    public void ABrowserBesideTheAppInUseIsLeftOut()
    {
        foreach (var others in new[] { Nothing, ABank })
        {
            var (hide, paintOver) = SensitiveSiteGuard.Verdict(isInUse: false, SensitiveSiteMatch.BuiltIn, others);
            Assert.That(hide, Is.EqualTo(SensitiveSiteMatch.BuiltIn));
            Assert.That(paintOver, Is.Empty);
        }
        Assert.That(SensitiveSiteGuard.Verdict(isInUse: false, page: null, new Dictionary<IntPtr, SensitiveSiteMatch> { [7] = SensitiveSiteMatch.HiddenByUser }).Hide, Is.EqualTo(SensitiveSiteMatch.HiddenByUser));
    }

    [Test]
    public void ABrowserWithNothingToHideIsLeftAlone()
    {
        foreach (bool isInUse in new[] { true, false })
        {
            var (hide, paintOver) = SensitiveSiteGuard.Verdict(isInUse, page: null, Nothing);
            Assert.That(hide, Is.Null);
            Assert.That(paintOver, Is.Empty);
        }
    }

    private static readonly RectD Left = new(0, 0, 750, 900), Right = new(750, 0, 750, 900);

    private static RunningAppInfo Chrome(int window) => new(4242, "Google Chrome", "chrome", window);

    /// <summary>A screen with windows on it, and the page that each window of a browser shows.</summary>
    private sealed class Desk
    {
        public readonly SensitiveSiteGuard Guard = new();
        public readonly Dictionary<int, string?> Pages = [];
        public List<WindowOnScreen> FromTop = [];
        public int Reads;

        public Desk()
        {
            BrowserTabAddress Page(IntPtr window)
            {
                Reads++;
                return Pages.GetValueOrDefault((int)window) is { } page ? new BrowserTabAddress(page, true) : BrowserTabAddress.Unknown;
            }
            Guard.Configure(() => FromTop[0].App, app => Page(app.MainWindowHandle), _ => true, window => Page(window.App.MainWindowHandle), () => FromTop);
        }

        public bool HidesChrome => Guard.IsHiding("Google Chrome", "chrome");
    }

    [Test]
    public void ABankPageBesideTheAppInUseIsNoticed()
    {
        var desk = new Desk { FromTop = [Window(1, Left), new(Chrome(2), Right, "Accounts")], Pages = { [2] = "https://online.chase.com/accounts" } };
        Assert.That(desk.Guard.RefusalForFrontmostApp(), Is.Null, "the app in use has nothing to do with it");
        Assert.That(desk.HidesChrome, Is.True);
        int reads = desk.Reads;
        Assert.That(desk.Guard.RefusalForFrontmostApp(), Is.Null);
        Assert.That(desk.Reads, Is.EqualTo(reads), "it was looked up a moment ago");

        desk.Pages[2] = null;
        desk.Guard.Refresh();
        Assert.That(desk.HidesChrome, Is.True, "a page that cannot be read may still be the same");
        desk.Pages[2] = "https://news.example.org/";
        desk.Guard.Refresh();
        Assert.That(desk.HidesChrome, Is.False);
    }

    [Test]
    public void ABankPageThatNothingShowsOfHidesNothing()
    {
        var desk = new Desk { FromTop = [Window(1, Screen), new(Chrome(2), Right)], Pages = { [2] = "https://online.chase.com/accounts" } };
        desk.Guard.Refresh();
        Assert.That(desk.HidesChrome, Is.False);
        Assert.That(desk.Reads, Is.Zero);

        // Nobody knows where windows are under Wayland.
        desk.FromTop = [Window(1, Screen), new(Chrome(2), RectD.Empty, Covers: false)];
        desk.Guard.Refresh();
        Assert.That(desk.HidesChrome, Is.True);
    }

    [Test]
    public void AnotherWindowOfTheBrowserInUseIsPaintedOver()
    {
        var desk = new Desk { FromTop = [new(Chrome(1), Left), new(Chrome(2), Right)], Pages = { [1] = "https://news.example.org/", [2] = "https://online.chase.com/accounts" } };
        int told = 0;
        desk.Guard.MorePaintedOver += () => told++;
        long before = desk.Guard.Generation;
        Assert.That(desk.Guard.RefusalForFrontmostApp(), Is.Null, "the browser stays in use");
        Assert.That((desk.HidesChrome, desk.Guard.IsPaintedOver(1), desk.Guard.IsPaintedOver(2)), Is.EqualTo((false, false, true)));
        Assert.That(desk.Guard.Generation, Is.GreaterThan(before), "a picture from before shows that page");
        desk.Pages[2] = null;
        desk.Guard.Refresh();
        Assert.That((desk.Guard.IsPaintedOver(2), told), Is.EqualTo((true, 1)), "it cannot be read now, and is told only once");

        // The user goes to it: the whole browser is hidden then.
        desk.Pages[2] = "https://online.chase.com/accounts";
        desk.FromTop.Reverse();
        Assert.That(desk.Guard.RefusalForFrontmostApp(maxAgeMs: 0), Is.EqualTo(SensitiveSites.BuiltInRefusal));
        Assert.That(desk.Guard.IsPaintedOver(2), Is.False);

        desk.FromTop.Reverse();
        desk.Pages[2] = "https://news.example.org/";
        desk.Guard.Refresh();
        Assert.That((desk.HidesChrome, desk.Guard.IsPaintedOver(2)), Is.EqualTo((false, false)));
    }

    /// <summary>A page beside another app hardly ever changes by itself.</summary>
    [Test]
    public void APageBesideTheAppInUseIsLookedUpLessOften()
    {
        var desk = new Desk { FromTop = [Window(1, Left), new(Chrome(2), Right)], Pages = { [2] = "https://news.example.org/" } };
        for (int second = 0; second < 10; second++) desk.Guard.Tick();
        Assert.That(desk.Reads, Is.EqualTo(2));
        desk.FromTop.Reverse();
        desk.Reads = 0;
        for (int second = 0; second < 10; second++) desk.Guard.Tick();
        Assert.That(desk.Reads, Is.EqualTo(10), "in the browser in use");
    }

    /// <summary>A window that is being watched need not be the one in front, so its own page counts.</summary>
    [Test]
    public void AWindowOfABrowserIsAskedForItsOwnPage()
    {
        var guard = new SensitiveSiteGuard();
        guard.UpdateUserEntries(["mybank.com"]);
        var chrome = new RunningAppInfo(4242, "Google Chrome", "chrome");
        OpenWindow game = new("Game", chrome with { MainWindowHandle = 1 }), bank = new("Accounts", chrome with { MainWindowHandle = 2 }), odd = new("Odd", chrome with { MainWindowHandle = 3 });
        Assert.That(guard.ShowsHiddenPage(bank), Is.False, "nobody can read addresses yet");

        guard.Configure(() => chrome, _ => BrowserTabAddress.Unknown, readWindow: window => window.Title switch
        {
            "Game" => new BrowserTabAddress("https://chess.example.org/", true),
            "Accounts" => new BrowserTabAddress("https://online.mybank.com/accounts", true),
            _ => BrowserTabAddress.Unknown
        });
        Assert.That(guard.ShowsHiddenPage(game), Is.False);
        Assert.That(guard.ShowsHiddenPage(bank), Is.True);
        Assert.That(guard.ShowsHiddenPage(odd), Is.False);
    }
}
