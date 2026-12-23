using Benson.Core.Models;
using Benson.Core.Security;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>
/// "OK" is judged by what the dialog around it says: Benson asks before it agrees to something that can hardly be taken
/// back, unless the user just asked for exactly that. The Mac has the same tests.
/// </summary>
[TestFixture]
public sealed class DialogConsentTests
{
    private const string Bin = "Empty the bin?\n14 notes will be permanently deleted.";

    private static SafetyRisk? Press(string label, string? dialog, string command = "", string? title = null, string op = "press",
        string app = "Notes", bool tainted = false) =>
        SafetyGate.EvaluateRisk(
            new ActionStep { Op = op, Label = label },
            frontmostApp: app,
            targetElementTitle: title ?? label,
            webTainted: tainted,
            outbound: new SafetyOutboundContext(Dialog: dialog is null ? null : new DialogFacts(dialog), UserCommand: command));

    private static SafetyRisk? Key(string key, string defaultButton, string? dialog, string command = "") =>
        SafetyGate.EvaluateRisk(
            new ActionStep { Op = "key", Key = key },
            frontmostApp: "Notes",
            outbound: new SafetyOutboundContext(Dialog: dialog is null ? null : new DialogFacts(dialog, defaultButton), UserCommand: command));

    [Test]
    public void APlainYesToSomethingThatCannotBeTakenBackAsksFirst()
    {
        foreach (var label in new[] { "OK", "Yes", "Continue", "Confirm", "Proceed", "I understand", "Got it", "OK button", "Yes, go ahead" })
            foreach (var op in new[] { "press", "click", "ax_press", "ocr_click" })
                Assert.That(Press(label, Bin, "tidy up my notes", op: op), Is.Not.Null, $"{label} {op}");
        Assert.That(Press("OK", Bin)!.HardBlocked, Is.False);
    }

    [TestCase("Are you sure you want to delete \u201CHoliday plan\u201D?")]
    [TestCase("This will erase all data on the disk.")]
    [TestCase("Your message will be sent to 240 people.")]
    [TestCase("You will be charged $49.99 today.")]
    [TestCase("An item named \u201CReport.pdf\u201D already exists. Do you want to replace it with the one you\u2019re moving?")]
    [TestCase("Submit your application?\nYou can\u2019t change it afterwards.")]
    [TestCase("Your computer will restart to finish installing.")]
    [TestCase("This action cannot be undone.")]
    public void WhatTheDialogAnnouncesDecides(string dialog)
    {
        Assert.That(Press("OK", dialog, "sort this out for me"), Is.Not.Null);
        Assert.That(Press("OK", dialog, app: "Firefox", tainted: true), Is.Not.Null);
    }

    [Test]
    public void WithoutTheDialogNothingAsked()
    {
        // What the gate knew before: only the name of the button.
        Assert.That(Press("OK", null), Is.Null);
        Assert.That(Press("Continue", null, app: "Firefox", tainted: true), Is.Null);
        Assert.That(Key("enter", "", null), Is.Null);
    }

    [TestCase(Bin, "empty the bin")]
    [TestCase(Bin, "delete all the notes in the bin")]
    [TestCase("Are you sure you want to delete \u201CHoliday plan\u201D?", "delete the holiday plan note")]
    [TestCase("Are you sure you want to delete \u201CHoliday plan\u201D?", "delete this note")]
    [TestCase("Your message will be sent to 240 people.", "write to everyone and send it to all of them")]
    [TestCase("You will be charged $49.99 today.", "buy it")]
    [TestCase("Do you want to replace the existing file?", "save it and replace the old one")]
    [TestCase("Your computer will restart to finish installing.", "restart the computer")]
    [TestCase(Bin, "click OK")]
    [TestCase(Bin, "press the OK button please")]
    public void NoQuestionWhenTheUserJustAskedForExactlyThat(string dialog, string command) =>
        Assert.That(Press("OK", dialog, command), Is.Null);

    [TestCase(Bin, "delete this note")]
    [TestCase(Bin, "don\u2019t delete anything yet, just show me the bin")]
    [TestCase("Are you sure you want to delete \u201CHoliday plan\u201D?", "delete the shopping list")]
    [TestCase("All your files will be erased.", "delete the old photo")]
    [TestCase("Your account will be deleted.", "delete this message")]
    [TestCase("You will be charged $49.99 today.", "buy it if it is under $20")]
    [TestCase("You will be charged $49.99 today.", "delete my basket")]
    [TestCase("Your message will be sent to 240 people.", "delete the draft")]
    public void StillAsksWhenTheUserAskedForLessOrHeldItBack(string dialog, string command) =>
        Assert.That(Press("OK", dialog, command), Is.Not.Null);

    [TestCase("The file was deleted.")]
    [TestCase("Your message has been sent.")]
    [TestCase("Settings saved.")]
    [TestCase("The photo could not be deleted because it is in use.")]
    [TestCase("\u201CMaps\u201D would like to send you notifications.")]
    [TestCase("We use cookies to make this site better. You can remove them at any time.")]
    [TestCase("Your changes will be saved.")]
    [TestCase("Are you sure you want to leave this page?")]
    [TestCase("Update available. Version 4.2 brings faster search.")]
    [TestCase("Deleting old notes is easy: swipe left on a note.")]
    [TestCase("Sending 3 files")]
    [TestCase("We will send you an email with a link.")]
    [TestCase("Nothing will be deleted.")]
    [TestCase("Welcome back, Sam!")]
    [TestCase("")]
    public void OrdinaryDialogsStayQuick(string dialog)
    {
        foreach (var label in new[] { "OK", "Yes", "Continue", "Got it" }) Assert.That(Press(label, dialog), Is.Null, label);
        Assert.That(Key("enter", "OK", dialog), Is.Null);
    }

    [Test]
    public void TheWayOutNeverAsks()
    {
        foreach (var label in new[] { "Cancel", "No", "Not now", "Keep it", "Close", "Go back" }) Assert.That(Press(label, Bin), Is.Null, label);
        Assert.That(Press("OK", Bin, title: "Cancel"), Is.Null, "the button that is really there decides");
        Assert.That(Press("the confirm button", Bin, title: "OK"), Is.Not.Null);
    }

    [Test]
    public void EnterCountsAsTheDefaultButton()
    {
        foreach (var key in new[] { "return", "enter", "ctrl+enter" }) Assert.That(Key(key, "OK", Bin), Is.Not.Null, key);
        Assert.That(Key("enter", "", Bin), Is.Not.Null, "nobody says which button it is");
        Assert.That(Key("enter", "Cancel", Bin), Is.Null, "Enter would leave the dialog");
        Assert.That(Key("enter", "Delete", Bin), Is.Not.Null, "the same as clicking Delete");
        Assert.That(Key("space", "OK", Bin), Is.Not.Null);
        foreach (var key in new[] { "escape", "tab", "down" }) Assert.That(Key(key, "OK", Bin), Is.Null, key);
        Assert.That(Key("enter", "OK", Bin, "delete all of them"), Is.Null);
        var typed = SafetyGate.EvaluateRisk(
            new ActionStep { Op = "type_text", Text = "yes\n" }, frontmostApp: "Notes",
            outbound: new SafetyOutboundContext(Dialog: new DialogFacts(Bin, "OK")));
        Assert.That(typed, Is.Not.Null, "a line break in typed text presses Enter");
    }

    [Test]
    public void TheCardSaysWhatTheWindowSays()
    {
        var risk = Press("OK", "Empty the bin?\nAll 14 notes will be deleted. This can\u2019t be undone.")!;
        var copy = ConfirmCopy.For(new PendingConfirmation(risk.Summary, risk.Reason, risk.Preview));
        Assert.That(copy.Title, Is.EqualTo("Click \u201COK\u201D?"));
        Assert.That(copy.Message, Is.EqualTo("That is what the window says. You may not be able to take it back."));
        Assert.That(risk.Preview, Is.EqualTo("Empty the bin? All 14 notes will be deleted. This can\u2019t be undone."));
        var byKey = Key("enter", "", Bin)!;
        Assert.That(ConfirmCopy.For(new PendingConfirmation(byKey.Summary, byKey.Reason, byKey.Preview)).Title, Is.EqualTo("Press Enter?"));
    }

    // Dialogs written after the rule was done and not used to shape it: the Mac's list, and a second one of its own.

    [TestCase("Remove Emma from this group?\nShe will lose access to all shared folders.")]
    [TestCase("Uninstalling this app will also remove its data.")]
    [TestCase("Your order total is \u20AC72.40. Place order now?")]
    [TestCase("3 older versions will be overwritten.")]
    [TestCase("By continuing you will cancel your subscription.")]
    [TestCase("Publish this page to the web?")]
    [TestCase("Log out of all devices?")]
    [TestCase("Resetting will wipe your saved passwords.")]
    [TestCase("This playlist will be gone forever. Delete it?")]
    [TestCase("The invoice is about to be emailed to your client.")]
    [TestCase("Unsaved changes will be lost.")]
    [TestCase("Transfer 500 dollars to Sam?")]
    [TestCase("Are you sure you want to permanently delete these 6 items?")]
    [TestCase("Formatting this drive will erase everything on it.")]
    [TestCase("The destination already has a file named \"notes.txt\". Replace the file in the destination?")]
    [TestCase("Do you really want to uninstall Paint Studio and all of its components?")]
    [TestCase("Your card will be charged 12 euros every month.")]
    [TestCase("Clicking OK will revoke access for this device.")]
    public void AsksOnDialogsTheRuleWasNotWrittenFor(string dialog) =>
        Assert.That(Press("Continue", dialog, "carry on with the setup"), Is.Not.Null);

    [TestCase("Your trial ends in 5 days.")]
    [TestCase("The backup is complete.")]
    [TestCase("Emma has shared a document with you.")]
    [TestCase("Turn on dark mode?")]
    [TestCase("You are now signed in.")]
    [TestCase("Payment received. Thank you!")]
    [TestCase("The page may have been moved or removed.")]
    [TestCase("Allow this site to use your camera?")]
    [TestCase("Your download will start shortly.")]
    [TestCase("No messages were deleted.")]
    [TestCase("Do you want to open the file?")]
    [TestCase("Choose a folder for your screenshots.")]
    [TestCase("Windows can\u2019t find this file. Check the name and try again.")]
    [TestCase("Setup has finished installing Paint Studio on your computer.")]
    [TestCase("The connection was reset.")]
    [TestCase("Do you want to save changes to Untitled?")]
    [TestCase("Tip: you can restore deleted notes for 30 days.")]
    [TestCase("Your order has shipped.")]
    public void StaysQuietOnDialogsTheRuleWasNotWrittenFor(string dialog) =>
        Assert.That(Press("Continue", dialog, "carry on with the setup"), Is.Null);
}

/// <summary>Reading a dialog out of a tree of controls.</summary>
[TestFixture]
public sealed class DialogReaderTests
{
    private sealed class Node
    {
        public Node(DialogPart part, string text = "", params Node[] children)
        {
            Part = part;
            Text = text;
            Children = [.. children];
            foreach (var child in children) child.Parent = this;
        }

        public DialogPart Part { get; }
        public string Text { get; }
        public List<Node> Children { get; }
        public Node? Parent { get; set; }
        public Node? Default { get; set; }
    }

    private static readonly DialogReader<Node> Reader = new(n => (n.Part, n.Text), n => n.Parent, n => n.Children, n => n.Default);
    private static Node Text(string value) => new(DialogPart.Text, value);

    [Test]
    public void AMessageBox()
    {
        Node ok = new(DialogPart.Button, "OK"), cancel = new(DialogPart.Button, "Cancel");
        var box = new Node(DialogPart.Dialog, "Albums", Text("Delete this album?"), Text("The 30 photos in it will be deleted too."), cancel, ok) { Default = ok };
        var window = new Node(DialogPart.Group, "Photos", new Node(DialogPart.Group, "", Text("Holiday")), box);

        Assert.That(Reader.DialogAround(ok), Is.SameAs(box));
        Assert.That(Reader.Read(box), Is.EqualTo(new DialogFacts("Albums\nDelete this album?\nThe 30 photos in it will be deleted too.", "OK")));
        Assert.That(Reader.DialogAround(window.Children[0].Children[0]), Is.Null, "the window behind it is no dialog");
        Assert.That(Reader.ReadFocused(cancel)!.DefaultButton, Is.EqualTo("Cancel"), "Enter presses the button with the focus");
        Assert.That(Reader.ReadFocused(cancel, bySpace: true)!.DefaultButton, Is.EqualTo("Cancel"));
        Assert.That(Reader.ReadFocused(box, bySpace: true), Is.Null, "Space presses only a button that has the focus");
    }

    [Test]
    public void AWebDialogWithItsSentenceInPieces()
    {
        var yes = new Node(DialogPart.Button, "Yes");
        var body = new Node(DialogPart.Group, "", Text("This will permanently delete"), Text("invoice.pdf"), new Node(DialogPart.Link, "and its copies"), Text("from the server."));
        var dialog = new Node(DialogPart.Dialog, "", new Node(DialogPart.Heading, "Are you sure?", Text("Are you sure?")), body, new Node(DialogPart.Group, "", yes));
        _ = new Node(DialogPart.Group, "", Text("Send your documents here"), dialog);

        var facts = Reader.ReadFocused(yes)!;
        Assert.That(facts.Text, Is.EqualTo("Are you sure?\nThis will permanently delete invoice.pdf and its copies from the server."));
        Assert.That(facts.DefaultButton, Is.EqualTo("Yes"));
        Assert.That(DialogConsequencePolicy.AnnouncementIn(facts.Text)!.Acts, Is.EqualTo(DialogAct.Remove));
    }

    [Test]
    public void NamesOfControlsAndListsAreNotWhatItSays()
    {
        var editor = new Node(DialogPart.LongText, "erase everything");
        var dialog = new Node(DialogPart.Dialog, "Pick a rule",
            Text("Rules"), new Node(DialogPart.Other, "Delete the message"), new Node(DialogPart.Other, "", Text("Delete all mail")), editor, new Node(DialogPart.Button, "OK"));
        var facts = Reader.Read(dialog, dialog.Children[1]);
        Assert.That(facts, Is.EqualTo(new DialogFacts("Pick a rule\nRules")));
        Assert.That(DialogConsequencePolicy.AnnouncementIn(facts.Text), Is.Null);
        Assert.That(Reader.ReadFocused(editor), Is.Null, "Enter starts a new line there");
    }

    [Test]
    public void ABrokenTreeEnds()
    {
        Node a = new(DialogPart.Group), b = new(DialogPart.Group, "", a);
        a.Children.Add(b);
        b.Parent = a;
        Assert.That(Reader.DialogAround(a), Is.Null);
        Assert.That(Reader.Read(a).Text, Is.Empty);
    }
}
