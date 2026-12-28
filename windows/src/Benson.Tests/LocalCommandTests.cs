using Benson.Core.Audio;
using Benson.Core.Brain;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>What Benson answers by itself, without asking a model. The Mac has the same commands.</summary>
[TestFixture]
public sealed class LocalCommandTests
{
    private static LoopTests.Desk Desk() => new(_ => [new(0, """{"say":"Done.","actions":[],"more_steps":false}""")]);

    [TestCase(true, "Remembered: my desk is upstairs")]
    [TestCase(false, "Memory is off. You can turn it on in Settings.")]
    [CancelAfter(30_000)]
    public async Task NothingIsKeptWhileMemoryIsOff(bool isOn, string answer)
    {
        using var desk = Desk();
        desk.State.UsesMemory = isOn;
        await desk.Do("remember that my desk is upstairs");
        Assert.That(desk.Replies, Is.EqualTo(new[] { answer }));
        Assert.That(File.Exists(desk.Memory.FilePath), Is.EqualTo(isOn));
        Assert.That(desk.Model.Requests, Is.Zero);
    }

    [Test, CancelAfter(30_000)]
    public async Task WhatWasKeptCanBeClearedWhileMemoryIsOff()
    {
        using var desk = Desk();
        desk.Memory.AppendBullet("my desk is upstairs");
        desk.State.UsesMemory = false;
        await desk.Do("forget my memory");
        Assert.That(desk.Replies, Is.EqualTo(new[] { "Cleared personal memory." }));
        desk.State.UsesMemory = true;
        Assert.That(desk.Memory.HasMemory(), Is.False);
    }

    [TestCase("show last reply")]
    [TestCase("Repeat that.")]
    [CancelAfter(30_000)]
    public async Task TheLastReplyComesBack(string command)
    {
        using var desk = Desk();
        desk.State.ShowReply("Forty two.", speak: false);
        desk.State.HideReply();
        await desk.Do(command);
        Assert.That(desk.State.ReplyText, Is.EqualTo("Forty two."));
        Assert.That(desk.Model.Requests, Is.Zero);
        Assert.That(VoiceCommandParsers.ShouldSkipCloudRefine(command), Is.True);
    }

    [Test]
    public void ANewSessionForgetsTheLastReply()
    {
        using var desk = Desk();
        desk.State.ShowReply("Forty two.", speak: false);
        desk.Brain.ClearSession();
        Assert.That(desk.State.LastReplyText, Is.Null);
    }

    /// <summary>The next command does not take away an answer that there was no time to read yet.</summary>
    [Test, CancelAfter(30_000)]
    public async Task AReplyThatWasNotReadYetStays()
    {
        string answer = string.Join(' ', Enumerable.Repeat("a long answer with many words", 12));
        using var desk = Desk();
        desk.State.ShowReply(answer, speak: false);
        await desk.Do("select all");
        Assert.That(desk.Input.Hotkeys, Is.EqualTo(new[] { "ctrl+a" }));
        Assert.That(desk.State.ReplyText, Is.EqualTo(answer));
    }
}
