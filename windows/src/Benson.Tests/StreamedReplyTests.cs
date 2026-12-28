using Benson.Core.Audio;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>A reply is said while it is still being written: every sentence once, and nothing more of it once it was silenced.</summary>
[TestFixture]
public sealed class StreamedReplyTests
{
    private const string Whole = "Your train leaves at ten. It is on platform four. The next one is at eleven.";

    private static string Said(IReadOnlyList<string>? sentences) => sentences is null ? "all of it" : string.Join(" | ", sentences);

    [Test]
    public void EverySentenceIsSaidOnce()
    {
        var reply = new StreamedReply();
        reply.Begin();
        var said = new List<string>();
        for (int length = 1; length <= Whole.Length; length++) said.AddRange(reply.Grow(Whole[..length]));
        Assert.That(said, Is.EqualTo(new[] { "Your train leaves at ten.", "It is on platform four." }), "the last one may still go on");
        Assert.That(Said(reply.Finish(Whole)), Is.EqualTo("The next one is at eleven."));
        Assert.That(reply.IsBeingWritten, Is.False);
        Assert.That(reply.Grow(Whole), Is.Empty);
    }

    [Test]
    public void WithoutAStreamItIsSaidFromTheStart()
    {
        var reply = new StreamedReply();
        Assert.That(Said(reply.Finish(Whole)), Is.EqualTo("all of it"));
        reply.Begin();
        reply.Grow("Your train leaves at ten. It");
        reply.End();
        Assert.That(Said(reply.Finish(Whole)), Is.EqualTo("all of it"), "it was not a reply after all, and now it is one");
    }

    [Test]
    public void TheRestOfTheWordsComesInSentences()
    {
        var reply = new StreamedReply();
        reply.Begin();
        reply.Grow("Your train");
        Assert.That(Said(reply.Finish(Whole + "\n")), Is.EqualTo("Your train leaves at ten. | It is on platform four. | The next one is at eleven."));
    }

    [Test]
    public void AReplyThatEndsDifferentlyIsNotSaidAgain()
    {
        var reply = new StreamedReply();
        reply.Begin();
        reply.Grow(Whole);
        Assert.That(Said(reply.Finish("It leaves at half past ten.")), Is.Empty);
    }

    [Test]
    public void WhatWasSilencedStaysSilent()
    {
        var reply = new StreamedReply();
        reply.Begin();
        reply.Grow("Your train leaves at ten. It is \n");
        reply.Silence();
        Assert.That(reply.IsBeingWritten, Is.False);
        Assert.That(reply.WasSilenced("Your train leaves at ten. It is on"), Is.True);
        Assert.That(Said(reply.Finish(Whole)), Is.Empty, "nor is its end said");
        Assert.That(Said(reply.Finish(Whole)), Is.EqualTo("all of it"), "asked for again, it is");

        reply.Begin();
        reply.Grow("Your train leaves");
        reply.Silence();
        Assert.That(reply.WasSilenced("Your bus"), Is.False, "that is the next reply");
        Assert.That(reply.WasSilenced(Whole), Is.False, "and what was before it is over");

        reply.Silence();
        Assert.That(reply.WasSilenced(string.Empty), Is.False, "nothing was being written");
        reply.Begin();
        reply.Grow("Your train leaves");
        reply.Silence();
        reply.Forget();
        Assert.That(Said(reply.Finish(Whole)), Is.EqualTo("all of it"));
    }

    [Test]
    public void ALongReplyEndsWithASentence()
    {
        string sentence = "This sentence is one of a great many in a very long reply.", all = string.Join(' ', Enumerable.Repeat(sentence, 30));
        var reply = new StreamedReply();
        reply.Begin();
        var said = reply.Grow(all[..200]).Concat(reply.Grow(all[..900])).Concat(reply.Finish(all) ?? []).ToList();
        Assert.That(said, Is.All.EqualTo(sentence));
        Assert.That(said.Sum(s => s.Length), Is.InRange(StreamingSentenceChunker.MaxSpokenCharsPerReply, StreamingSentenceChunker.MaxSpokenCharsPerReply + sentence.Length));
        reply.Begin();
        Assert.That(reply.Grow(all[..200]), Is.Not.Empty, "the next reply has the same room");
    }

    [Test]
    public void TheMicrophoneIsAsItWasWantedLast()
    {
        var gate = new MicrophoneGate();
        var owner = new object();
        bool wanted = false, isClosed = false;
        int inside = 0, calls = 0;
        void Close(bool closed)
        {
            Assert.That(Interlocked.Increment(ref inside), Is.EqualTo(1), "one at a time");
            Assert.That(Monitor.IsEntered(owner), Is.False);
            calls++;
            isClosed = closed;
            Thread.SpinWait(200);
            Interlocked.Decrement(ref inside);
        }
        gate.Apply(Close);
        Assert.That(calls, Is.Zero, "nothing was wanted");
        for (int round = 0; round < 200; round++)
        {
            Parallel.For(0, 8, n =>
            {
                lock (owner)
                {
                    wanted = (n + round) % 2 == 0;
                    gate.Want(wanted);
                }
                gate.Apply(Close);
            });
            Assert.That(isClosed, Is.EqualTo(wanted));
        }
        calls = 0;
        gate.Want(closed: true);
        gate.Apply(Close);
        gate.Want(closed: true);
        gate.Apply(Close);
        Assert.That(calls, Is.EqualTo(2), "closed again, for the listening part forgets the echo then");
        gate.Want(closed: false);
        gate.Apply(null);
        gate.Want(closed: false);
        gate.Apply(_ => throw new InvalidOperationException());
        gate.Want(closed: false);
        gate.Apply(Close);
        Assert.That((calls, isClosed), Is.EqualTo((3, false)));
    }
}
