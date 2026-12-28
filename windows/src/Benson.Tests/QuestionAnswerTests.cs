using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>The card shows that the answer has arrived, and so does the undo chip.</summary>
[TestFixture]
public sealed class QuestionAnswerTests
{
    private static readonly TimeSpan UntilItIsGone = TimeSpan.FromSeconds(AppState.TickSeconds + AppState.LeaveSeconds + 0.4);

    private NameCheckTests.TempFolder _folder = null!;
    private AppState _state = null!;

    [SetUp]
    public void SetUp()
    {
        _folder = new NameCheckTests.TempFolder();
        _state = _folder.NewState(new InMemorySecretStore());
    }

    [TearDown]
    public void TearDown() => _folder.Dispose();

    private PendingConfirmation Ask(string summary)
    {
        var question = new PendingConfirmation(summary, "", "Hi, I'm on my way.", IsMessage: true);
        _state.PendingConfirmation = question;
        return question;
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task TheAnswerShowsForAMomentAndGoes(bool isYes)
    {
        var question = Ask("Send in Mail");
        Assert.That(_state.QuestionAnswer, Is.EqualTo(QuestionAnswer.None));
        _state.SoundsLikeYes(true);
        Assert.That(_state.QuestionAnswer, Is.EqualTo(QuestionAnswer.Heard));
        _state.SoundsLikeYes(false);
        Assert.That(_state.QuestionAnswer, Is.EqualTo(QuestionAnswer.None));
        if (isYes) _state.ShowYes();
        else _state.ShowNo();
        _state.SoundsLikeYes(false);
        _state.PendingConfirmation = null;
        _state.SoundsLikeYes(false);
        Assert.That(_state.QuestionOnScreen, Is.EqualTo(question), "the card stays for its tick or cross");
        Assert.That(_state.QuestionAnswer, Is.EqualTo(isYes ? QuestionAnswer.Yes : QuestionAnswer.No));
        Assert.That((_state.QuestionAnswer.IsYes(), _state.QuestionAnswer.IsNo(), _state.QuestionAnswer.IsLeaving()), Is.EqualTo((isYes, !isYes, false)));
        await Task.Delay(UntilItIsGone);
        Assert.That((_state.QuestionOnScreen, _state.QuestionAnswer), Is.EqualTo(((PendingConfirmation?)null, QuestionAnswer.None)));
    }

    /// <summary>From the live words to the button, before anything is decided.</summary>
    [TestCase(false, "yes", true)]
    [TestCase(false, "yes but which file", false)]
    [TestCase(false, "send it", false, Description = "a card takes only its own words")]
    [TestCase(true, "yes", true)]
    [TestCase(true, "send it", true)]
    [TestCase(true, "send it to Ben instead", false)]
    [TestCase(true, "no", false)]
    public void TheButtonIsPressedInWhileAYesIsHeard(bool isMessage, string words, bool isPressed)
    {
        using var ears = new NameCheckTests.Ears();
        ears.Voice.ResetForConfirmation();
        ears.State.PendingConfirmation = new PendingConfirmation(isMessage ? "Send in Mail" : "Delete a file", "", "notes.txt", IsMessage: isMessage);
        ears.State.Phase = JarvisPhase.Confirming;
        Thread.Sleep(450);
        var all = words.Split(' ');
        for (int n = 1; n <= all.Length; n++) ears.Partial(string.Join(' ', all.Take(n)));
        Assert.That(ears.State.QuestionAnswer, Is.EqualTo(isPressed ? QuestionAnswer.Heard : QuestionAnswer.None));
        ears.Partial(words + " and then tell me about it");
        Assert.That(ears.State.QuestionAnswer, Is.EqualTo(QuestionAnswer.None), "it was not the whole answer");
    }

    [Test]
    public async Task TheNextQuestionTakesThePlaceOfTheTick()
    {
        Ask("Send in Mail");
        _state.ShowYes();
        _state.PendingConfirmation = null;
        var next = Ask("Send in Slack");
        Assert.That((_state.QuestionOnScreen, _state.QuestionAnswer), Is.EqualTo((next, QuestionAnswer.None)));
        await Task.Delay(UntilItIsGone);
        Assert.That(_state.QuestionOnScreen, Is.EqualTo(next), "the first tick's end leaves it alone");
    }

    [Test, CancelAfter(10_000)]
    public async Task TheAnswerIsGivenAtOnceAndShowsOnTheCard(CancellationToken ct)
    {
        var gate = new SafetyGate { SaidYes = _state.ShowYes, SaidNo = _state.ShowNo };
        async Task<Task<bool>> Asked()
        {
            var asked = gate.RequestVerbalConfirmationAsync(
                new SafetyRisk("test", "Delete a file", "notes.txt", IgnoresGlobalToggle: true), requireVoiceConfirmation: true,
                setPending: p => _state.PendingConfirmation = p, setPhase: _ => { }, resetSttForConfirmation: () => { }, playConfirmCue: () => { },
                speakPrompt: _ => { }, stopTts: () => { }, log: _ => { });
            while (_state.PendingConfirmation is null) await Task.Delay(5, ct);
            return asked;
        }

        foreach (bool approves in new[] { false, true })
        {
            var asked = await Asked();
            gate.Answer(approves, p => _state.PendingConfirmation = p);
            Assert.That(_state.PendingConfirmation, Is.Null);
            Assert.That(_state.QuestionOnScreen, Is.Not.Null, "the card stays for its tick or cross");
            Assert.That(_state.QuestionAnswer, Is.EqualTo(approves ? QuestionAnswer.Yes : QuestionAnswer.No));
            Assert.That(await asked, Is.EqualTo(approves));
        }
        // "Stop" is no answer to the question: its card just goes.
        var stopped = await Asked();
        gate.ResolveConfirmation(false, p => _state.PendingConfirmation = p);
        Assert.That(_state.QuestionOnScreen, Is.Null);
        Assert.That(await stopped, Is.False);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task UndoIsTickedOffOnlyWhenSomethingWasTakenBack(bool tookBack)
    {
        _state.ShowUndoChip("typed text");
        var result = await _state.UndoingAsync(async () =>
        {
            Assert.That(_state.UndoAnswer, Is.EqualTo(QuestionAnswer.Heard));
            Assert.That(_state.CanUndoLastTask, Is.True, "the chip stays while it works");
            Assert.That(await _state.UndoingAsync(() => throw new InvalidOperationException("one undo at a time")), Is.Null);
            return new Rewound("done", tookBack);
        });
        Assert.That(result?.Said, Is.EqualTo("done"));
        Assert.That(_state.UndoAnswer, Is.EqualTo(tookBack ? QuestionAnswer.Yes : QuestionAnswer.None));
        Assert.That(_state.CanUndoLastTask, Is.EqualTo(tookBack), "no tick, no chip");
        await Task.Delay(UntilItIsGone);
        Assert.That((_state.CanUndoLastTask, _state.UndoAnswer), Is.EqualTo((false, QuestionAnswer.None)));
    }

    [Test]
    public async Task UndoGivesTimeToReadItsLine_AndWaitsForTheMouse()
    {
        _state.ShowUndoChip("typed text");
        Assert.That(_state.UndoChipSeconds, Is.EqualTo(4.2));
        const string more = "moved four files, renamed two folders, typed a line in Notes and closed the window that was in front";
        _state.ShowUndoChip(more);
        Assert.That(_state.UndoChipSeconds, Is.EqualTo(ReadingTime.Seconds(more)).And.GreaterThan(4.2));

        await Task.Delay(100);
        Assert.That(_state.UndoChipLeft, Is.LessThan(1).And.GreaterThan(0));
        _state.SetUndoHoverPaused(true);
        double held = _state.UndoChipLeft;
        await Task.Delay(100);
        Assert.That(_state.UndoChipLeft, Is.EqualTo(held));
        _state.SetUndoHoverPaused(false);
        await Task.Delay(100);
        Assert.That(_state.UndoChipLeft, Is.LessThan(held));
        _state.HideUndoChip();
        Assert.That(_state.UndoChipLeft, Is.Zero);
    }
}
