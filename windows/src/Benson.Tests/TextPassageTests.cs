using System.Diagnostics;
using Benson.Core.Abstractions;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Security;
using NUnit.Framework;
using static Benson.Core.Brain.TextPassage;
using static Benson.Tests.ScriptedApp;

namespace Benson.Tests;

/// <summary>
/// Copying a passage by its first and last words. The first page has the shape a real browser reported for a made-up
/// post: a name in a box of its own in the middle of a sentence, an emoji drawn as a picture, and an end that is off screen.
/// </summary>
[TestFixture]
public sealed class TextPassageTests
{
    private static Node Text(string text) => new(Part.Text, text);
    private static Node Link(string text) => new(Part.Link) { Children = [Text(text)] };
    private static Node Group(params Node[] children) => new(Part.Group) { Children = children };

    private const string Ending = "\n\n- one litre\n- two handles\n\n";
    private const string Post = "⚡Shipping a new kettle today:\n\nIt boils in #nineseconds, which my old one never did. Thanks to @oddkettles for the parts!" + Ending + "And that is the whole story.";

    private static readonly Node Page = Group(
        Group(Link("Home"), Link("Explore")),
        Group(
            Link("Marta Lind"),
            Group(
                new Node(Part.Image, "⚡"), Text("Shipping a new kettle today:\n\nIt boils in "), Link("#nineseconds"),
                Text(", which my old one never did. Thanks to "), Group(Link("@oddkettles")), Text(" for the parts!" + Ending),
                Text("And that is the whole story.")),
            new Node(Part.Button, "12 replies"), new Node(Part.Button, "40 reposts")),
        Group(Group(Text("A different post, with a new kettle in it too."))),
        Group(
            Group(Text("An article")),
            Group(Text("First paragraph with "), Text("bold words"), Text(" in it.")),
            new Node(Part.Button, "Copy link"),
            Group(Text("Second paragraph,"), Text("with a break.")),
            Group(Group(Text("• "), Text("apple")), Group(Text("• "), Text("pear")))),
        Group(
            new Node(Part.Row) { Children = [Group(Text("Kettle")), Group(Text("9 s"))] },
            new Node(Part.Row) { Children = [Group(Text("Pan")), Group(Text("70 s"))] })) with
    {
        Whole = "HomeExploreMarta Lind\uFFFCShipping a new kettle today:\n\nIt boils in #nineseconds, which my old one never did. Thanks to @oddkettles for the parts!"
            + Ending + "And that is the whole story.12 replies40 repostsA different post, with a new kettle in it too.An articleFirst paragraph with bold words in it.Copy link"
            + "Second paragraph,\nwith a break.• apple• pearKettle9 sPan70 s"
    };

    private static Found Copy(string first, string? last = null, Node? from = null) => Find(first, last, PiecesOf(from ?? Page));
    private static string? Passage(string first, string? last = null) => (Copy(first, last) as Found.Passage)?.Text;

    [Test]
    public void AWholePostIsCopiedFromItsFirstWords()
    {
        const string after = "12 replies\n40 reposts\nA different post, with a new kettle in it too.\nAn article\nFirst paragraph with bold words in it.\nCopy link\nSecond paragraph,\nwith a break.\n• apple\n• pear\nKettle\t9 s\nPan\t70 s";
        Assert.That(Copy("Shipping a new kettle"), Is.EqualTo(new Found.Passage(Post, after[..Math.Min(199, after.Length)])));
    }

    [TestCase("⚡️ SHIPPING a new kettle…")]
    [TestCase("“Shipping a new kettle today")]
    [TestCase("shipping a new")]
    public void QuotesDotsCapitalsAndEmojiMayBeWrittenAnotherWay(string first) => Assert.That(Passage(first), Is.EqualTo(Post));

    [TestCase("It boils in", "never did", "It boils in #nineseconds, which my old one never did.")]
    [TestCase("Shipping a new", "whole story", Post)]
    // Paragraphs, a break inside one, a list and a table keep their lines, and the button between them is left out.
    [TestCase("First paragraph", "pear", "First paragraph with bold words in it.\nSecond paragraph,\nwith a break.\n• apple\n• pear")]
    [TestCase("Kettle 9 s", "70 s", "Kettle\t9 s\nPan\t70 s")]
    // Of two places it takes the one where the last words follow soonest.
    [TestCase("a new kettle", "in it too", "a new kettle in it too.")]
    public void APassageRunsFromTheFirstToTheLastWords(string first, string last, string expected) => Assert.That(Passage(first, last), Is.EqualTo(expected));

    [Test]
    public void AParagraphEndsWhereItEnds()
    {
        var found = Copy("First paragraph with") as Found.Passage;
        Assert.That(found?.Text, Is.EqualTo("First paragraph with bold words in it."));
        Assert.That(found?.After, Does.StartWith("Copy link\nSecond paragraph"));
    }

    [Test]
    public void WhatIsNotThereIsSaid()
    {
        Assert.That(Copy("Selling an old teapot"), Is.InstanceOf<Found.NoStart>());
        Assert.That(Copy("…"), Is.InstanceOf<Found.NoStart>());
        Assert.That((Copy("Second paragraph", "words that are nowhere") as Found.NoEnd)?.GoesOn, Does.StartWith("Second paragraph,\nwith a break."));
    }

    [Test]
    public void OtherScriptsAndPlainTextWork()
    {
        var note = Group(new Node(Part.Field, "買い物リスト\n牛乳と卵\n\nПривет, мир! Как дела?"));
        Assert.That(Copy("牛乳", "мир", note), Is.EqualTo(new Found.Passage("牛乳と卵\n\nПривет, мир!", "Как дела?")));
        Assert.That(Find("one line", null, PiecesOfText("Title\r\n\r\nOne line\r\nand the next.\r\n\r\nAnother one.")), Is.EqualTo(new Found.Passage("One line\nand the next.", "Another one.")));
        // The same letter can be one character or two.
        Assert.That(Copy("cafe\u0301 au", null, Group(Text("Un caf\u00E9 au lait."))), Is.EqualTo(new Found.Passage("café au lait.", "")));
    }

    [TestCase("⚡. To get missing image descriptions, open the context menu.", "⚡")]
    [TestCase("🧑‍🍳", "🧑‍🍳")]
    [TestCase("A kettle on a stove", "")]
    [TestCase("", "")]
    [TestCase("3 people", "")]
    [TestCase("#1 kettle", "")]
    public void AnEmojiDrawnAsAPictureIsKeptAndAPhotoIsNot(string description, string expected) => Assert.That(EmojiIn(description), Is.EqualTo(expected));

    [Test]
    public void AHugePageIsQuick()
    {
        var page = Group([.. Enumerable.Range(0, 6000).Select(n => Group(Text($"Row {n} tells something about kettles and pans")))]);
        var clock = Stopwatch.StartNew();
        var found = Copy("Row 10 tells", "Row 5990 tells something about kettles and pans", page) as Found.Passage;
        Assert.That(found?.Text.Split('\n'), Has.Length.EqualTo(5981));
        Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)));
    }

    // ---------------- what the model hears ----------------

    [Test]
    public void CopyingSaysWhatWasCopied()
    {
        Assert.That(CopyResult.Words("Lunch on\nFriday?"), Is.EqualTo("copied 16 characters: “Lunch on Friday?”"));
        Assert.That(CopyResult.Words(null), Is.EqualTo("copied something that is not text"));
        string words = CopyResult.Words("It began " + string.Concat(Enumerable.Repeat("and went on ", 40)) + "until the end");
        Assert.That(words, Does.StartWith("copied 502 characters, from “It began").And.EndWith("until the end”"));
    }

    [TestCase(false, true, "ctrl", "c")]
    [TestCase(false, true, "ctrl+x")]
    [TestCase(false, false, "ctrl", "shift", "c")]
    [TestCase(false, false, "alt", "c")]
    // There it ends the program that runs.
    [TestCase(true, false, "ctrl", "c")]
    [TestCase(true, true, "ctrl", "shift", "c")]
    public void KeysThatCopy(bool inTerminal, bool expected, params string[] keys) =>
        Assert.That(CopyResult.IsCopy(new ActionStep { Op = "hotkey", Keys = [.. keys] }, inTerminal), Is.EqualTo(expected));

    // ---------------- questions ----------------

    /// <summary>What the user copied themselves may be anything, and a page may be after it.</summary>
    [Test]
    public void OnlyWhatWasCopiedBeforeTheTaskIsAskedAbout()
    {
        static SafetyRisk? Reading(SafetyOutboundContext context, bool afterTheWeb = true) =>
            SafetyGate.EvaluateRisk(new ActionStep { Op = "clipboard_get" }, webTainted: afterTheWeb, outbound: context);
        var fromBefore = new SafetyOutboundContext(ClipboardIsFromBefore: true);
        Assert.That(Reading(new SafetyOutboundContext()), Is.Null, "copied in this task");
        Assert.That(Reading(fromBefore), Is.Not.Null);
        Assert.That(SafetyGate.ShouldAsk(Reading(fromBefore)!, confirmationsEnabled: false), Is.True);
        Assert.That(Reading(fromBefore, afterTheWeb: false), Is.Null);
        Assert.That(Reading(fromBefore with { SpeaksOfClipboard = true }), Is.Null);
    }

    // ---------------- in a task ----------------

    private const string Finished = """{"actions":[],"more_steps":false}""";
    private static WritingModel.Piece[] Plan(string step) => [new(0, $$"""{"actions":[{{step}}],"more_steps":true}""")];

    private sealed class Window(Node shown) : IWindowTextReader
    {
        public Task<string?> ReadFocusedWindowTextAsync(string? scope, int maxChars, bool privacyShieldEnabled, IReadOnlyCollection<string> excludedApps, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task<IReadOnlyList<TextPassage.Piece>?> ReadPassagesAsync(bool privacyShieldEnabled, IReadOnlyCollection<string> excludedApps, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TextPassage.Piece>?>(PiecesOf(shown));
    }

    private static LoopTests.Desk Desk(params string[] steps)
    {
        var desk = new LoopTests.Desk(n => n <= steps.Length ? Plan(steps[n - 1]) : [new(0, Finished)]);
        desk.App.Set(Button("Save", 100, 100));
        desk.Brain.WindowTextReader = new Window(Page);
        return desk;
    }

    [Test, CancelAfter(30_000)]
    public async Task APostIsCopiedWordForWord()
    {
        using var desk = Desk("""{"op":"copy_text","text":"Shipping a new kettle"}""", """{"op":"clipboard_get"}""");

        await desk.Do("copy the post of Marta Lind");

        Assert.That(desk.Tools.Copied, Is.EqualTo(Post.ReplaceLineEndings()), desk.Told());
        Assert.That(desk.Model.Asked(2), Does.Contain("copied ").And.Contain("Right after it comes “12 replies 40 reposts"));
        Assert.That(desk.Model.Asked(3), Does.Contain("on the clipboard: "));
        Assert.That(desk.Questions, Is.Empty);
    }

    [Test, CancelAfter(30_000)]
    public async Task TheKeysSayWhatTheyCopied()
    {
        const string copy = """{"op":"hotkey","keys":["ctrl","c"]}""";
        using var desk = Desk(copy, copy);
        desk.Tools.Copied = "an old note";
        desk.Input.WhenKeys = _ => { if (desk.Input.Hotkeys.Count == 2) desk.Tools.Copied = "Kettle 9 s"; };

        await desk.Do("copy the first row");

        Assert.That(desk.Model.Asked(2), Does.Contain(CopyResult.Nothing), desk.Told());
        Assert.That(desk.Model.Asked(3), Does.Contain("copied 10 characters: “Kettle 9 s”"));
    }

    [TestCase(false)]
    [TestCase(true)]
    [CancelAfter(30_000)]
    public async Task ReadingWhatWasCopiedBeforeIsAskedAboutAfterTheWeb(bool speaksOfIt)
    {
        using var desk = Desk("""{"op":"read_text"}""", """{"op":"clipboard_get"}""");
        desk.Brain.WindowTextReader = new Read();
        desk.Tools.Copied = "an old note";

        await desk.Do(speaksOfIt ? "read this page, then tell me what I copied" : "read this page, then sum it up");

        Assert.That(desk.Questions, Has.Count.EqualTo(speaksOfIt ? 0 : 1), desk.Told());
        Assert.That(desk.Told().Contains("on the clipboard: an old note"), Is.EqualTo(speaksOfIt));
    }

    private sealed class Read : IWindowTextReader
    {
        public Task<string?> ReadFocusedWindowTextAsync(string? scope, int maxChars, bool privacyShieldEnabled, IReadOnlyCollection<string> excludedApps, CancellationToken ct = default) =>
            Task.FromResult<string?>("A page about kettles, and it goes on for a while.");
    }
}
