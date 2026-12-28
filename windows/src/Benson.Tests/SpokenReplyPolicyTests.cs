using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>A reply that is said is shown only when there is something to read, or when nobody would hear it.</summary>
[TestFixture]
public sealed class SpokenReplyPolicyTests
{
    [TestCase("Your latest post has 312 views.")]
    [TestCase("I couldn't find that file. Want me to look in Downloads?")]
    [TestCase("It's 8:30.\nYour next meeting is at 10.")]
    [TestCase("First I opened Notes - then Mail.")]
    [TestCase("Sure! 2. That was easy.")]
    public void HearingItIsEnough(string reply) => Assert.That(SpokenReplyPolicy.HasSomethingToRead(reply), Is.False);

    [TestCase("It is at https://example.com/report.")]
    [TestCase("Run `npm test` first.")]
    [TestCase("You need:\n- milk\n- eggs")]
    [TestCase("Do this:\n1. Open Mail\n2) Press Send")]
    [TestCase("| Plan | Price |\n| Free | 0 |")]
    public void ThereIsSomethingToRead(string reply) => Assert.That(SpokenReplyPolicy.HasSomethingToRead(reply), Is.True);

    [Test]
    public void MoreThanTheVoiceSaysIsShown() =>
        Assert.That(SpokenReplyPolicy.HasSomethingToRead(string.Concat(Enumerable.Repeat("A long answer. ", 50))), Is.True);

    [TestCase(false, false, false, false)]
    [TestCase(true, false, false, true)]
    [TestCase(false, true, false, true)]
    [TestCase(false, false, true, true)]
    public void AButtonAnErrorOrNoSoundShowsIt(bool button, bool error, bool silent, bool isShown) =>
        Assert.That(SpokenReplyPolicy.NeedsText("Done.", button, error, silent), Is.EqualTo(isShown));

    [Test]
    public void TheCardFollowsTheVoice()
    {
        using var folder = new NameCheckTests.TempFolder();
        var state = folder.NewState(new InMemorySecretStore());
        bool isSilent = false;
        state.IsComputerSilent = () => isSilent;
        state.ShowReply("Platform four.");
        Assert.That(state.ReplyCardText, Is.EqualTo("Platform four."), "without a voice it is shown");

        state.DismissReply();
        state.VoiceReplyChoice = DarianVoiceChoice.Pico;
        state.ShowReply("Platform four.");
        Assert.That((state.ReplyText, state.ReplyCardText), Is.EqualTo(("Platform four.", (string?)null)));
        state.RecallLastReply();
        Assert.That(state.ReplyCardText, Is.EqualTo("Platform four."), "asked for, so shown");

        state.DismissReply();
        isSilent = true;
        state.ShowReply("Platform four.");
        Assert.That(state.ReplyCardText, Is.EqualTo("Platform four."), "nobody would hear it");
        state.DismissReply();
    }

    [Test]
    public void OnceShownAReplyStaysShown()
    {
        using var folder = new NameCheckTests.TempFolder();
        var state = folder.NewState(new InMemorySecretStore());
        state.VoiceReplyChoice = DarianVoiceChoice.Pico;
        state.UpdateStreamingReply("You need");
        Assert.That(state.ReplyCardText, Is.Null);
        state.UpdateStreamingReply("You need `npm");
        Assert.That(state.ReplyCardText, Is.EqualTo("You need `npm"));
        state.UpdateStreamingReply("You need npm.");
        state.ShowReply("You need npm.");
        Assert.That(state.ReplyCardText, Is.EqualTo("You need npm."));
        state.HideReply();
    }

    /// <summary>The first sentence is heard while the rest is still being written.</summary>
    [Test]
    public void WhatIsWrittenIsSaidAlready()
    {
        using var folder = new NameCheckTests.TempFolder();
        var state = folder.NewState(new InMemorySecretStore());
        var heard = new List<string>();
        state.ReplySpeakRequested += (text, isFinal) => heard.Add(isFinal ? text + " (final)" : text);
        state.ReplyGoesSilent += () => heard.Add("(silent)");
        state.VoiceReplyDisabled += () => heard.Add("(stopped)");

        state.VoiceReplyChoice = DarianVoiceChoice.Heart;
        state.UpdateStreamingReply("Platform four. It");
        state.UpdateStreamingReply("Platform four. It leaves at ten.");
        state.ShowReply("Platform four. It leaves at ten.");
        Assert.That(heard, Is.EqualTo(new[] { "Platform four. It", "Platform four. It leaves at ten.", "Platform four. It leaves at ten. (final)" }));

        heard.Clear();
        state.HideReply();
        Assert.That(heard, Is.Empty, "a final reply is said to the end");
        state.UpdateStreamingReply("I will look at");
        state.HideReply();
        Assert.That(heard, Is.EqualTo(new[] { "I will look at", "(stopped)" }), "steps followed, so it was not a reply after all");

        heard.Clear();
        state.UpdateStreamingReply("Done with");
        state.ShowReply("Done with it.", speak: false);
        Assert.That(heard, Is.EqualTo(new[] { "Done with", "(silent)" }));

        heard.Clear();
        state.DismissReply();
        state.VoiceReplyChoice = DarianVoiceChoice.Off;
        heard.Clear();
        state.UpdateStreamingReply("The next train");
        state.ShowReply("The next train leaves at ten.");
        Assert.That(heard, Is.EqualTo(new[] { "(silent)" }));
        state.DismissReply();
    }
}
