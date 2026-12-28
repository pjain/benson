using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>Somebody who can't see the bar hears what Benson does, what it asks and what it answers.</summary>
[TestFixture]
public sealed class ScreenReaderWordsTests
{
    [TestCase(JarvisPhase.Sleeping, JarvisPhase.Listening, "Benson is listening")]
    [TestCase(JarvisPhase.Listening, JarvisPhase.Thinking, "Benson is thinking")]
    [TestCase(JarvisPhase.Thinking, JarvisPhase.Acting, "Benson is working")]
    [TestCase(JarvisPhase.Acting, JarvisPhase.Sleeping, "Benson is done")]
    [TestCase(JarvisPhase.Thinking, JarvisPhase.Error, "Benson hit a problem")]
    // A long task goes back and forth between the two: that must not chatter.
    [TestCase(JarvisPhase.Acting, JarvisPhase.Thinking, null)]
    [TestCase(JarvisPhase.Acting, JarvisPhase.Acting, null)]
    // The card says itself what it asks, and going idle from listening is silent.
    [TestCase(JarvisPhase.Acting, JarvisPhase.Confirming, null)]
    [TestCase(JarvisPhase.Listening, JarvisPhase.Sleeping, null)]
    public void WhatBensonDoesIsSaidOnce(JarvisPhase from, JarvisPhase to, string? words) =>
        Assert.That(ScreenReaderWords.For(from, to), Is.EqualTo(words));

    [Test]
    public void QuestionsProblemsAndRepliesAreSaid()
    {
        using var folder = new NameCheckTests.TempFolder();
        var state = folder.NewState(new InMemorySecretStore());
        state.VoiceReplyChoice = DarianVoiceChoice.Off;
        var said = new List<(string Words, bool IsUrgent)>();
        state.Announce = (words, isUrgent) => said.Add((words, isUrgent));

        state.Phase = JarvisPhase.Thinking;
        state.Phase = JarvisPhase.Error;
        Assert.That(said, Is.EqualTo(new[] { ("Benson is thinking", false), ("Benson hit a problem", true) }));

        said.Clear();
        var question = new PendingConfirmation("Click \u201CEmpty Trash\u201D", "Deletes things for good.", "Empty Trash");
        state.PendingConfirmation = question;
        state.PendingConfirmation = null;
        Assert.That(said, Is.EqualTo(new[] { ($"Benson needs confirmation: {ConfirmCopy.For(question).Title}", true) }));

        said.Clear();
        state.ShowReply("It is **sunny** today.");
        Assert.That(said, Is.EqualTo(new[] { ("It is sunny today.", false) }), "without the marks");
    }

    [Test]
    public void AReplyThatIsSpokenAnywayIsNotSaidTwice()
    {
        using var folder = new NameCheckTests.TempFolder();
        var state = folder.NewState(new InMemorySecretStore());
        state.VoiceReplyChoice = DarianVoiceChoice.Heart;
        var said = new List<string>();
        state.Announce = (words, _) => said.Add(words);
        state.ShowReply("It is sunny today.");
        Assert.That(said, Is.Empty);
        state.ShowReply("Typed, so not spoken.", speak: false);
        Assert.That(said, Is.EqualTo(new[] { "Typed, so not spoken." }));
    }
}
