using System.Text.Json;
using Benson.Core.Accessibility;
using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Networking;
using NUnit.Framework;
using static Benson.Tests.WindowSwitchTests;

namespace Benson.Tests;

/// <summary>Misheard names: compared by sound with things that exist, on screen first.</summary>
[TestFixture]
public sealed class NameMatcherTests
{
    private static NamedThing App(string name, double habit = 0) => new(name, NamePlace.Mine, new(NamedTargetKind.App, name), habit);
    private static NamedThing Site(string name, double habit = 0) => new(name, habit > 0 ? NamePlace.Mine : NamePlace.KnownSite, new(NamedTargetKind.Site, name), habit);
    private static AXNodeSnapshot Element(int id, string role, string title) => new(id, role, title, null, 0, id * 20, 100, 20);
    private static string? Winner(NameVerdict verdict) => verdict.One?.Shown;

    // ---------------- choosing ----------------

    [Test]
    public void AnExactNameWins()
    {
        Assert.That(Winner(NameMatcher.Match("eggs", [Site("X", habit: 1), App("Eggs")])), Is.EqualTo("Eggs"), "A real app called Eggs");
        Assert.That(Winner(NameMatcher.Match("eggs", [Site("X", habit: 1), Site("Etsy")])), Is.EqualTo("X"));
    }

    [Test]
    public void HabitsBreakATieAndNothingMore()
    {
        Assert.That(Winner(NameMatcher.Match("critter", [App("Krita"), App("Kreeta")])), Is.Null);
        Assert.That(Winner(NameMatcher.Match("figma", [App("Figma"), App("Sigma", habit: 1)])), Is.EqualTo("Figma"), "a much closer name beats a habit");
    }

    [Test]
    public void WhatIsOnScreenComesFirst()
    {
        var link = new NamedThing("kenveroworks", NamePlace.OnScreen, new(NamedTargetKind.Element, string.Empty, 7), 0, "github.com/kenveroworks");
        Assert.That(NameMatcher.Match("Canvero Works", [link, App("Convert"), Site("Canva")]).One, Is.EqualTo(link));
    }

    [Test]
    public void TwoAlikeOnScreenAreNotGuessedBetween()
    {
        var verdict = NameMatcher.Match("Peter Botha", NameCatalog.OnScreen([Element(1, "link", "Pieter Botha"), Element(2, "link", "Peter Bothma")]));
        Assert.That(verdict.One, Is.Null);
        Assert.That(verdict.Closest.Select(t => t.Shown), Is.EqualTo(new[] { "Pieter Botha", "Peter Bothma" }));
    }

    [Test]
    public void AnExactNameOnScreenBeatsALookAlike()
    {
        var things = NameCatalog.OnScreen([Element(1, "link", "Jordan Weiss"), Element(2, "link", "Jürgen Weiss")]);
        Assert.That(Winner(NameMatcher.Match("Jurgen Weiss", things)), Is.EqualTo("Jürgen Weiss"));
    }

    [Test]
    public void AnAppDoesNotWinBecauseTwoLinksAreClose()
    {
        var verdict = NameMatcher.Match("Hocker", [.. NameCatalog.OnScreen([Element(1, "link", "Hoka"), Element(2, "link", "Hockey")]), App("Docker")]);
        Assert.That(verdict.One, Is.Null, "Docker sounds no closer");
        Assert.That(verdict.Closest[0].Shown, Is.EqualTo("Hoka"));
    }

    [TestCase("Open critter.", "critter")]
    [TestCase("go to Canvero Works please", "Canvero Works")]
    [TestCase("open Notes and write a list", null)]
    [TestCase("click critter", null)]
    [TestCase("search for eggs", null)]
    [TestCase("open the file about sharks in the sea", null)]
    public void OnlyAPlainOpenCommandIsAName(string said, string? name) => Assert.That(OpenPhrases.Name(said), Is.EqualTo(name));

    [Test]
    public void AnOrdinaryWordAfterTheStaysOne()
    {
        NamedThing[] things = [App("Contacts"), App("Menu Bar X"), App("Finder")];
        Assert.That(NameMatcher.Match("comments", things, withArticle: true), Is.EqualTo(NameVerdict.None));
        Assert.That(Winner(NameMatcher.Match("Contacts", things, withArticle: true)), Is.EqualTo("Contacts"));
    }

    // ---------------- the names in a label ----------------

    [Test]
    public void NamesInsideAddressesAndHandles()
    {
        Assert.That(NameMatcher.NamesIn("github.com/kenveroworks"), Does.Contain("kenveroworks"));
        Assert.That(NameMatcher.NamesIn("@tanyabuilds"), Does.Contain("tanyabuilds"));
        Assert.That(NameMatcher.NamesIn("https://www.qorvane.io/about?ref=1"), Does.Contain("qorvane").And.Not.Contain("www"));
        Assert.That(NameMatcher.NamesIn("Sponsored by Marlow Finch and friends, 3 repositories"), Does.Contain("Marlow Finch"));
        Assert.That(NameMatcher.NamesIn("  "), Is.Empty);
        Assert.That(NameMatcher.IsAddress("etc."), Is.False);
        Assert.That(NameMatcher.IsAddress("3.5"), Is.False);
    }

    [Test]
    public void ATextFieldIsNotSomewhereToGo() =>
        Assert.That(Winner(NameMatcher.Match("Corvain", NameCatalog.OnScreen([Element(1, "link", "Read more"), Element(2, "edit", "qorvane"), Element(3, "link", "Careers")]))), Is.Null);

    // ---------------- what exists ----------------

    [Test]
    public void KnownSitesLeadSomewhereSafe()
    {
        var sites = NameCatalog.Sites(new Dictionary<string, double> { ["x.com"] = 4, ["example.dev"] = 2 });
        Assert.That(sites.Select(s => s.Target.Value).Where(u => !WebSearchEngine.IsSafePublicHttpUrl(new Uri(u))), Is.Empty);
        Assert.That(sites.First(s => s.Name == "X"), Is.EqualTo(new NamedThing("X", NamePlace.Mine, new(NamedTargetKind.Site, "https://x.com"), 1)));
        Assert.That(sites.First(s => s.Name == "example").Target.Value, Is.EqualTo("https://example.dev"));
        Assert.That(sites.First(s => s.Name == "Etsy").Place, Is.EqualTo(NamePlace.KnownSite));
        Assert.That(sites.Count(s => NameCatalog.InstantSites.Contains(s.Name)), Is.EqualTo(NameCatalog.InstantSites.Length));
    }

    [Test]
    public void OpenedSitesKeepTheAddressAndACountOnly()
    {
        string file = Path.Combine(Path.GetTempPath(), $"benson-sites-{Guid.NewGuid():N}.json");
        try
        {
            var sites = new OpenedSites(file);
            sites.Record("https://www.example.dev/private/page?q=secret", isHidden: false);
            sites.Record("https://example.dev/other", isHidden: false);
            sites.Record("https://bank.example", isHidden: true);
            sites.Record("http://127.0.0.1:9222", isHidden: false);
            var kept = new OpenedSites(file).All();
            Assert.That(kept.Keys, Is.EqualTo(new[] { "example.dev" }));
            Assert.That(kept["example.dev"], Is.EqualTo(1.99).Within(0.001));
            for (int i = 0; i < 80; i++) sites.Record($"https://site{i}.example", isHidden: false);
            Assert.That(sites.All(), Has.Count.EqualTo(OpenedSites.Most));
        }
        finally { File.Delete(file); }
    }

    [Test]
    public void TheModelIsToldWhatItSoundsLike() =>
        Assert.That(NameCatalog.NotFound("critter", [App("Krita"), Site("Twitter")]), Is.EqualTo("NOTHING IS CALLED \"critter\". It sounds like: \"Krita\" (app), \"Twitter\" (site)."));

    // ---------------- the spoken test, from the text that the voice pack heard ----------------

    private sealed record World(string[] Apps, string[] Sites, string[] Habits);
    private sealed record Case(string Kind, string Name, string Target, string Half, string Heard, string[]? Screen);
    private sealed record Spoken(World World, Case[] Cases);

    [Test]
    public void SpokenNamesOfAppsAndSites()
    {
        var folder = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "scripts", "stt_eval", "names_heard.json"))) folder = folder.Parent;
        if (folder is null) Assert.Ignore("only in the repository");
        var spoken = JsonSerializer.Deserialize<Spoken>(File.ReadAllText(Path.Combine(folder!.FullName, "scripts", "stt_eval", "names_heard.json")), JsonSerializerOptions.Web)!;
        double Habit(string name) => spoken.World.Habits.Contains(name) ? 1 : 0;
        NamedThing[] known = [.. spoken.World.Apps.Select(a => App(a, Habit(a))), .. spoken.World.Sites.Select(s => Site(s, Habit(s)))];
        foreach (string kind in new[] { "app", "site", "ordinary" })
        {
            var cases = spoken.Cases.Where(c => c.Kind == kind).ToList();
            int right = 0;
            var wrong = new List<string>();
            foreach (var c in cases)
            {
                if (OpenPhrases.Name(c.Heard) is not { } heard) continue;
                bool withArticle = new[] { " the ", " my ", " a ", " an " }.Any(a => c.Heard.Contains(a + heard, StringComparison.OrdinalIgnoreCase));
                if (NameMatcher.Match(heard, known, withArticle).One is not { } thing) continue;
                if (thing.Name == c.Target) right++;
                else wrong.Add($"{c.Heard} -> {thing.Shown}");
            }
            Assert.That(wrong, Is.Empty, kind);
            if (kind != "ordinary") Assert.That((double)right / cases.Count, Is.GreaterThanOrEqualTo(0.9), kind);
        }
    }

    // ---------------- where a command says to go ----------------

    [TestCase("Go to my messages.", "messages")]
    [TestCase("open my messages", "messages")]
    [TestCase("take me to the calendar", "calendar")]
    [TestCase("show me my photos", "photos")]
    [TestCase("pull up my notes and read the first one", "notes")]
    [TestCase("Go to messages", "messages")]
    [TestCase("navigate to my contacts, then open the first", "contacts")]
    [TestCase("switch to my mail", "mail")]
    [TestCase("Open Notes", null)]
    [TestCase("open Messages", null)]
    [TestCase("launch Calendar", null)]
    [TestCase("start Music", null)]
    [TestCase("open iMessage", null)]
    [TestCase("go to the Messages app", null)]
    [TestCase("open my Notes app", null)]
    [TestCase("go to YouTube", null)]
    [TestCase("open Spotify", null)]
    [TestCase("switch to Notes", null)]
    [TestCase("close my messages", null)]
    [TestCase("what are my messages", null)]
    [TestCase("go to chess.com", null)]
    [TestCase("read my messages", null)]
    public void GoingToAnEverydayWordMayMeanThePage(string said, string? word) => Assert.That(SpokenPlaces.PartOfPage(said), Is.EqualTo(word));

    [TestCase("close X and go back to my claw chapter", "claw chapter")]
    [TestCase("Pause that. Then switch back to the lynn ear window, please", "lynn ear window")]
    [TestCase("open the bud jet sheet and scroll down", "bud jet sheet")]
    [TestCase("go to YouTube and play some jazz", null)]
    [TestCase("go back to my Claude chat", null)]
    [TestCase("close that and open the GitHub tab", null)]
    [TestCase("go to chess.com and start a game", null)]
    [TestCase("summarise this page", null)]
    [TestCase("scroll down and click the second one", null)]
    [TestCase("write back to Anna and say yes", null)]
    [TestCase("start a timer and open Notepad", null)]
    public void OnlyNamesThatAreNothingAreLookedUp(string said, string? name) =>
        Assert.That(SpokenPlaces.UnsettledNames(said), Is.EqualTo(name is null ? Array.Empty<string>() : [name]));

    private static readonly List<NamedThing> Open = NameCatalog.Windows(
    [
        Window(1, "Ghostty", "zsh"), Window(2, "Obsidian", "Thesis outline - Vault"), Window(3, "Blender", ""), Window(4, "Claude", "Claude"), Window(5, "Asana", "Asana - Home")
    ]);

    [TestCase("claw chapter", "Claude")]
    [TestCase("clod chat", "Claude")]
    [TestCase("a sauna page", "Asana")]
    [TestCase("goes tea window", "Ghostty")]
    [TestCase("of city in window", "Obsidian")]
    [TestCase("obsidian", "Obsidian")]
    [TestCase("lender window", "Blender")]
    [TestCase("thesis out line", "Thesis outline")]
    public void MisheardNamesFindWhatIsOpen(string heard, string meant) => Assert.That(SpokenPlaces.Closest(heard, Open).FirstOrDefault()?.Shown, Does.Contain(meant));

    [TestCase("photosynthesis")]
    [TestCase("second paragraph")]
    [TestCase("previous question")]
    [TestCase("top comment")]
    [TestCase("wifi password")]
    public void NothingIsSaidWhenNothingSoundsAlike(string heard) => Assert.That(SpokenPlaces.Closest(heard, Open), Is.Empty);

    /// <summary>A browser window's title can be a page of a hidden site.</summary>
    [Test]
    public void ABrowserWindowIsNeverNamedByItsPage()
    {
        var windows = NameCatalog.Windows([Window(1, "Google Chrome", "First National Bank - Accounts")]);
        Assert.That(windows.Select(w => w.Shown), Is.EqualTo(new[] { "Google Chrome" }));
        Assert.That(SpokenPlaces.Closest("first national bank", windows), Is.Empty);
    }

    [Test]
    public void TheNoteLeavesTheChoiceToTheModel()
    {
        string note = SpokenPlaces.MisheardNote("claw chapter", SpokenPlaces.Closest("claw chapter", Open).Take(1));
        Assert.That(note, Does.Contain("Claude\" (open window)").And.Contain("If nothing you see is called"));
    }
}
