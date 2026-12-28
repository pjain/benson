using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>How long a reply can be read, and how a long one moves on with its reader.</summary>
[TestFixture]
public sealed class ReadingTimeTests
{
    /// <summary>An average reader needs about 60 / 238 of a second for a word. A reply has to give them that and a moment to look over.</summary>
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(4)]
    [TestCase(8)]
    public void EverybodyWhoReadsAtAnAverageSpeedCanFinish(int times)
    {
        string text = string.Join(' ', Enumerable.Repeat("Your next meeting is with Sam at three. It was moved from two because the room was taken.", times));
        double needed = text.Split(' ').Length * 60.0 / 238 + 1;
        Assert.That(ReadingTime.Seconds(text), Is.GreaterThan(needed).And.LessThan(needed * 1.5 + 1));
    }

    [Test]
    public void ShortWordsDoNotFlashAndLongOnesDoNotStayForever()
    {
        Assert.That(ReadingTime.Seconds("Done."), Is.EqualTo(ReadingTime.Shortest));
        Assert.That(ReadingTime.Seconds(""), Is.EqualTo(ReadingTime.Shortest));
        Assert.That(ReadingTime.Seconds(string.Concat(Enumerable.Repeat("word ", 5_000))), Is.EqualTo(ReadingTime.Longest));
    }

    [TestCase("Don't wait, it's 3.5 km and closes at 8:30.", 9)]
    [TestCase("One. Two, three: four", 4)]
    [TestCase("a well-known caf\u00E9", 4)]
    public void WordsAreCountedAsPeopleReadThem(string text, double words) => Assert.That(ReadingTime.Words(text), Is.EqualTo(words));

    [Test]
    public void LanguagesWithoutSpacesCountTheirWords()
    {
        Assert.That(ReadingTime.Words("你的下一个会议是今天下午三点和团队一起在大会议室"), Is.GreaterThan(8));
        Assert.That(ReadingTime.Words("https://example.com/reports/2026/december/summary-final.pdf"), Is.GreaterThan(5));
    }

    [TestCase(150)]
    [TestCase(330)]
    [TestCase(600)]
    public void ALongReplyStartsAtItsBeginningAndKeepsPaceWithTheReader(double words)
    {
        const double window = 280;
        double height = words * 3.2, needed = ReadingTime.ToNotice + words / ReadingTime.WordsPerSecond;
        double Top(double seconds) => ReadingTime.Scrolled(seconds, needed, height, window) * (height - window);
        Assert.That(Top(0), Is.Zero);
        Assert.That(Top(8), Is.Zero, "the first words are still being read");
        for (double second = 0; second <= needed; second += 0.5)
        {
            double reading = height * Math.Max(0, second - ReadingTime.ToNotice) / (needed - ReadingTime.ToNotice);
            Assert.That(reading, Is.GreaterThanOrEqualTo(Top(second)), $"{second} s: the line being read is out at the top");
            Assert.That(reading, Is.LessThanOrEqualTo(Top(second) + window), $"{second} s: the line being read is not there yet");
        }
        Assert.That(Top(needed), Is.EqualTo(height - window).Within(0.01), "it ends at the end");
        Assert.That(ReadingTime.Scrolled(60, 30, 200, window), Is.Zero, "nothing to scroll");
    }

    [Test]
    public void ItMovesOnWithTheReaderToTheEnd()
    {
        var reading = new ReadingScroll { SecondsToRead = 30 };
        var places = Scroll(reading, 0, 35);
        Assert.That(places, Is.Ordered, "never back");
        Assert.That(places.Any(place => place is > 40 and < 680), Is.True, "it goes there step by step");
        Assert.That(places[^1], Is.EqualTo(720).Within(1), "and it ends at the end");
        reading.Restart();
        Assert.That(Scroll(reading, 0, 2)[^1], Is.Zero, "the next reply starts at its beginning");
    }

    [Test]
    public void ItWaitsWhileTheMouseIsOnIt()
    {
        var reading = new ReadingScroll { SecondsToRead = 30 };
        double there = Scroll(reading, 0, 15)[^1];
        Assert.That(there, Is.GreaterThan(0));
        Assert.That(reading.Step(10, there, 1_000, 280, isHeld: true), Is.Null);
        Assert.That(Scroll(reading, there, 1)[^1], Is.LessThan(there + 60), "the time under the mouse is not caught up with");
    }

    [Test]
    public void AReaderWhoScrollsIsLeftAlone()
    {
        var reading = new ReadingScroll { SecondsToRead = 30 };
        double there = Scroll(reading, 0, 12)[^1];
        Assert.That(Scroll(reading, there + 200, 20)[^1], Is.EqualTo(there + 200));
    }

    [Test]
    public async Task AReplyStaysUntilItHasBeenSaid()
    {
        using var folder = new NameCheckTests.TempFolder();
        var state = folder.NewState(new InMemorySecretStore());
        bool speaks = true;
        state.IsSpeaking = () => speaks;
        state.ShowReply("Done.", speak: false);
        await Task.Delay(TimeSpan.FromSeconds(ReadingTime.Shortest + 0.6));
        Assert.That(state.ReplyText, Is.EqualTo("Done."));
        speaks = false;
        await Task.Delay(TimeSpan.FromSeconds(1.5));
        Assert.That(state.ReplyText, Is.Null);
    }

    [Test]
    public void NewWordsTakeAReplyAwayOnlyOnceItWasRead()
    {
        using var folder = new NameCheckTests.TempFolder();
        var state = folder.NewState(new InMemorySecretStore());
        int stopped = 0;
        state.VoiceReplyDisabled += () => stopped++;
        state.ShowReply("The train leaves at ten past nine from platform four.", speak: false);
        state.DismissReplyOnceRead();
        Assert.That(state.ReplyText, Is.Not.Null, "there was no time to read it yet");
        Assert.That(stopped, Is.EqualTo(1), "but it is not said to the end");
        state.ShowReply("It leaves in five minutes.", speak: false);
        Assert.That(state.ReplyText, Is.EqualTo("It leaves in five minutes."), "the next reply takes its place at once");
        state.DismissReply();
        Assert.That(state.ReplyText, Is.Null);
        state.UpdateStreamingReply("The next train");
        state.DismissReplyOnceRead();
        Assert.That(state.ReplyText, Is.Null, "an answer that is still coming in is not one to read to the end");
    }

    [Test]
    public void TheLastReplyCanBeShownAgain()
    {
        using var folder = new NameCheckTests.TempFolder();
        var state = folder.NewState(new InMemorySecretStore());
        state.RecallLastReply();
        Assert.That(state.ReplyText, Is.Null, "there was none");
        state.ShowReply("Platform four.", speak: false);
        state.DismissReply();
        state.RecallLastReply();
        Assert.That(state.ReplyText, Is.EqualTo("Platform four."));
        state.DismissReply();
        state.ClearLastReply();
        state.RecallLastReply();
        Assert.That(state.ReplyText, Is.Null);
    }

    [Test]
    public void AReplysButtonGoesWithItsReply()
    {
        using var folder = new NameCheckTests.TempFolder();
        var state = folder.NewState(new InMemorySecretStore());
        int pressed = 0;
        state.ShowReply("Shall I go on?", speak: false, actionLabel: " Continue ", action: () => pressed++);
        Assert.That(state.ReplyActionLabel, Is.EqualTo("Continue"));
        state.InvokeReplyAction();
        Assert.That((pressed, state.ReplyText, state.ReplyActionLabel), Is.EqualTo((1, (string?)null, (string?)null)));

        state.ShowReply("No key yet.", speak: false, isError: true, actionLabel: "Add Key", action: () => pressed++);
        state.UpdateStreamingReply("The next answer");
        Assert.That(state.ReplyActionLabel, Is.Null, "the next reply does not keep it");

        state.ShowReply("Nothing to press.", speak: false, actionLabel: "Continue");
        Assert.That(state.ReplyActionLabel, Is.Null, "a button that does nothing is not shown");
        state.HideReply();
    }

    /// <summary>Where a text of 1000 in a window of 280 is at each step of 50 ms.</summary>
    private static List<double> Scroll(ReadingScroll reading, double place, double seconds)
    {
        var places = new List<double> { place };
        for (double passed = 0; passed < seconds; passed += 0.05)
        {
            place = reading.Step(0.05, place, 1_000, 280, isHeld: false) ?? place;
            places.Add(place);
        }
        return places;
    }
}
