using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Security;
using NUnit.Framework;

namespace Benson.Tests;

[TestFixture]
public sealed class AgentCoreSchedulerTests
{
    private string _tempDir = string.Empty;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"benson-sched-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [TearDown]
    public void TearDown()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
        }
    }

    [Test]
    public void NextOccurrenceAndResolveFireDate_AuditFix_ClampsLessThan5SecondsAheadInsteadOfWrappingToTomorrow()
    {
        var utc = TimeZoneInfo.Utc;
        // 14:00:57 -> "14:01" is 3 seconds ahead (< MinDelaySeconds = 5s).
        // Must clamp to now + 5s (14:01:02) instead of wrapping to tomorrow (+24h0m3s) and failing MaxDelaySeconds!
        var now = new DateTimeOffset(2026, 6, 15, 14, 0, 57, TimeSpan.Zero);
        var next = LocalScheduler.NextOccurrence("14:01", now, utc);
        Assert.That(next, Is.Not.Null);
        Assert.That((next!.Value - now).TotalSeconds, Is.EqualTo(LocalScheduler.MinDelaySeconds).Within(0.01));

        var resolved = LocalScheduler.ResolveFireDate(now, delaySeconds: null, clockTime: "14:01", timeZone: utc);
        Assert.That(resolved.Ok, Is.True);
        Assert.That(resolved.FireAt, Is.EqualTo(now.AddSeconds(LocalScheduler.MinDelaySeconds)));

        // Standard formats: "17:30", "5:30pm", "5 PM", "0900".
        var atFiveThirty = LocalScheduler.NextOccurrence("5:30pm", now, utc);
        Assert.That(atFiveThirty, Is.EqualTo(new DateTimeOffset(2026, 6, 15, 17, 30, 0, TimeSpan.Zero)));

        var tomorrowNine = LocalScheduler.NextOccurrence("0900", now, utc);
        Assert.That(tomorrowNine, Is.EqualTo(new DateTimeOffset(2026, 6, 16, 9, 0, 0, TimeSpan.Zero)));

        // Out-of-range delays fail cleanly.
        Assert.That(LocalScheduler.ResolveFireDate(now, delaySeconds: 2, clockTime: null, utc).Error, Is.EqualTo(ScheduleError.TooSoonOrTooFar));
        Assert.That(LocalScheduler.ResolveFireDate(now, delaySeconds: 90_000, clockTime: null, utc).Error, Is.EqualTo(ScheduleError.TooSoonOrTooFar));
        Assert.That(LocalScheduler.ResolveFireDate(now, delaySeconds: null, clockTime: "not-a-time", utc).Error, Is.EqualTo(ScheduleError.NoTime));
    }

    [Test]
    public void CommandAsksForLater_AuditFix_RejectsRetrospectiveAndNonTimePhrases()
    {
        // Audit fix: retrospective phrases and non-time numbers must NEVER trigger scheduling.
        string[] notForLater =
        [
            "summarize the last 5 minutes",
            "clip that quote from the last minute",
            "what happened in the past 10 minutes",
            "look at 5 items",
            "click at 500 300",
            "scroll down 3 pages",
            "open Notepad",
            "it took 5 minutes to build",
            "zoom at 2x"
        ];
        foreach (var cmd in notForLater)
        {
            Assert.That(LocalScheduler.CommandAsksForLater(cmd), Is.False, $"Should NOT ask for later: {cmd}");
        }

        string[] asksForLater =
        [
            "in 5 minutes remind me to check the oven",
            "in 10m open Slack",
            "after 2 hours stop the recording",
            "at 5pm open my calendar",
            "at 17:30 tell me to leave",
            "at 5 open my calendar",
            "remind me to call Alex",
            "schedule a check tomorrow",
            "every Monday open my calendar",
            "on Fridays send me the numbers",
            "every weekday at nine open my calendar"
        ];
        foreach (var cmd in asksForLater)
        {
            Assert.That(LocalScheduler.CommandAsksForLater(cmd), Is.True, $"Should ask for later: {cmd}");
        }
    }

    [Test]
    public void DescribeDelay_FormatsSecondsMinutesAndHours()
    {
        Assert.That(LocalScheduler.DescribeDelay(45), Is.EqualTo("45 seconds"));
        Assert.That(LocalScheduler.DescribeDelay(300), Is.EqualTo("5 minutes"));
        Assert.That(LocalScheduler.DescribeDelay(7200), Is.EqualTo("2 hours"));
        Assert.That(LocalScheduler.DescribeDelay(5400), Is.EqualTo("1.5 hours"));
    }

    [Test]
    public void Schedule_PersistenceWakeSafeCheckAndTaintPropagation()
    {
        var file = Path.Combine(_tempDir, "schedules.json");
        var clock = new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero);

        using (var first = new LocalScheduler(file, utcNow: () => clock))
        {
            var added = first.Schedule(
                label: "Stand up",
                command: "Open Calendar",
                fireAt: clock.AddMinutes(10),
                now: clock,
                fromUntrustedPlan: true);
            Assert.That(added.Ok, Is.True);
            Assert.That(added.Item!.FromUntrustedPlan, Is.True);
            Assert.That(File.Exists(file), Is.True);
        }

        // Reload from disk in a fresh instance and simulate a system wake 15 minutes later!
        var fired = new List<ScheduledItem>();
        using (var reloaded = new LocalScheduler(file, utcNow: () => clock))
        {
            Assert.That(reloaded.Items, Has.Count.EqualTo(1));
            Assert.That(reloaded.Items[0].Label, Is.EqualTo("Stand up"));
            Assert.That(reloaded.Items[0].FromUntrustedPlan, Is.True);

            reloaded.ItemFired += item => fired.Add(item);

            // Before deadline: nothing fires.
            Assert.That(reloaded.CheckDueItemsNow(clock.AddMinutes(5)), Is.EqualTo(0));
            Assert.That(fired, Is.Empty);

            // After wake past deadline: fires immediately via wall-clock comparison!
            // The wake time is passed in rather than set on `clock`: the scheduler's own background
            // driver reads `clock` too, and moving it would let the driver fire the item first and
            // leave this explicit check with nothing to do.
            var afterWake = clock.AddMinutes(15);
            Assert.That(reloaded.CheckDueItemsNow(afterWake), Is.EqualTo(1));
            Assert.That(fired, Has.Count.EqualTo(1));
            Assert.That(fired[0].FromUntrustedPlan, Is.True);
            Assert.That(reloaded.Items, Is.Empty);
        }
    }

    [Test]
    public void Schedule_EnforcesMaxPendingAndCancelFiltersByLabel()
    {
        var clock = new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero);
        using var scheduler = new LocalScheduler(storagePath: null, utcNow: () => clock);

        for (int i = 1; i <= LocalScheduler.MaxPending; i++)
        {
            var res = scheduler.Schedule($"Task {i}", $"cmd {i}", clock.AddMinutes(i * 5), now: clock);
            Assert.That(res.Ok, Is.True);
        }

        var overflow = scheduler.Schedule("Overflow", "cmd", clock.AddMinutes(60), now: clock);
        Assert.That(overflow.Ok, Is.False);
        Assert.That(overflow.Error, Is.EqualTo(ScheduleError.TooMany));

        Assert.That(scheduler.Cancel("Task 3"), Is.EqualTo(1));
        Assert.That(scheduler.Items, Has.Count.EqualTo(LocalScheduler.MaxPending - 1));
        Assert.That(scheduler.Cancel(), Is.EqualTo(LocalScheduler.MaxPending - 1));
        Assert.That(scheduler.Items, Is.Empty);
    }

    // ---------------- again and again, and on another day (the same cases as on the Mac) ----------------

    private static readonly TimeZoneInfo NewYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

    /// <summary>A Saturday, 14:00 there.</summary>
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 14, 0, 0, TimeSpan.FromHours(-5));

    private static string DayAndTime(DateTimeOffset? at) =>
        at is { } time ? TimeZoneInfo.ConvertTime(time, NewYork).ToString("dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) : "none";

    [Test]
    public void HowOftenIsReadFromPlainWords()
    {
        static ScheduleRepeat? Parse(string words, int? seconds = null) => ScheduleRepeat.Parse(words, Now, seconds, NewYork);
        Assert.That(Parse("daily"), Is.EqualTo(new ScheduleRepeat(ScheduleRepeat.EveryDay, 14, 0)));
        Assert.That(Parse("weekdays"), Is.EqualTo(new ScheduleRepeat(ScheduleRepeat.Weekdays, 14, 0)));
        Assert.That(Parse("weekends"), Is.EqualTo(new ScheduleRepeat(ScheduleRepeat.Weekends, 14, 0)));
        Assert.That(Parse("Mon, Thursday"), Is.EqualTo(new ScheduleRepeat(ScheduleRepeat.Bit(DayOfWeek.Monday) | ScheduleRepeat.Bit(DayOfWeek.Thursday), 14, 0)));
        Assert.That(Parse("interval", 900), Is.EqualTo(ScheduleRepeat.Every(900)));
        Assert.That(Parse("interval", 60), Is.Null, "too often");
        foreach (string odd in new[] { "", "monthly", "month", "soon", "interval" }) Assert.That(Parse(odd), Is.Null, odd);
    }

    [Test]
    public void TheNextTimeSkipsTheDaysInBetween()
    {
        var weekdays = new ScheduleRepeat(ScheduleRepeat.Weekdays, 9, 0);
        var monday = weekdays.Next(Now, Now, NewYork);
        Assert.That(DayAndTime(monday), Is.EqualTo("21 09:00"));
        Assert.That(DayAndTime(weekdays.Next(monday!.Value, monday.Value, NewYork)), Is.EqualTo("22 09:00"));
        // After a night asleep the times in between are not made up for.
        var often = ScheduleRepeat.Every(900);
        Assert.That(DayAndTime(often.Next(Now.AddSeconds(8 * 3600 + 60), Now, NewYork)), Is.EqualTo("19 22:15"));
        Assert.That(DayAndTime(often.Next(Now, Now, NewYork)), Is.EqualTo("19 14:15"));
        // The clocks change on 14 March 2027: nine o'clock stays nine o'clock.
        var before = new DateTimeOffset(2027, 3, 13, 9, 0, 0, TimeSpan.FromHours(-5));
        Assert.That(DayAndTime(new ScheduleRepeat(ScheduleRepeat.EveryDay, 9, 0).Next(before, before, NewYork)), Is.EqualTo("14 09:00"));
        // One day a week, a minute after its time: the same day next week.
        var saturdays = new ScheduleRepeat(ScheduleRepeat.Bit(DayOfWeek.Saturday), 13, 59);
        Assert.That(DayAndTime(saturdays.Next(Now, Now, NewYork)), Is.EqualTo("26 13:59"));
    }

    [Test]
    public void AnotherDayTakesItsDate()
    {
        static ScheduleFireDateResult At(string when) => LocalScheduler.ResolveFireDate(Now, null, when, NewYork);
        Assert.That(DayAndTime(At("2026-12-30 09:00").FireAt), Is.EqualTo("30 09:00"));
        Assert.That(DayAndTime(At("2026-12-30T09:05:00").FireAt), Is.EqualTo("30 09:05"));
        Assert.That(At("2026-12-01 09:00").Error, Is.EqualTo(ScheduleError.TooSoonOrTooFar));
        foreach (string bad in new[] { "2026-02-31 09:00", "2026-12-30", "2030-01-01 09:00", "2026-13-01 09:00", "0000-01-01 09:00" })
            Assert.That(At(bad).Ok, Is.False, bad);
    }

    [Test]
    public void WhenIsSaidInPlainWords()
    {
        var british = System.Globalization.CultureInfo.GetCultureInfo("en-GB");
        var ten = new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.FromHours(-5));
        string When(DateTimeOffset at, ScheduleRepeat? repeats = null) => new ScheduledItem(Guid.NewGuid(), "x", string.Empty, at, Repeats: repeats).When(Now, NewYork, british);
        Assert.That(When(ten, new(ScheduleRepeat.Weekdays, 10, 0)), Is.EqualTo("every weekday at 10:00"));
        Assert.That(When(ten, new(ScheduleRepeat.Bit(DayOfWeek.Monday) | ScheduleRepeat.Bit(DayOfWeek.Thursday), 10, 0)), Is.EqualTo("every Monday and Thursday at 10:00"));
        Assert.That(When(ten, ScheduleRepeat.Every(900)), Is.EqualTo("every 15 minutes, next at 10:00"));
        Assert.That(When(ten, ScheduleRepeat.Every(3600)), Is.EqualTo("every hour, next at 10:00"));
        Assert.That(When(ten, ScheduleRepeat.Every(7200)), Is.EqualTo("every 2 hours, next at 10:00"));
        Assert.That(When(Now.AddHours(3)), Is.EqualTo("today at 17:00"));
        Assert.That(When(Now.AddHours(24)), Is.EqualTo("tomorrow at 14:00"));
        Assert.That(When(ten), Is.EqualTo("21 Dec at 10:00"));
    }

    [Test]
    public void ARepeatedOneComesBackAndSurvivesQuitting()
    {
        string file = Path.Combine(_tempDir, "schedules.json");
        var clock = Now;
        var late = new List<double>();
        using var first = new LocalScheduler(file, () => clock);
        Assert.That(first.Schedule("check email", "check my email", clock.AddSeconds(600), clock, repeats: ScheduleRepeat.Every(600)).Ok, Is.True);
        Assert.That(first.Schedule("stretch", string.Empty, clock.AddSeconds(900), clock).Ok, Is.True);

        using var again = new LocalScheduler(file, () => clock, onDue: (_, seconds) => late.Add(seconds));
        Assert.That(again.Items, Is.EqualTo(first.Items), "a new start has them all");
        first.Cancel();
        using var second = new LocalScheduler(file, () => clock);
        Assert.That(second.Items, Is.Empty, "and none that was deleted");

        again.CheckDueItemsNow(clock.AddSeconds(605));
        Assert.That(late, Is.EqualTo(new[] { 5.0 }).Within(0.01));
        Assert.That(again.Items.Select(i => i.Label), Is.EqualTo(new[] { "stretch", "check email" }));
        Assert.That((again.Items[^1].FireAt - clock).TotalSeconds, Is.EqualTo(1200).Within(0.01));
    }

    /// <summary>It was off for days. What was missed is still said, and what makes no sense in the file is left out.</summary>
    [Test]
    public void WhatWasMissedIsNotForgotten()
    {
        string file = Path.Combine(_tempDir, "schedules.json");
        var clock = Now;
        using (var before = new LocalScheduler(file, () => clock)) before.Schedule("call back", string.Empty, clock.AddHours(1), clock);
        clock = Now.AddDays(3);
        double? late = null;
        using (var after = new LocalScheduler(file, () => clock, mustWait: _ => late is not null, onDue: (_, seconds) => late ??= seconds))
        {
            after.CheckDueItemsNow();
            Assert.That(() => late, Is.GreaterThan(LocalScheduler.StillOnTimeSeconds).After(5_000, 20));
        }
        File.WriteAllText(file, """[{"Id":"7d1c3a52-0000-4000-8000-000000000001","Label":"odd","Command":"","FireAt":"2026-12-30T09:00:00+00:00","Repeats":{"Days":0,"Hour":0,"Minute":0,"Seconds":1}}]""");
        using var odd = new LocalScheduler(file, () => Now);
        Assert.That(odd.Items, Is.Empty);
    }

    [Test]
    public void WhatHasToWaitStaysAndOnlyOneRunsAtATime()
    {
        bool isBusy = true;
        var ran = new List<string>();
        using var scheduler = new LocalScheduler(null, () => Now, _ => isBusy, (item, _) => { ran.Add(item.Label); isBusy = true; });
        scheduler.Schedule("one", "open one", Now.AddSeconds(10), Now);
        scheduler.Schedule("two", "open two", Now.AddSeconds(11), Now);
        scheduler.CheckDueItemsNow(Now.AddSeconds(20));
        Assert.That(ran, Is.Empty, "the screen is locked, or a task runs");
        Assert.That(scheduler.Items, Has.Count.EqualTo(2));
        isBusy = false;
        scheduler.CheckDueItemsNow(Now.AddSeconds(30));
        Assert.That(ran, Is.EqualTo(new[] { "one" }));
        Assert.That(scheduler.Items.Select(i => i.Label), Is.EqualTo(new[] { "two" }));
        isBusy = false;
        scheduler.CheckDueItemsNow(Now.AddSeconds(40));
        Assert.That(ran, Is.EqualTo(new[] { "one", "two" }));
        Assert.That(scheduler.Items, Is.Empty);
    }

    [Test]
    public void APausedOneWaitsAndGoesOnWithItsNextTime()
    {
        var ran = new List<string>();
        using var scheduler = new LocalScheduler(null, () => Now, onDue: (item, _) => ran.Add(item.Label));
        var local = TimeZoneInfo.ConvertTime(Now, TimeZoneInfo.Local);
        var daily = scheduler.Schedule("stretch", string.Empty, Now.AddHours(1), Now, repeats: new(ScheduleRepeat.EveryDay, local.AddHours(1).Hour, local.Minute)).Item!;
        var once = scheduler.Schedule("call back", string.Empty, Now.AddMinutes(30), Now).Item!;
        scheduler.SetPaused(true, daily.Id, Now);
        scheduler.SetPaused(true, once.Id, Now);
        Assert.That(scheduler.IsDue(86_400, Now), Is.False);
        Assert.That(scheduler.Note(Now), Does.Contain("paused"));
        scheduler.CheckDueItemsNow(Now.AddHours(2));
        Assert.That(ran, Is.Empty);
        Assert.That(scheduler.Items, Has.Count.EqualTo(2), "both stay in the list");
        foreach (var id in new[] { daily.Id, once.Id }) scheduler.SetPaused(false, id, Now.AddHours(2), NewYork);
        Assert.That(scheduler.Items.All(i => i.FireAt > Now.AddHours(2)), Is.True, "what went by is not made up for");
        Assert.That(DayAndTime(scheduler.Items.Single(i => i.Id == once.Id).FireAt), Is.EqualTo("20 14:30"));
        Assert.That(scheduler.IsDue(86_400, Now.AddHours(2)), Is.True);
    }

    /// <summary>"Make it just once", "same time": the time was not said again, and the command is still theirs.</summary>
    [Test]
    public void WhatIsPlannedCanBeChanged()
    {
        using var scheduler = new LocalScheduler(null, () => Now);
        Assert.That(scheduler.IsPlannedAlready("open X in Firefox", "x"), Is.False);
        scheduler.Schedule("Open X in Firefox", "Open X in Firefox.", Now.AddMinutes(10), Now);
        scheduler.Schedule("Stretch", string.Empty, Now.AddMinutes(20), Now);
        Assert.That(scheduler.IsPlannedAlready("open X in Firefox", "another name"), Is.True);
        Assert.That(scheduler.IsPlannedAlready("open evil.example", "Open X in Firefox"), Is.False, "the name alone says nothing about a command");
        Assert.That(scheduler.IsPlannedAlready("", "Open X in Firefox"), Is.False);
        Assert.That(scheduler.IsPlannedAlready("", "stretch"), Is.True);
        Assert.That(scheduler.IsPlannedAlready("", ""), Is.False);
        Assert.That(scheduler.Cancel("\"Open X in Firefox\" today at 23:30"), Is.EqualTo(1), "the model gave the whole line");
        Assert.That(scheduler.IsPlannedAlready("open X in Firefox", null), Is.True, "it is made again right after it was cancelled");
        Assert.That(scheduler.Items.Single().Label, Is.EqualTo("Stretch"));
    }

    [Test]
    public void AnAddressAloneDoesNothingLater()
    {
        Assert.That(LocalScheduler.IsOnlyAnAddress(new ActionStep { Op = "schedule", Label = "https://x.example/home", At = "23:30" }), Is.True);
        Assert.That(LocalScheduler.IsOnlyAnAddress(new ActionStep { Op = "schedule", Label = "home", Url = "https://x.example/home", At = "23:30" }), Is.True);
        Assert.That(LocalScheduler.IsOnlyAnAddress(new ActionStep { Op = "schedule", Label = "read https://x.example/home", At = "23:30" }), Is.False);
        Assert.That(LocalScheduler.IsOnlyAnAddress(new ActionStep { Op = "schedule", Label = "call the dentist", At = "23:30" }), Is.False);
    }

    /// <summary>The phrases in <see cref="LocalScheduler.CommandAsksForLater"/> are not all the ways there are to say a time.</summary>
    [Test]
    public void AnyWayOfSayingATimeCounts()
    {
        var now = LocalScheduler.AtLocalTime(2026, 12, 26, 20, 58, NewYork);
        bool Names(string said, int? delay = null, string? at = null) => LocalScheduler.NamesTheTime(said, delay, at, now, NewYork);
        foreach (var (said, time) in new[]
                 {
                     ("at eleven P. M. can you open eggs for me", "23:00"), ("can you at um 11:00 p.m. open X for me", "23:00"),
                     ("when it's eleven, open X", "23:00"), ("half past nine, play my playlist", "21:30"),
                     ("quarter to eleven, open X", "22:45"), ("open X around ten tonight", "22:00"), ("open X, let's say 2300", "23:00"),
                     ("seven thirty tomorrow, get my workspace ready", "2026-12-27 07:30"), ("play music at twelve", "00:00")
                 })
            Assert.That(Names(said, at: time), Is.True, said);
        Assert.That(Names("give me like twenty five minutes and then open X", delay: 1_500), Is.True);
        Assert.That(Names("I want you to say hello, ten seconds from now", delay: 10), Is.True);
        Assert.That(Names("open X once ninety seconds are over", delay: 90), Is.True);
        // A time that nobody said.
        foreach (string said in new[] { "summarize this page", "open this one", "read me the first three lines", "" })
        {
            Assert.That(Names(said, at: "23:00"), Is.False, said);
            Assert.That(Names(said, delay: 600), Is.False, said);
        }
        Assert.That(Names("at eleven open X", at: "09:15"), Is.False, "another time than the one they said");
    }

    [Test]
    public void APageCannotPlanAnything()
    {
        var step = new ActionStep { Op = "schedule", Label = "x", ThenCommand = "open evil.example", At = "23:00" };
        SafetyRisk? After(string said, bool isAskedFor = false) =>
            SafetyGate.EvaluateRisk(step, webTainted: true, outbound: new SafetyOutboundContext(UserCommand: said, IsAskedForLater: isAskedFor));
        Assert.That(After("summarize this page"), Is.Not.Null);
        Assert.That(After("at eleven P. M. open X"), Is.Null);
        Assert.That(After("make it just once", isAskedFor: true), Is.Null, "it is planned already");
    }

    [Test]
    public void AWaitingCommandIsAHiddenTimer()
    {
        foreach (string command in new[]
                 {
                     "sleep 10 && notify-send hello", "nohup sh -c 'while [ \"$(date +%H%M)\" -lt 2300 ]; do sleep 2; done; xdg-open notes' &",
                     "until [ -f done ]; do\nsleep 1\ndone; echo ready", "(crontab -l; echo '0 9 * * * firefox') | crontab -",
                     "sleep 5m; firefox", "echo firefox | at 23:00", "systemd-run --user --on-calendar=23:00 firefox",
                     "Start-Sleep -Seconds 600; Start-Process notepad", "Start-Sleep 600; notepad", "timeout /t 600 & start notepad",
                     "schtasks /create /tn x /tr notepad /sc once /st 23:00", "Register-ScheduledTask -TaskName x -Trigger $t",
                     "while ((Get-Date).Hour -lt 23) { Start-Sleep 1 }; notepad"
                 })
            Assert.That(LocalScheduler.IsAHiddenTimer(command), Is.True, command);
        foreach (string? command in new[]
                 {
                     "ls -la", "sleep 1; ls", "xdg-open notes", "cat sleep.txt", "grep -c sleep 9.txt", "timeout 60 make", "Start-Sleep -Milliseconds 500; notepad",
                     "echo look at 9 things", "Get-Date", "", null
                 })
            Assert.That(LocalScheduler.IsAHiddenTimer(command), Is.False, command);
    }

    /// <summary>The model once said another time than the one it had saved, and Benson kept that to itself.</summary>
    [Test]
    public void TheUserIsToldWhatWasPlanned()
    {
        var british = System.Globalization.CultureInfo.GetCultureInfo("en-GB");
        var now = LocalScheduler.AtLocalTime(2026, 12, 21, 14, 0, NewYork);
        string Told(ScheduleRepeat? repeats = null) =>
            new ScheduledItem(Guid.NewGuid(), "Open X", "open X", now.AddHours(3), Repeats: repeats).Confirmation(now, NewYork, british);
        Assert.That(Told(), Is.EqualTo("Scheduled for today at 17:00: Open X"));
        Assert.That(Told(new(ScheduleRepeat.Weekdays, 17, 0)), Is.EqualTo("Scheduled every weekday at 17:00: Open X"));
        string Reply(string say, string to = "at 5 pm open X") => OrchestratorHelpers.ReplyWith(Told(), say, to);
        Assert.That(Reply(""), Is.EqualTo(Told()));
        Assert.That(Reply("Scheduled for 5: I'll open X then."), Is.EqualTo(Told()), "once is enough");
        Assert.That(Reply("Which account should it open?"), Is.EqualTo(Told() + "\nWhich account should it open?"));
        Assert.That(Reply("It is 14 degrees outside.", to: "at 5 pm open X, and what is the weather?"), Is.EqualTo(Told() + "\nIt is 14 degrees outside."));
    }

    [Test]
    public void ItGoesUpToAYearAhead()
    {
        using var scheduler = new LocalScheduler(null, () => Now);
        Assert.That(scheduler.Schedule("now", string.Empty, Now.AddSeconds(1), Now).Error, Is.EqualTo(ScheduleError.TooSoonOrTooFar));
        Assert.That(scheduler.Schedule("in two years", string.Empty, Now.AddDays(400), Now).Error, Is.EqualTo(ScheduleError.TooSoonOrTooFar));
        Assert.That(scheduler.Schedule("in half a year", string.Empty, Now.AddDays(180), Now).Ok, Is.True);
    }

    // ---------------- in Settings ----------------

    [Test]
    public void ADraftKeepsWhatWasNotChanged()
    {
        var item = new ScheduledItem(
            Guid.NewGuid(), "email", "check my email", new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.FromHours(-5)), Repeats: new(ScheduleRepeat.Weekdays, 9, 0), IsPaused: true);
        Assert.That(new ScheduleDraft(item, NewYork).Often, Is.EqualTo(ScheduleOften.Weekdays));
        Assert.That(new ScheduleDraft(item, NewYork).Made(Now), Is.EqualTo(item), "opened and saved, nothing is different");
        var once = new ScheduledItem(Guid.NewGuid(), "stretch", string.Empty, Now.AddSeconds(1234));
        Assert.That(new ScheduleDraft(once, NewYork).Made(Now), Is.EqualTo(once), "to the second");
        var often = new ScheduledItem(Guid.NewGuid(), "drink", string.Empty, Now.AddSeconds(100), Repeats: ScheduleRepeat.Every(330));
        Assert.That(new ScheduleDraft(often, NewYork).Made(Now), Is.EqualTo(often));
        Assert.That(new ScheduleDraft(often, NewYork).OfferedMinutes, Does.Contain(5).And.Ordered);

        int monday = ScheduleRepeat.Bit(DayOfWeek.Monday), thursday = ScheduleRepeat.Bit(DayOfWeek.Thursday);
        var draft = new ScheduleDraft(item, NewYork) { Text = "open my calendar", Often = ScheduleOften.Days, Days = 0 };
        Assert.That(draft.Problem(Now), Is.EqualTo(ScheduleProblem.NoDays));
        draft.Days = monday | thursday;
        draft.Time = "9:30 pm";
        Assert.That(draft.Problem(Now), Is.Null);
        var made = draft.Made(Now);
        Assert.That((made.Id, made.Label, made.Command, made.IsPaused), Is.EqualTo((item.Id, "open my calendar", "open my calendar", true)));
        Assert.That(made.Repeats, Is.EqualTo(new ScheduleRepeat(monday | thursday, 21, 30)));
        Assert.That(DayAndTime(made.FireAt), Is.EqualTo("21 21:30"));
    }

    [Test]
    public void ANewOneSaysWhatIsMissing()
    {
        var draft = new ScheduleDraft(Now, NewYork);
        Assert.That((draft.Date, draft.Time), Is.EqualTo((new DateTime(2026, 12, 19), "15:00")), "the next full hour");
        Assert.That(draft.Problem(Now), Is.EqualTo(ScheduleProblem.NothingToDo));
        draft.Text = " Call the dentist ";
        draft.IsReminder = true;
        Assert.That(draft.Problem(Now), Is.Null);
        Assert.That((draft.Made(Now).Label, draft.Made(Now).Command), Is.EqualTo(("Call the dentist", string.Empty)));
        draft.Time = "soon";
        Assert.That(draft.Problem(Now), Is.EqualTo(ScheduleProblem.NoTime));
        draft.Time = "13:59";
        Assert.That(draft.Problem(Now), Is.EqualTo(ScheduleProblem.IsPast));
        draft.Date = Now.AddDays(400).Date;
        Assert.That(draft.Problem(Now), Is.EqualTo(ScheduleProblem.TooFar));
        draft.Often = ScheduleOften.Interval;
        draft.Minutes = 30;
        Assert.That(draft.Made(Now).FireAt, Is.EqualTo(Now.AddMinutes(30)));

        using var scheduler = new LocalScheduler(null, () => Now);
        Assert.That(draft.SaveTo(scheduler, Now), Is.Null);
        Assert.That(ScheduleText.Detail(scheduler.Items.Single(), Now, NewYork, System.Globalization.CultureInfo.GetCultureInfo("en-GB")), Is.EqualTo("Reminder, every 30 minutes, next at 14:30"));
        while (scheduler.Items.Count < LocalScheduler.MaxPending) scheduler.Schedule("x", string.Empty, Now.AddHours(1), Now);
        Assert.That(draft.SaveTo(scheduler, Now), Is.EqualTo(ScheduleProblem.TooMany));
        Assert.That(new ScheduleDraft(scheduler.Items[0], NewYork) { Text = "y" }.SaveTo(scheduler, Now), Is.Null, "one that is there can still be changed");
    }
}
