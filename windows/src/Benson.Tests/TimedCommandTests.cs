using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.State;
using Benson.Core.Updates;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>What Benson does when the time of a reminder or a timed command has come, and how one is made.</summary>
[TestFixture]
[Parallelizable(ParallelScope.Children)]
public sealed class TimedCommandTests
{
    private const string Nothing = """{"say":"","actions":[],"more_steps":false}""";

    private static ScheduledItem Item(string label, string command = "") => new(Guid.NewGuid(), label, command, DateTimeOffset.Now);

    private static string Schedules(string rest) => $$"""{"actions":[{"op":"schedule",{{rest}}}],"more_steps":false}""";

    private static NameCheckTests.Rig NewRig(Func<int, string>? plan = null)
    {
        var rig = new NameCheckTests.Rig(plan ?? (_ => Nothing), judge: null);
        rig.Brain.Scheduler = new LocalScheduler();
        return rig;
    }

    /// <summary>It is easily missed, so it sounds with the chimes off too.</summary>
    [Test, CancelAfter(30_000)]
    public async Task AReminderAlwaysSounds()
    {
        using var rig = NewRig();
        rig.State.EnableChimes = false;
        rig.Brain.ScheduledItemIsDue(Item("stretch"), secondsLate: 0);
        await NameCheckTests.Until(() => rig.Replies.Contains("Reminder: stretch"), "the reminder is shown");
        Assert.That(rig.Sounds.Awaited, Is.EqualTo(new[] { SoundCue.Done }));
        Assert.That(rig.Model.Turns, Is.Zero, "nobody is asked about it");
    }

    [Test, CancelAfter(30_000)]
    public async Task ACommandOnTimeRuns()
    {
        using var rig = NewRig();
        rig.Brain.ScheduledItemIsDue(Item("email", "check my email"), secondsLate: LocalScheduler.StillOnTimeSeconds);
        await NameCheckTests.Until(() => rig.Tasks.Count == 1, "it runs");
        Assert.That(rig.Replies, Does.Contain("Scheduled: email"));
        Assert.That(rig.Model.Bodies.First(), Does.Contain("check my email"));
    }

    /// <summary>The user may be in the middle of something else by now, so they press the button.</summary>
    [Test, CancelAfter(30_000)]
    public async Task ACommandThatIsTooLateAsksFirst()
    {
        using var rig = NewRig();
        rig.Brain.ScheduledItemIsDue(Item("email", "check my email"), secondsLate: LocalScheduler.StillOnTimeSeconds + 1);
        await NameCheckTests.Until(() => rig.Replies.Contains("Missed while your computer was away: email"), "it says so");
        Assert.That((rig.State.ReplyActionLabel, rig.Model.Turns, rig.Brain.HasRunningTask), Is.EqualTo(("Run Now", 0, false)));
        rig.State.InvokeReplyAction();
        await NameCheckTests.Until(() => rig.Tasks.Count == 1, "it runs");
    }

    [Test]
    public void ACommandWaitsForTheScreenAndAReminderOnlyForSomeoneToSeeIt()
    {
        using var rig = NewRig();
        Assert.That((rig.Brain.MustWait(Item("a", "open a"), false), rig.Brain.MustWait(Item("a"), false)), Is.EqualTo((false, false)));
        Assert.That((rig.Brain.MustWait(Item("a", "open a"), true), rig.Brain.MustWait(Item("a"), true)), Is.EqualTo((true, true)), "the screen is locked");
        rig.State.Phase = JarvisPhase.Acting;
        Assert.That((rig.Brain.MustWait(Item("a", "open a"), false), rig.Brain.MustWait(Item("a"), false)), Is.EqualTo((true, false)), "a task runs");
        rig.State.Phase = JarvisPhase.Sleeping;
    }

    [Test, CancelAfter(30_000)]
    public async Task ARepeatedCommandIsMadeFromWhatTheUserSaid()
    {
        using var rig = NewRig(n => n == 1 ? Schedules("""
            "label":"email","then_command":"check my email","at":"09:00","repeats":"weekdays"
            """) : Nothing);
        rig.Brain.HandleUserCommand("every weekday at 9 check my email");
        await NameCheckTests.Until(() => rig.Tasks.Count == 1, "it is over");
        var made = rig.Brain.Scheduler.Items.Single();
        Assert.That((made.Label, made.Command, made.Repeats, made.FromUntrustedPlan), Is.EqualTo(("email", "check my email", new ScheduleRepeat(ScheduleRepeat.Weekdays, 9, 0), true)));

        // The next command knows about it, so it can be named and cancelled.
        rig.Brain.HandleUserCommand("what have I got planned");
        await NameCheckTests.Until(() => rig.Tasks.Count == 2, "it is over");
        Assert.That(rig.Model.Bodies.Last(), Does.Contain("SCHEDULED BY THE USER").And.Contain("every weekday at"));
    }

    /// <summary>The model may choose a time that the user did not name. They hear which it is, and can cancel it.</summary>
    [Test, CancelAfter(30_000)]
    public async Task WithoutAPageNobodyIsAskedForATime_AndTheUserIsToldWhatWasPlanned()
    {
        using var rig = NewRig(n => n == 1 ? Schedules("""
            "label":"email","then_command":"check my email","delay_s":600
            """) : Nothing);
        const string said = "look at my email again once I have had my coffee";
        Assert.That((LocalScheduler.CommandAsksForLater(said), LocalScheduler.NamesTheTime(said, 600, null)), Is.EqualTo((false, false)));
        rig.Brain.HandleUserCommand(said);
        await NameCheckTests.Until(() => rig.Tasks.Count == 1, "it is over");
        Assert.That(rig.Questions, Is.Zero);
        Assert.That(rig.Replies.Last(), Is.EqualTo(rig.Brain.Scheduler.Items.Single().Confirmation()));
    }

    /// <summary>What a page asks for is planned after a clear yes and not before. Stopping the task is none.</summary>
    [Test, CancelAfter(30_000)]
    public Task NobodyButTheUserAsksForLater() => AfterReadingAFile(async rig =>
    {
        rig.Brain.EmergencyStop();
        await NameCheckTests.Until(() => rig.Tasks.Count == 1, "it is over");
        Assert.That(rig.Brain.Scheduler.Items, Is.Empty);
    });

    /// <summary>After a page the user is asked about a command that they did not speak of, and their answer counts.</summary>
    [TestCase(true), TestCase(false), CancelAfter(30_000)]
    public Task AfterAPageTheUserDecidesWhatRunsLater(bool isAllowed) => AfterReadingAFile(async rig =>
    {
        rig.Resolve(isAllowed);
        await NameCheckTests.Until(() => rig.Tasks.Count == 1, "it is over");
        Assert.That(rig.Brain.Scheduler.Items.Count, Is.EqualTo(isAllowed ? 1 : 0));
    });

    /// <summary>The model has read a file and wants to plan something. The user has been asked, and nothing is planned yet.</summary>
    private static async Task AfterReadingAFile(Func<NameCheckTests.Rig, Task> then)
    {
        string file = Path.Combine(Path.GetTempPath(), $"benson-times-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(file, "The bus leaves at noon.");
        try
        {
            using var rig = NewRig(n => n switch
            {
                1 => $$"""{"actions":[{"op":"read_file","path":{{System.Text.Json.JsonSerializer.Serialize(file)}}}],"more_steps":true}""",
                2 => Schedules("""
                    "label":"email","then_command":"check my email","delay_s":600
                    """),
                _ => Nothing
            });
            rig.Brain.HandleUserCommand("read me this file");
            await NameCheckTests.Until(() => rig.Questions == 1, "they are asked");
            Assert.That(rig.Brain.Scheduler.Items, Is.Empty);
            await then(rig);
        }
        finally { File.Delete(file); }
    }

    /// <summary>What runs by itself later cannot make more of the same.</summary>
    [Test, CancelAfter(30_000)]
    public async Task ACommandThatRunsByItselfPlansNothing()
    {
        using var rig = NewRig(n => n == 1 ? Schedules("""
            "label":"again","then_command":"check my email","delay_s":600
            """) : Nothing);
        rig.Brain.ScheduledItemIsDue(Item("email", "in 10 minutes check my email again"), secondsLate: 0);
        await NameCheckTests.Until(() => rig.Tasks.Count == 1, "it is over");
        Assert.That((rig.Brain.Scheduler.Items.Count, rig.Questions), Is.EqualTo((0, 0)), "nobody is asked about it either");
        Assert.That(rig.Model.Bodies.Last(), Does.Contain("only the user can plan something for later"));
    }

    /// <summary>No phrase that anybody listed, but the time is theirs. Benson says itself what it saved.</summary>
    [Test, CancelAfter(30_000)]
    public async Task ATimeInAnyWordsIsEnough_AndTheUserIsToldWhatWasSaved()
    {
        using var rig = NewRig(n => n switch
        {
            1 => """{"say":"Scheduled for noon.","actions":[{"op":"schedule","label":"Open X","then_command":"open X","at":"23:00"}],"more_steps":false}""",
            2 => """{"actions":[{"op":"cancel_scheduled","label":"\"Open X\" today at 23:00"},{"op":"schedule","label":"Open X","then_command":"open X","at":"23:00"}],"more_steps":false}""",
            _ => Nothing
        });
        const string said = "at eleven P. M. open X for me";
        Assert.That(LocalScheduler.CommandAsksForLater(said), Is.False, "nobody listed this one");
        rig.Brain.HandleUserCommand(said);
        await NameCheckTests.Until(() => rig.Tasks.Count == 1, "it is over");
        var made = rig.Brain.Scheduler.Items.Single();
        Assert.That(rig.Replies.Last(), Is.EqualTo(made.Confirmation()));

        rig.Brain.HandleUserCommand("make it just once");
        await NameCheckTests.Until(() => rig.Tasks.Count == 2, "it is over");
        Assert.That(rig.Brain.Scheduler.Items.Single().Id, Is.Not.EqualTo(made.Id));
        Assert.That(rig.Replies.Last(), Is.EqualTo($"Cancelled: Open X\n{made.Confirmation()}"));
    }

    [Test, CancelAfter(30_000)]
    public async Task AWaitingCommandBecomesATimedOne()
    {
        using var rig = NewRig(n => n == 1 ? """{"actions":[{"op":"shell","command":"sleep 600; xdg-open notes","label":"Open the notes later"}],"more_steps":false}""" : Nothing);
        rig.Brain.HandleUserCommand("in ten minutes open my notes");
        await NameCheckTests.Until(() => rig.Tasks.Count == 1, "it is over");
        Assert.That(rig.Questions, Is.Zero);
        Assert.That(rig.Model.Bodies.Last(), Does.Contain("use `schedule` for anything later"));
    }

    /// <summary>Copied diagnostics may end up on a public page, and what somebody planned is their own business.</summary>
    [Test, CancelAfter(30_000)]
    public async Task TheDiagnosticsDoNotSayWhatWasPlanned()
    {
        using var rig = NewRig(n => n == 1 ? Schedules("""
            "label":"blue notebook","then_command":"open the blue notebook","delay_s":600
            """) : Nothing);
        rig.Brain.HandleUserCommand("in ten minutes open the blue notebook");
        await NameCheckTests.Until(() => rig.Tasks.Count == 1, "it is over");
        rig.Brain.ScheduledItemIsDue(Item("blue notebook", "open the blue notebook"), secondsLate: LocalScheduler.StillOnTimeSeconds + 1);
        rig.Brain.ScheduledItemIsDue(Item("blue notebook"), secondsLate: 0);
        rig.Brain.ScheduledItemIsDue(Item("blue notebook", "open the blue notebook"), secondsLate: 0);
        await NameCheckTests.Until(() => rig.Tasks.Count == 2, "it ran");
        var log = rig.State.GetRecentLog();
        Assert.That(log.Count(l => l.Contains("notebook")), Is.GreaterThanOrEqualTo(5));
        Assert.That(log.Select(DiagnosticsReport.RedactLogLine), Has.None.Contains("notebook"));
    }

    /// <summary>They are kept in a file, so only one that is about to go off keeps an update waiting.</summary>
    [Test]
    public void AnUpdateWaitsForWhatIsDueSoon()
    {
        var resting = new KeyboardAbortActivity(JarvisPhase.Sleeping);
        Assert.That(UpdateInstallPolicy.IsIdle(new UpdateActivity(resting)), Is.True);
        Assert.That(UpdateInstallPolicy.IsIdle(new UpdateActivity(resting, HasScheduledItems: true)), Is.False);
    }

    [Test]
    public void TheModelKnowsTheTime()
    {
        Assert.That(OrchestratorHelpers.LocalTimeString(new DateTimeOffset(2026, 12, 19, 7, 5, 0, TimeSpan.FromHours(2))), Is.EqualTo("07:05 UTC+02:00"));
        Assert.That(OrchestratorHelpers.LocalTimeString(new DateTimeOffset(2026, 12, 19, 17, 42, 0, -TimeSpan.FromMinutes(330))), Is.EqualTo("17:42 UTC-05:30"));
    }
}
