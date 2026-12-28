using Benson.Core.Browser;
using Benson.Core.Models;
using Benson.Core.Security;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>Sites the user named, by their address, by another address of the same site, or by what they call them.</summary>
[TestFixture]
public sealed class RequestedSiteTests
{
    /// <summary>What a command of the user adds to the sites Benson may open without asking.</summary>
    private static HashSet<string> Requested(string command)
    {
        var sites = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        sites.UnionWith(BrowserUrlHelpers.ExtractHosts(command));
        sites.UnionWith(RequestedSitePolicy.SpokenNames(command));
        return sites;
    }

    private static SafetyRisk? Link(string url, IReadOnlySet<string> allowed) =>
        SafetyGate.EvaluateRisk(new ActionStep { Op = "open_url", Url = url }, webTainted: true, allowedWebHosts: allowed);

    [TestCase("Take me to X.")]
    [TestCase("take me to X")]
    [TestCase("Go to X!")]
    [TestCase("Open X,")]
    public void XIsNamedWhateverStandsBehindIt(string command)
    {
        Assert.That(BrowserUrlHelpers.ExtractHosts(command), Does.Contain("x.com"));
        Assert.That(Link("https://x.com", Requested(command)), Is.Null);
    }

    [Test]
    public void TwitterAndXAreOneSite()
    {
        var allowed = Requested("Take me to X.");
        Assert.That(Link("https://twitter.com/home", allowed), Is.Null);
        Assert.That(Link("https://mobile.twitter.com/explore", allowed), Is.Null);
        Assert.That(Link("https://x.com/home", Requested("open twitter")), Is.Null);
        Assert.That(Link("https://twitter.com", Requested("open twitter")), Is.Null);
        Assert.That(Link("https://youtu.be/dQw4w9WgXcQ", Requested("go to youtube")), Is.Null);
        Assert.That(Link("https://www.youtube.com/watch?v=dQw4w9WgXcQ", new HashSet<string> { "youtu.be" }), Is.Null);
        Assert.That(Link("https://t.co/abc123", allowed), Is.Not.Null, "a shortener can point anywhere");
    }

    [TestCase("take me to crazy games", "https://www.crazygames.com")]
    [TestCase("take me to crazy games", "https://crazy-games.com")]
    [TestCase("open chess and start a game", "https://www.chess.com/play")]
    [TestCase("go to the new york times", "https://www.nytimes.com")]
    [TestCase("open hacker news", "https://news.ycombinator.com")]
    [TestCase("take me to a gemini chat", "https://gemini.google.com/app")]
    [TestCase("look it up on imdb", "https://m.imdb.com/title")]
    public void SpokenWordsNameTheSite(string command, string url) => Assert.That(Link(url, Requested(command)), Is.Null);

    [TestCase("take me to crazy games", "https://evil-exfil.com/?q=1")]
    [TestCase("take me to the news", "https://me.com")]
    [TestCase("take me to the news", "https://takeme.com")]
    [TestCase("take me to crazy games", "https://secret.crazygames.com")]
    [TestCase("take me to crazy games", "https://evil.games")]
    public void ASiteNobodyNamedIsAskedAbout(string command, string url) => Assert.That(Link(url, Requested(command)), Is.Not.Null);

    [Test]
    public void TheFrontPageOfASiteTheUserPointsAtIsOpened()
    {
        static SafetyRisk? Said(string command, string url) =>
            SafetyGate.EvaluateRisk(new ActionStep { Op = "open_url", Url = url }, webTainted: true, outbound: new SafetyOutboundContext(UserCommand: command));

        foreach (string url in new[] { "https://example.com", "https://www.example.org/", "http://example.net" })
        {
            foreach (string said in new[] { "go to the site they mention", "can you open that website", "take me to the link in this post", "visit their page" })
                Assert.That(Said(said, url), Is.Null, $"{url} {said}");
            // Nobody asked for a site: a page may have.
            foreach (string said in new[] { "", "what does this page say", "summarize the site", "don't open that site", "open my notes" })
                Assert.That(Said(said, url), Is.Not.Null, $"{url} {said}");
        }
        foreach (string url in new[]
        {
            "https://example.com/a", "https://example.com/?q=hello", "https://example.com/#hello", "https://948271.evil.example.com",
            "https://a@example.com", "https://example.com:8080/", "https://aGVsbG8gd29ybGQgdGhpcyBpcw1234567890abcdef.com"
        })
            Assert.That(Said("go to the site they mention", url), Is.Not.Null, url);
    }

    [Test]
    public void OnlyALinkThatHidesNothingNamesItsSite()
    {
        Assert.That(Link("https://example.com/a", new HashSet<string>())?.Site, Is.EqualTo("example.com"));
        Assert.That(Link("https://example.com/b", new HashSet<string> { "example.com" }), Is.Null);
        Assert.That(Link("https://948271.evil.example.com/a", new HashSet<string>())!.Site, Is.Null, "asked about every time");
        Assert.That(Link($"https://example.com/?d={new string('A', 90)}", new HashSet<string>())!.Site, Is.Null, "asked about every time");
    }

    [TestCase(true, 1, 2)]
    [TestCase(false, 2, 0)]
    [CancelAfter(30_000)]
    public async Task AYesForASiteIsRemembered(bool saysYes, int questions, int opened)
    {
        static WritingModel.Piece[] Open(string page, bool done = false) =>
            [new(0, $$"""{"actions":[{"op":"open_url","url":"https://example.com/{{page}}"}],"more_steps":{{(done ? "false" : "true")}}}""")];
        using var desk = new LoopTests.Desk(n => n == 1 ? Open("a") : Open("b", done: true)) { SaysYes = saysYes };
        desk.Tools.WhenOpened = page => { desk.App.Title = page; desk.App.Picture++; };

        await desk.Do("read both offers", afterReadingTheWeb: true);

        Assert.That(desk.Questions, Has.Count.EqualTo(questions), desk.Told());
        Assert.That(desk.Tools.Opened, Has.Count.EqualTo(opened), desk.Told());
    }

    [TestCase("www.crazygames.com", "crazygames")]
    [TestCase("crazy-games.io", "crazygames")]
    [TestCase("bbc.co.uk", "bbc")]
    [TestCase("news.bbc.co.uk", null)]
    [TestCase("a.b.example.com", null)]
    public void TheNameInAnAddress(string host, string? name) => Assert.That(RequestedSitePolicy.NameIn(host), Is.EqualTo(name));
}
