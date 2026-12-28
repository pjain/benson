using Benson.Core.Audio;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>"Mute" is done at once, like "stop". What it must never do is take a sentence for it that is about something else.</summary>
[TestFixture]
public sealed class MuteOrderTests
{
    private static MuteOrder? Order(string said, string name = "benson") => MuteOrders.Read(said, name);

    [Test]
    public void MutingItselfInTheWaysPeopleSayIt()
    {
        foreach (string said in new[]
                 {
                     "mute yourself", "Mute yourself.", "Benson, mute yourself", "mute yourself, Benson", "Mute yourself Benson.", "please mute yourself",
                     "can you mute yourself", "could you please mute yourself?", "by the way, mute yourself", "okay, mute yourself now", "just mute yourself please",
                     "mute your microphone", "mute the mic", "mute my mic"
                 }) Assert.That(Order(said), Is.EqualTo(MuteOrder.Itself), said);
        foreach (string said in new[] { "mute", "Mute.", "Benson, mute", "mute, Benson", "okay mute", "mute please", "Mute now." })
            Assert.That(Order(said), Is.EqualTo(MuteOrder.Alone), said);
    }

    [Test]
    public void AnotherNameWorksTheSame()
    {
        foreach (string said in new[] { "Athena, mute yourself", "mute yourself, Athena", "Mute yourself Athena.", "hey Athena, mute yourself" })
            Assert.That(Order(said, "athena"), Is.EqualTo(MuteOrder.Itself), said);
        Assert.That(Order("Athena, mute", "athena"), Is.EqualTo(MuteOrder.Alone));
        Assert.That(Order("mute, Athena", "hey athena"), Is.EqualTo(MuteOrder.Alone));
    }

    [Test]
    public void EverythingElseGoesToTheModel()
    {
        foreach (string said in new[]
                 {
                     "", "mute the video", "mute the tab", "mute this", "mute Spotify", "mute the Mac", "mute it", "mute my mic in Zoom", "mute me in the call",
                     "mute yourself when I'm in a call", "mute yourself and open Notes", "don't mute yourself", "unmute", "unmute yourself", "should I mute yourself",
                     "how do I mute you", "quite mute", "the notch gets quite mute", "she said mute yourself", "is it on mute", "open Notes and mute yourself",
                     "write mute yourself", "mute button", "press mute"
                 }) Assert.That(Order(said), Is.Null, said);
    }

    [Test]
    public void AMutedOneIsTypedTo()
    {
        foreach (string said in new[] { "unmute", "Unmute yourself", "Benson, unmute", "unmute your microphone" })
            Assert.That(MuteOrders.Read(said, "benson", verb: "unmute"), Is.Not.Null, said);
        foreach (string said in new[] { "unmute the video", "mute", "unmute me in Zoom" })
            Assert.That(MuteOrders.Read(said, "benson", verb: "unmute"), Is.Null, said);
    }

    [Test]
    public void TheSentenceMayStillGoOn()
    {
        Assert.That(MuteOrder.Itself.QuietMs(), Is.LessThan(MuteOrder.Alone.QuietMs()), "after \"mute\" alone \"the video\" may follow");
        Assert.That(MuteOrder.Alone.QuietMs(), Is.LessThanOrEqualTo(300));
    }

    // ---------------- while it is being said ----------------

    private static NameCheckTests.Ears Listening(List<string> did, Func<bool>? plays = null, string? packHears = null)
    {
        var ears = new NameCheckTests.Ears(withVoicePack: packHears is not null) { Awake = true };
        ears.Pack.Hears = packHears;
        ears.Voice.MuteItself = () => did.Add("muted");
        ears.Voice.IsSomethingPlaying = plays;
        return ears;
    }

    [TestCase("mute yourself", null)]
    [TestCase("benson mute yourself", null)]
    [TestCase("mute", null)]
    [TestCase("mute", "Mute.")]
    public async Task ItIsDoneBeforeTheSentenceIsSentOff(string said, string? packHears)
    {
        List<string> did = [];
        using var ears = Listening(did, packHears: packHears);
        ears.Hum();
        ears.Partial(said);
        await NameCheckTests.Until(() => did.Count > 0, "it is muted");
        await Task.Delay(100);
        Assert.That(ears.Heard, Is.Empty, "the words were the order, and no command");
        Assert.That(did, Has.Count.EqualTo(1));
        Assert.That(ears.State.GetRecentLog().Any(line => line.Contains("Voice: told to mute, done")), Is.True);
    }

    [Test]
    public async Task TheRestOfTheSentenceDecides()
    {
        List<string> did = [];
        using var ears = Listening(did);
        ears.Partial("benson mute");
        await Task.Delay(100);
        ears.Say("benson mute the video");
        await NameCheckTests.Until(() => ears.Heard.Count > 0, "the command is sent off");
        await Task.Delay(400);
        Assert.That(did, Is.Empty);
        Assert.That(ears.Heard.Single().Command, Is.EqualTo("mute the video"));
    }

    [Test]
    public async Task WithMusicOnItIsAboutTheMusic()
    {
        List<string> did = [];
        int asked = 0;
        using var ears = Listening(did, plays: () => { asked++; return true; });
        ears.Partial("benson mute");
        await Task.Delay(1_000);
        ears.Partial("benson mute");
        ears.Say("benson mute");
        await NameCheckTests.Until(() => ears.Heard.Count > 0, "it is a command like any other");
        Assert.That(did, Is.Empty);
        Assert.That(asked, Is.EqualTo(1), "asked once, and not again for the same words");
    }

    [Test]
    public async Task TheVoicePackHearsBest()
    {
        List<string> did = [];
        using var ears = Listening(did, packHears: "Moot point.");
        ears.Hum();
        ears.Partial("mute");
        await Task.Delay(1_500);
        Assert.That(did, Is.Empty);
    }
}
