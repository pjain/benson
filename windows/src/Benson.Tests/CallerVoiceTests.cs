using Benson.Core.Abstractions;
using Benson.Core.Audio;
using NUnit.Framework;
using static Benson.Core.Audio.SpeechLoudness;

namespace Benson.Tests;

/// <summary>Whose voice it is. The Mac has the same tests (CallerVoiceTests).</summary>
[TestFixture]
public sealed class CallerVoiceTests
{
    /// <summary>Stands in for the voice model: 180 Hz is one person, 300 Hz another, and what lies between is a bit of both.</summary>
    internal sealed class PitchVoice : IVoiceModel
    {
        public bool IsReady => true;
        public void WarmLoadIfCached() { }
        public Task<bool> DownloadAndLoadAsync(IProgress<string>? status = null, CancellationToken ct = default) => Task.FromResult(true);
        public void Dispose() { }

        public float[]? VoiceOf(ReadOnlySpan<short> pcm16k)
        {
            int crossings = 0, loud = 0, last = 0;
            foreach (short s in pcm16k)
            {
                if (Math.Abs((int)s) < 60) continue;
                loud++;
                if (last != 0 && Math.Sign(s) != last) crossings++;
                last = Math.Sign(s);
            }
            double pitch = crossings * 8_000.0 / Math.Max(1, loud);
            double angle = Math.Clamp((pitch - 180) / 120, 0, 1) * Math.PI / 2;
            return [(float)Math.Cos(angle), (float)Math.Sin(angle)];
        }
    }

    private static CallerVoice.Heard At(double degrees, double seconds = 2) =>
        new([(float)Math.Cos(degrees * Math.PI / 180), (float)Math.Sin(degrees * Math.PI / 180)], seconds);

    [TestCase(Speaker.SomebodyElse, 60, 1.0, Speaker.User, TestName = "The same voice counts however quiet it is")]
    [TestCase(Speaker.User, 88, 1.5, Speaker.SomebodyElse, TestName = "Another voice does not count however loud it is")]
    [TestCase(Speaker.User, 88, 1.4, Speaker.User, TestName = "But not after a word or two")]
    [TestCase(Speaker.SomebodyElse, 80, 3, Speaker.SomebodyElse, TestName = "In doubt a quiet voice is somebody else")]
    [TestCase(Speaker.User, 80, 3, Speaker.User, TestName = "In doubt a loud voice is the user")]
    [TestCase(Speaker.Maybe, 80, 3, Speaker.Maybe, TestName = "In doubt it stays a maybe")]
    public void TheVoiceDecidesWhereItIsSure(Speaker byLoudness, double degrees, double seconds, Speaker who)
    {
        var caller = new CallerVoice();
        Assert.That(caller.WhoSpoke(byLoudness, At(degrees, seconds)), Is.EqualTo(byLoudness), "with nothing to compare, the loudness decides");
        caller.Took(At(0), called: true);
        Assert.That(caller.WhoSpoke(byLoudness, At(degrees, seconds)), Is.EqualTo(who));
        Assert.That(caller.WhoSpoke(byLoudness, null), Is.EqualTo(byLoudness));
    }

    [Test]
    public void AVoiceThatIsKnownWellIsToldFromOthersMoreSurely()
    {
        var caller = new CallerVoice();
        caller.Took(At(0), called: true);
        caller.Took(At(0), called: false);
        Assert.That(caller.WhoSpoke(Speaker.User, At(80, seconds: 2)), Is.EqualTo(Speaker.User), "two commands are too few");
        caller.Took(At(0), called: false);
        Assert.That(caller.WhoSpoke(Speaker.User, At(80, seconds: 2)), Is.EqualTo(Speaker.SomebodyElse));
        Assert.That(caller.WhoSpoke(Speaker.User, At(80, seconds: 1.9)), Is.EqualTo(Speaker.User), "and so is a short sentence");
        Assert.That(caller.WhoSpoke(Speaker.User, At(77, seconds: 2)), Is.EqualTo(Speaker.User));
    }

    /// <summary>Somebody else's sentence ended at 100 s, at -36 dB, and none of these words have Benson's name in them.</summary>
    [TestCase(Speaker.User, null, 0, -31, 101.2, Speaker.SomebodyElse, TestName = "Somewhat louder, and too short to know the voice by")]
    [TestCase(Speaker.User, 80, 1.3, -29, 102.8, Speaker.SomebodyElse, TestName = "The voice does not settle it")]
    [TestCase(Speaker.Maybe, null, 0, -27, 100.6, Speaker.SomebodyElse, TestName = "Much louder than theirs, and yet softer than the user is")]
    [TestCase(Speaker.User, null, 0, -26, 100.4, Speaker.User, TestName = "Somebody much closer speaks up")]
    [TestCase(Speaker.User, null, 0, -31, 103.4, Speaker.User, TestName = "Some time later")]
    [TestCase(Speaker.Maybe, null, 0, -36, 104.0, Speaker.Maybe, TestName = "Some time later, softly")]
    [TestCase(Speaker.User, 40, 0.5, -34, 100.3, Speaker.User, TestName = "Half a second shows that it is the user")]
    [TestCase(Speaker.Maybe, 70, 0.7, -37, 100.9, Speaker.Maybe, TestName = "Also a soft one, which stays a maybe")]
    [TestCase(Speaker.User, 89, 0.7, -26, 100.4, Speaker.User, TestName = "But never that it is somebody else")]
    [TestCase(Speaker.SomebodyElse, 40, 0.7, -41, 100.3, Speaker.SomebodyElse, TestName = "Nor that it is the user from across the room")]
    [TestCase(Speaker.SomebodyElse, 40, 1.1, -41, 100.3, Speaker.User, TestName = "A second does")]
    public void WhatFollowsOthersIsTheirsUnlessItIsTheUsersVoice(Speaker byLoudness, double? degrees, double seconds, float loudness, double began, Speaker who)
    {
        var caller = new CallerVoice();
        caller.Took(At(0), called: true);
        var others = new OthersHeard(-36, 100);
        var voice = degrees is { } d ? At(d, seconds) : null;
        Assert.That(caller.WhoSpoke(byLoudness, voice, loudness, began, others, 100, isAnswer: false), Is.EqualTo(who));
        Assert.That(caller.WhoSpoke(byLoudness, voice, loudness, began, others, 100, isAnswer: true), Is.EqualTo(caller.WhoSpoke(byLoudness, voice)),
            "Benson has asked");
        Assert.That(caller.WhoSpoke(byLoudness, voice, loudness, began, null, null, isAnswer: false), Is.EqualTo(caller.WhoSpoke(byLoudness, voice)),
            "nobody else was heard");
    }

    [TestCase(Speaker.User, -35, Speaker.User)]
    [TestCase(Speaker.Maybe, -34, Speaker.SomebodyElse)]
    [TestCase(Speaker.Maybe, -30, Speaker.Maybe)]
    public void WithNoVoiceToCompareOnlyTheLoudnessTellsWhoGoesOn(Speaker byLoudness, float loudness, Speaker who) =>
        Assert.That(new CallerVoice().WhoSpoke(byLoudness, At(0), loudness, 101, new OthersHeard(-36, 100), 100, isAnswer: false), Is.EqualTo(who));

    /// <summary>With others around, one second is enough to tell that it is not the user, also after a command of the user's.</summary>
    [TestCase(88, 1.1, 118, Speaker.SomebodyElse)]
    [TestCase(88, 1.1, 131, Speaker.User, TestName = "That was a while ago")]
    [TestCase(88, 0.9, 118, Speaker.User, TestName = "Too short")]
    [TestCase(82, 1.1, 118, Speaker.User, TestName = "Not plain enough")]
    public void APlainlyOtherVoiceIsKnownSoonerWhileOthersAreAround(double degrees, double seconds, double began, Speaker who)
    {
        var caller = new CallerVoice();
        caller.Took(At(0), called: true);
        Assert.That(caller.WhoSpoke(Speaker.User, At(degrees, seconds), -20, began, null, 100, isAnswer: false), Is.EqualTo(who));
    }

    [Test]
    public void AShortWordTeachesNothingAboutTheVoice()
    {
        var caller = new CallerVoice();
        caller.Took(At(0, seconds: 0.6), called: true);
        Assert.That(caller.IsKnown, Is.False);
        caller.Took(At(0), called: true);
        caller.Took(At(90, seconds: 0.6), called: true);
        Assert.That(caller.Likeness(At(0)), Is.EqualTo(1f).Within(0.001f), "the caller stays the caller");
        Assert.That(caller.IsTheCaller(At(0, seconds: 0.6)), Is.False, "enough to follow others, not to go on with a command");
        Assert.That(caller.IsTheCaller(At(0, seconds: 1)), Is.True);
    }

    [Test]
    public void OnlyACallByNameChangesWhoseVoiceItIs()
    {
        var caller = new CallerVoice();
        Assert.That(caller.Likeness(At(0)), Is.Null, "nobody has called yet");
        caller.Took(At(0), called: true);
        Assert.That(caller.Likeness(At(20)), Is.EqualTo(0.94f).Within(0.01f));
        caller.Took(At(95), called: false);
        Assert.That(caller.Likeness(At(0)), Is.EqualTo(1f).Within(0.001f), "somebody else's words do not blur it");
        caller.Took(At(20), called: false);
        Assert.That(caller.Likeness(At(10)), Is.EqualTo(1f).Within(0.001f), "each command makes it surer");
        caller.Took(At(95), called: true);
        Assert.That(caller.Likeness(At(95)), Is.EqualTo(1f).Within(0.001f), "somebody else called");
        caller.Forget();
        Assert.That(caller.IsKnown, Is.False);
    }

    [Test]
    public void TheVoiceIsTheLastFiveCommands()
    {
        var caller = new CallerVoice();
        caller.Took(At(0), called: true);
        for (int i = 0; i < 5; i++) caller.Took(At(60), called: false);
        Assert.That(caller.Likeness(At(60)), Is.EqualTo(1f).Within(0.001f));
        caller.Took(new([0, 0], 2), called: false);
        caller.Took(null, called: true);
        Assert.That(caller.Likeness(At(60)), Is.EqualTo(1f).Within(0.001f), "nothing heard changes nothing");
        Assert.That(caller.Likeness(new([1, 0, 0], 2)), Is.Null, "from another model");
    }

    [Test]
    public void OnlyTheVoiceInFrontIsListenedTo()
    {
        short[] user = SpeechLoudnessTests.Speech(1.5, 6_000), others = SpeechLoudnessTests.Speech(2, 500, pitch: 300), quiet = new short[16_000];
        var alone = CallerVoice.Speech([.. quiet, .. user, .. quiet]);
        Assert.That(alone.Length / 16_000.0, Is.EqualTo(1.5).Within(0.3));
        var voice = new PitchVoice().VoiceOf(CallerVoice.Speech([.. others, .. user, .. others]))!;
        Assert.That(voice[0], Is.GreaterThan(0.95f), "the talk behind it is left out");
        Assert.That(CallerVoice.Speech(SpeechLoudnessTests.Speech(0.6, 6_000)), Is.Empty, "too little to know a voice by");
        Assert.That(CallerVoice.Hear(null, user), Is.Null);
    }
}
