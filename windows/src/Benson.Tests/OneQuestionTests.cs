using Benson.Core.Models;
using Benson.Core.Security;
using NUnit.Framework;
using static Benson.Tests.ScriptedApp;
using Piece = Benson.Tests.WritingModel.Piece;

namespace Benson.Tests;

/// <summary>A yes to "Empty Recycle Bin" also covers the app's own "Are you sure?" about it, and nothing beyond it.</summary>
[TestFixture]
public sealed class OneQuestionTests
{
    private const string Trash = "Are you sure you want to permanently erase the items in the Trash?\nYou can\u2019t undo this action.";
    private const string Note = "Delete this note?\nThis can\u2019t be undone.";

    private static bool Answers(string choice, string button, string dialog, string app = "a", string inApp = "a", int steps = 1, int ago = 3) =>
        new AllowedChoice(choice, app, steps).Answers(button, inApp, dialog, TimeSpan.FromSeconds(ago));

    [TestCase("Empty Trash", "Empty Trash", Trash)]
    [TestCase("Empty Trash\u2026", "OK", Trash)]
    [TestCase("Empty Recycle Bin", "Yes", "Are you sure you want to permanently delete these 3 items?")]
    [TestCase("Delete note", "Delete note", Note)]
    [TestCase("Restart", "Restart", "Are you sure you want to restart your computer now?")]
    public void TheAppsOwnQuestionIsNotASecondOne(string choice, string button, string dialog) => Assert.That(Answers(choice, button, dialog), Is.True);

    [Test]
    public void OnlyRightAfterwardsAndInTheSameApp()
    {
        Assert.That(Answers("Empty Trash", "Empty Trash", Trash, steps: 2), Is.False);
        Assert.That(Answers("Empty Trash", "Empty Trash", Trash, ago: 40), Is.False);
        Assert.That(Answers("Empty Trash", "Empty Trash", Trash, inApp: "b"), Is.False);
    }

    [TestCase("Delete", "Delete", "Delete \u201cHoliday plan\u201d?\nThis can\u2019t be undone.")]
    [TestCase("Delete", "Delete", "Delete 3 photos?\nThey will be removed from all your devices.")]
    [TestCase("Delete", "Delete", "All your files will be erased.")]
    [TestCase("Delete note", "OK", "Your account will be deleted.")]
    [TestCase("Subscribe", "Subscribe", "You will be charged $49.99 today.")]
    [TestCase("Delete", "OK", "You will be charged $49.99 today.")]
    [TestCase("Send", "Send", "Your message will be sent to 240 people.")]
    [TestCase("Empty Trash", "Erase All Content and Settings", Trash)]
    [TestCase("Empty Trash", "Empty Trash", "Welcome back, Sam!")]
    [TestCase("", "OK", Trash)]
    public void WhatTheUserHasNotHeardAboutIsAsked(string choice, string button, string dialog) => Assert.That(Answers(choice, button, dialog), Is.False);

    // ---------------- one deletion in several steps ----------------

    private static readonly RectD Menu = new(400, 300, 160, 24), Bin = new(380, 780, 30, 30);
    private const string Said = "can you delete that video for everyone and then send the text without it";

    private static bool GoesOn(string button, RectD? at, string? dialog = null, string said = Said, string choice = "Delete", string app = "w",
        int steps = 1, bool twin = false, int covered = 0, int ago = 3) =>
        new AllowedChoice(choice, "w", steps, Menu, twin, covered).GoesOnWith(button, app, at, said, dialog, TimeSpan.FromSeconds(ago));

    [Test]
    public void OneYesCoversADeletionInSeveralSteps()
    {
        Assert.That(GoesOn("\u200EDelete", Bin), Is.True);
        Assert.That(GoesOn("Delete for everyone", Bin, covered: 1), Is.True);
        Assert.That(GoesOn("Delete for everyone", Bin, "Delete message?", covered: 1), Is.True);
    }

    [Test]
    public void AnotherDeletionIsAskedAbout()
    {
        Assert.That(GoesOn("Delete", Menu), Is.False, "the same button, for the next thing");
        Assert.That(GoesOn("Delete", Bin, twin: true), Is.False, "one for each row");
        Assert.That(GoesOn("Delete", Bin, steps: 2), Is.False, "something else was done in between");
        Assert.That(GoesOn("Delete", Bin, covered: 2), Is.False);
        Assert.That(GoesOn("Delete", Bin, app: "other"), Is.False);
        Assert.That(GoesOn("Delete", Bin, ago: 40), Is.False);
        Assert.That(GoesOn("Delete", null), Is.False, "nobody knows where it is");
    }

    [Test]
    public void WhatADeletionAddsIsAskedAbout()
    {
        Assert.That(GoesOn("Delete for everyone", Bin, said: "delete that video"), Is.False);
        Assert.That(GoesOn("Delete all chats", Bin), Is.False);
        foreach (string dialog in new[] { "Delete 3 messages?", "Delete \u201cHoliday plan\u201d?", "Delete and pay $5?", "All your files will be erased." })
            Assert.That(GoesOn("Delete", Bin, dialog), Is.False, dialog);
        Assert.That(GoesOn("Delete for everyone", Bin, "Delete 3 messages?"), Is.False);
        Assert.That(GoesOn("Approve", Bin, said: "approve it", choice: "Approve"), Is.False, "only for deleting");
    }

    [Test]
    public void AButtonForEachRowIsSeen()
    {
        Assert.That(AllowedChoice.IsTwinIn([("Delete", Menu), ("Reply", Bin)], "Delete", Menu), Is.False);
        Assert.That(AllowedChoice.IsTwinIn([("Delete", Menu), ("delete", Bin)], "Delete", Menu), Is.True);
    }

    [Test]
    public void TheQuestionKnowsWhatItAllows()
    {
        var menu = SafetyGate.EvaluateRisk(new ActionStep { Op = "ax_menu", Target = "File > Empty Trash\u2026" }, "Files");
        Assert.That(menu?.Control, Is.EqualTo("Empty Trash\u2026"));
        var button = SafetyGate.EvaluateRisk(new ActionStep { Op = "press", Target = "Delete note" }, "Notes");
        Assert.That(button?.Control, Is.EqualTo("Delete note"));
        var command = SafetyGate.EvaluateRisk(new ActionStep { Op = "shell", Command = "apt upgrade" });
        Assert.That(command, Is.Not.Null);
        Assert.That(command!.Control, Is.Null);
    }

    // ---------------- the whole way ----------------

    private static Piece[] Press(string name) => [new(0, $$"""{"actions":[{"op":"press","target":"{{name}}"}],"more_steps":true}""")];
    private static readonly Piece[] Finished = [new(0, """{"say":"Done.","actions":[],"more_steps":false}""")];

    /// <param name="between">Pressed in the dialog before its last button.</param>
    [TestCase("Delete note", Note, null, 1)]
    [TestCase("OK", Note, null, 1)]
    [TestCase("Delete note", Note, "Details", 2)]
    [TestCase("Delete note", "Delete \u201cHoliday plan\u201d?\nThis can\u2019t be undone.", null, 2)]
    [CancelAfter(30_000)]
    public async Task AYesCoversTheAppsOwnQuestion(string button, string dialog, string? between, int questions)
    {
        string[] presses = between is null ? ["Delete note", button] : ["Delete note", between, button];
        using var desk = new LoopTests.Desk(n => n <= presses.Length ? Press(presses[n - 1]) : Finished) { SaysYes = true };
        desk.App.Set(Button("Delete note", 100, 100));
        bool isAsking = false;
        desk.App.DialogUnder = _ => isAsking ? new DialogFacts(dialog, button) : null;
        desk.App.WhenPressed = _ =>
        {
            isAsking = desk.App.Pressed.Count < presses.Length;
            if (isAsking) desk.App.Set(Button("Details", 300, 300), Button(button, 400, 300));
            else desk.App.Set(Text("No notes", 100, 100));
        };

        await desk.Do("tidy up in here");

        Assert.That(desk.App.Pressed, Is.EqualTo(presses), desk.Told());
        Assert.That(desk.Questions, Has.Count.EqualTo(questions), desk.Told());
    }

    /// <summary>"Delete" in a menu, the bin it brings, and "Delete for everyone": one thing to the user.</summary>
    [TestCase("delete that video for everyone", 1)]
    [TestCase("delete that video", 2, Description = "for everyone is more than they asked for")]
    [CancelAfter(30_000)]
    public async Task AYesCoversTheWholeDeletion(string said, int questions)
    {
        string[] presses = ["Delete", "Delete", "Delete for everyone"];
        using var desk = new LoopTests.Desk(n => n <= presses.Length ? Press(presses[n - 1]) : Finished) { SaysYes = true };
        desk.App.Set(Button("Delete", 100, 100));
        desk.App.WhenPressed = _ =>
        {
            if (desk.App.Pressed.Count == 1) desk.App.Set(Button("Delete", 500, 600));
            else if (desk.App.Pressed.Count == 2) desk.App.Set(Button("Delete for everyone", 300, 300), Button("Cancel", 300, 400));
            else desk.App.Set(Text("No video", 100, 100));
        };
        await desk.Do(said);
        Assert.That(desk.App.Pressed, Is.EqualTo(presses), desk.Told());
        Assert.That(desk.Questions, Has.Count.EqualTo(questions), desk.Told());
    }
}
