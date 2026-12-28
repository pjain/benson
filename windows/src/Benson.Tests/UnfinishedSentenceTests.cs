using Benson.Core.Audio;
using Benson.Core.Models;
using Benson.Core.Security;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>A pause in the middle of a sentence, and one question for a text and the Enter that sends it.</summary>
[TestFixture]
public sealed class UnfinishedSentenceTests
{
    /// <summary>
    /// It reads like talk about someone or something else, because it is what the message says. So it goes by who says it
    /// and how soon, never by the words before it or its own.
    /// </summary>
    [TestCase(0.0, true, true)]
    [TestCase(1.6, true, true)]
    [TestCase(2.8, true, true)]
    [TestCase(12.0, true, false)]
    [TestCase(0.5, false, false)]
    public void TheRestOfAMessageNeedsNoName(double gap, bool isTheCaller, bool isTheRest) =>
        Assert.That(CommandJoining.IsTheRest(gap, isTheCaller), Is.EqualTo(isTheRest));

    [Test]
    public void OnlyAVoiceThatIsKnownIsTheCallers()
    {
        var caller = new CallerVoice();
        var own = new CallerVoice.Heard([1, 0, 0], 2);
        Assert.That(caller.IsTheCaller(own), Is.False, "nobody called yet");
        caller.Took(own, called: true);
        Assert.That(caller.IsTheCaller(own), Is.True);
        Assert.That(caller.IsTheCaller(new CallerVoice.Heard([0, 1, 0], 2)), Is.False);
        Assert.That(caller.IsTheCaller(null), Is.False, "too little was said to know it");
    }

    private static SafetyRisk? AfterReading(ActionStep step, SafetyOutboundContext context) =>
        SafetyGate.EvaluateRisk(step, "Windows Terminal", "WindowsTerminal", webTainted: true, outbound: context);

    [Test]
    public void OneYesCoversATextAndTheEnterThatSendsIt()
    {
        var enter = new ActionStep { Op = "key", Key = "enter" };
        var typed = new SafetyOutboundContext(RecentTypedText: "The build failed again");
        Assert.That(AfterReading(new ActionStep { Op = "type_text", Text = "The build failed again" }, new()), Is.Not.Null);
        Assert.That(AfterReading(enter, typed)?.Preview, Is.EqualTo("The build failed again"), "the card shows what Enter sends");
        Assert.That(AfterReading(enter, new()), Is.Not.Null, "nothing is known to be typed");
        var allowed = typed with { TypedTextAllowed = true };
        Assert.That(AfterReading(enter, allowed), Is.Null);
        Assert.That(AfterReading(new ActionStep { Op = "hotkey", Keys = ["ctrl", "v"] }, allowed), Is.Not.Null, "the yes was to that text only");
    }
}
