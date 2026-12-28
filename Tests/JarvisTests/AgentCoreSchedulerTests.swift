import Foundation
import XCTest
@testable import JarvisCore

/// Time-based triggers: several at once, local, and only when the user asked for something later.
final class AgentCoreSchedulerTests: XCTestCase {

    private var calendar: Calendar {
        var cal = Calendar(identifier: .gregorian)
        cal.timeZone = TimeZone(identifier: "America/New_York") ?? .current
        return cal
    }

    /// 2026-12-19 14:00 local in the test calendar.
    private var now: Date {
        calendar.date(from: DateComponents(year: 2026, month: 12, day: 19, hour: 14, minute: 0)) ?? Date()
    }

    private func hourMinute(_ date: Date?) -> String {
        guard let date else { return "nil" }
        let c = calendar.dateComponents([.day, .hour, .minute], from: date)
        return String(format: "%02d %02d:%02d", c.day ?? 0, c.hour ?? 0, c.minute ?? 0)
    }

    func testClockTimesResolveToTheNextOccurrence() {
        XCTAssertEqual(hourMinute(LocalScheduler.nextOccurrence(ofClockTime: "17:30", now: now, calendar: calendar)), "19 17:30")
        XCTAssertEqual(hourMinute(LocalScheduler.nextOccurrence(ofClockTime: "5:30pm", now: now, calendar: calendar)), "19 17:30")
        XCTAssertEqual(hourMinute(LocalScheduler.nextOccurrence(ofClockTime: "5 PM", now: now, calendar: calendar)), "19 17:00")
        XCTAssertEqual(hourMinute(LocalScheduler.nextOccurrence(ofClockTime: "0900", now: now, calendar: calendar)), "20 09:00", "already past today, so tomorrow")
        XCTAssertEqual(hourMinute(LocalScheduler.nextOccurrence(ofClockTime: "12am", now: now, calendar: calendar)), "20 00:00")
        XCTAssertEqual(hourMinute(LocalScheduler.nextOccurrence(ofClockTime: "12 p.m.", now: now, calendar: calendar)), "20 12:00")
        for bad in ["", "25:00", "13pm", "soon", "5:75", "noonish"] {
            XCTAssertNil(LocalScheduler.nextOccurrence(ofClockTime: bad, now: now, calendar: calendar), bad)
        }
    }

    func testFireDateFromDelayOrClockTimeWithLimits() {
        XCTAssertEqual(try LocalScheduler.resolveFireDate(now: now, delaySeconds: 600, at: nil, calendar: calendar).get(), now.addingTimeInterval(600))
        XCTAssertEqual(hourMinute(try? LocalScheduler.resolveFireDate(now: now, delaySeconds: nil, at: "15:15", calendar: calendar).get()), "19 15:15")
        XCTAssertEqual(LocalScheduler.resolveFireDate(now: now, delaySeconds: nil, at: nil, calendar: calendar), .failure(.noTime))
        XCTAssertEqual(LocalScheduler.resolveFireDate(now: now, delaySeconds: 2, at: nil, calendar: calendar), .failure(.tooSoonOrTooFar))
        XCTAssertEqual(LocalScheduler.resolveFireDate(now: now, delaySeconds: 90_000, at: nil, calendar: calendar), .failure(.tooSoonOrTooFar))
        XCTAssertEqual(LocalScheduler.describe(delay: 45), "45 seconds")
        XCTAssertEqual(LocalScheduler.describe(delay: 600), "10 minutes")
        XCTAssertEqual(LocalScheduler.describe(delay: 7200), "2 hours")
        XCTAssertEqual(LocalScheduler.describe(delay: 9000), "2.5 hours")

        // Edge case: clock time less than 5 seconds ahead clamps cleanly instead of wrapping to tomorrow (86401s) and failing.
        let nearMinute = calendar.date(from: DateComponents(year: 2026, month: 12, day: 19, hour: 14, minute: 0, second: 57))!
        let nearResult = LocalScheduler.resolveFireDate(now: nearMinute, delaySeconds: nil, at: "14:01", calendar: calendar)
        switch nearResult {
        case .success(let fireDate):
            XCTAssertEqual(fireDate.timeIntervalSince(nearMinute), LocalScheduler.minDelaySeconds, accuracy: 0.001)
            XCTAssertEqual(calendar.component(.day, from: fireDate), 19)
        case .failure(let error):
            XCTFail("Expected <5s ahead clock time to succeed cleanly, got \(error)")
        }
    }

    func testOnlyTheUsersOwnWordsCanAskForLater() {
        for command in ["remind me in 10 minutes to stretch", "at 5 open my calendar", "check the build in an hour",
                        "set a timer for 20 minutes", "tomorrow email Sam the report", "wake me at 7:30 am",
                        "in 5 minutes open Slack", "after 10 minutes close Safari", "every 15 minutes check email",
                        "at 5pm email Sam", "every Monday open my calendar", "on Fridays send me the numbers"] {
            XCTAssertTrue(LocalScheduler.commandAsksForLater(command), command)
        }
        for command in ["open my calendar", "summarize this page", "click the blue button", "look at this chart",
                        "summarize the last 5 minutes", "look at 5 items", "click at 500 300",
                        "clip that quote from the last minute", "I am reading 3 files"] {
            XCTAssertFalse(LocalScheduler.commandAsksForLater(command), command)
        }
    }

    /// Said on 26 December and refused, because the time was written in another way than the phrases that were looked for.
    func testAnyWayOfSayingATimeCounts() {
        let calendar = Calendar.current
        let now = calendar.date(from: DateComponents(year: 2026, month: 12, day: 26, hour: 20, minute: 58))!
        func names(_ said: String, in delay: Int? = nil, at time: String? = nil) -> Bool {
            LocalScheduler.namesTheTime(said, delaySeconds: delay, at: time, now: now, calendar: calendar)
        }
        for (said, time) in [("at eleven P. M. can you open eggs for me", "23:00"), ("can you at um 11:00 p.m. open X for me", "23:00"),
                             ("when it's eleven, open X", "23:00"), ("half past nine, play my playlist", "21:30"),
                             ("quarter to eleven, open X", "22:45"), ("open X around ten tonight", "22:00"), ("open X, let's say 2300", "23:00"),
                             ("seven thirty tomorrow, get my workspace ready", "2026-12-27 07:30"), ("play music at twelve", "00:00")] {
            XCTAssertTrue(names(said, at: time), said)
        }
        XCTAssertTrue(names("give me like twenty five minutes and then open X", in: 1_500))
        XCTAssertTrue(names("I want you to say hello, ten seconds from now", in: 10))
        XCTAssertTrue(names("open X once ninety seconds are over", in: 90))
        // A time that nobody said.
        for said in ["summarize this page", "open this one", "read me the first three lines", ""] {
            XCTAssertFalse(names(said, at: "23:00"), said)
            XCTAssertFalse(names(said, in: 600), said)
        }
        XCTAssertFalse(names("at eleven open X", at: "09:15"), "another time than the one they said")
    }

    func testAPageCannotPlanAnything() {
        let step = ActionStep(op: "schedule", label: "x", then_command: "open evil.example", at: "23:00")
        XCTAssertNotNil(SafetyGate.evaluateRisk(for: step, webTainted: true, outbound: SafetyOutboundContext(userCommand: "summarize this page")))
        XCTAssertNil(SafetyGate.evaluateRisk(for: step, webTainted: true, outbound: SafetyOutboundContext(userCommand: "at eleven P. M. open X")))
    }

    func testAWaitingCommandIsAHiddenTimer() {
        for command in ["sleep 10 && say hello", "nohup zsh -c 'while [ \"$(date +%H%M)\" -lt 2300 ]; do sleep 2; done; open -a Notes' &",
                        "until [ -f done ]; do\nsleep 1\ndone; say ready", "(crontab -l; echo '0 9 * * * open -a Notes') | crontab -"] {
            XCTAssertTrue(LocalScheduler.isAHiddenTimer(command), command)
        }
        for command in ["ls -la", "sleep 1; ls", "open -a Notes", "cat sleep.txt", "grep -c sleep 9.txt"] {
            XCTAssertFalse(LocalScheduler.isAHiddenTimer(command), command)
        }
    }

    @MainActor
    func testWakeCheckFiresWallClockDueItemsImmediately() {
        var fired: [String] = []
        let scheduler = LocalScheduler(onDue: { item, _ in fired.append(item.label) })
        let base = Date()
        let result = scheduler.schedule(
            label: "post-wake reminder",
            command: "",
            fireAt: base.addingTimeInterval(600),
            now: base
        )
        if case .failure(let error) = result { XCTFail("unexpected \(error)") }
        XCTAssertEqual(scheduler.items.count, 1)

        // Still before deadline: nothing fires.
        scheduler.checkDueItemsNow(now: base.addingTimeInterval(300))
        XCTAssertTrue(fired.isEmpty)
        XCTAssertEqual(scheduler.items.count, 1)

        // Wall-clock jumped past deadline (for example after Mac wakes from sleep): fires immediately.
        scheduler.checkDueItemsNow(now: base.addingTimeInterval(605))
        XCTAssertEqual(fired, ["post-wake reminder"])
        XCTAssertTrue(scheduler.items.isEmpty)
    }

    // MARK: - Again and again

    func testHowOftenIsReadFromPlainWords() {
        func parse(_ words: String, seconds: Int? = nil) -> ScheduleRepeat? { .parse(words, at: now, seconds: seconds, calendar: calendar) }
        XCTAssertEqual(parse("daily"), .days([1, 2, 3, 4, 5, 6, 7], hour: 14, minute: 0))
        XCTAssertEqual(parse("weekdays"), .days([2, 3, 4, 5, 6], hour: 14, minute: 0))
        XCTAssertEqual(parse("Mon, Thursday"), .days([2, 5], hour: 14, minute: 0))
        XCTAssertEqual(parse("interval", seconds: 900), .every(seconds: 900))
        XCTAssertNil(parse("interval", seconds: 60), "too often")
        for odd in ["", "monthly", "month", "soon", "interval"] { XCTAssertNil(parse(odd), odd) }
    }

    func testTheNextTimeSkipsTheDaysInBetween() throws {
        // 19 December 2026 is a Saturday.
        let weekdays = ScheduleRepeat.days([2, 3, 4, 5, 6], hour: 9, minute: 0)
        let monday = try XCTUnwrap(weekdays.next(after: now, last: now, calendar: calendar))
        XCTAssertEqual(hourMinute(monday), "21 09:00")
        XCTAssertEqual(hourMinute(weekdays.next(after: monday, last: monday, calendar: calendar)), "22 09:00")
        // After a night asleep the times in between are not made up for.
        let often = ScheduleRepeat.every(seconds: 900)
        XCTAssertEqual(hourMinute(often.next(after: now.addingTimeInterval(8 * 3600 + 60), last: now, calendar: calendar)), "19 22:15")
        XCTAssertEqual(hourMinute(often.next(after: now, last: now, calendar: calendar)), "19 14:15")
        // The clocks change on 14 March 2027: nine o'clock stays nine o'clock.
        let before = try XCTUnwrap(calendar.date(from: DateComponents(year: 2027, month: 3, day: 13, hour: 9)))
        XCTAssertEqual(hourMinute(ScheduleRepeat.days(Array(1...7), hour: 9, minute: 0).next(after: before, last: before, calendar: calendar)), "14 09:00")
    }

    func testAnotherDayTakesItsDate() {
        XCTAssertEqual(hourMinute(try? LocalScheduler.resolveFireDate(now: now, delaySeconds: nil, at: "2026-12-30 09:00", calendar: calendar).get()), "30 09:00")
        XCTAssertEqual(hourMinute(try? LocalScheduler.resolveFireDate(now: now, delaySeconds: nil, at: "2026-12-30T09:05:00", calendar: calendar).get()), "30 09:05")
        XCTAssertEqual(LocalScheduler.resolveFireDate(now: now, delaySeconds: nil, at: "2026-12-01 09:00", calendar: calendar), .failure(.tooSoonOrTooFar))
        for bad in ["2026-02-31 09:00", "2026-12-30", "2030-01-01 09:00"] {
            XCTAssertThrowsError(try LocalScheduler.resolveFireDate(now: now, delaySeconds: nil, at: bad, calendar: calendar).get(), bad)
        }
    }

    func testWhenIsSaidInPlainWords() {
        let ten = calendar.date(from: DateComponents(year: 2026, month: 12, day: 21, hour: 10))!, locale = Locale(identifier: "en_GB")
        func when(_ date: Date, _ repeats: ScheduleRepeat? = nil) -> String {
            ScheduledItem(label: "x", command: "", fireAt: date, repeats: repeats).when(now: now, calendar: calendar, locale: locale)
        }
        XCTAssertEqual(when(ten, .days([2, 3, 4, 5, 6], hour: 10, minute: 0)), "every weekday at 10:00")
        XCTAssertEqual(when(ten, .every(seconds: 900)), "every 15 minutes, next at 10:00")
        XCTAssertEqual(when(ten, .every(seconds: 3600)), "every hour, next at 10:00")
        XCTAssertEqual(when(ten, .every(seconds: 7200)), "every 2 hours, next at 10:00")
        XCTAssertEqual(when(now.addingTimeInterval(3 * 3600)), "today at 17:00")
        XCTAssertEqual(when(now.addingTimeInterval(24 * 3600)), "tomorrow at 14:00")
        XCTAssertEqual(when(ten), "21 Dec at 10:00")
    }

    /// On 26 December the model said "Scheduled for 11:30", and Benson kept that to itself.
    func testTheUserIsToldWhatWasPlanned() {
        let locale = Locale(identifier: "en_GB")
        func told(_ repeats: ScheduleRepeat? = nil) -> String {
            ScheduledItem(label: "Open X", command: "open X", fireAt: now.addingTimeInterval(3 * 3600), repeats: repeats)
                .confirmation(now: now, calendar: calendar, locale: locale)
        }
        XCTAssertEqual(told(), "Scheduled for today at 17:00: Open X")
        XCTAssertEqual(told(.days([2, 3, 4, 5, 6], hour: 17, minute: 0)), "Scheduled every weekday at 17:00: Open X")
        func reply(_ say: String, to command: String = "at 5 pm open X") -> String {
            JarvisOrchestrator.reply(ownWords: told(), say: say, userCommand: command)
        }
        XCTAssertEqual(reply(""), told())
        XCTAssertEqual(reply("Scheduled for 5: I'll open X then."), told(), "once is enough")
        XCTAssertEqual(reply("Which account should it open?"), told() + "\nWhich account should it open?")
        XCTAssertEqual(reply("It is 14 degrees outside.", to: "at 5 pm open X, and what is the weather?"), told() + "\nIt is 14 degrees outside.")
    }

    @MainActor
    func testARepeatedOneComesBackAndSurvivesQuitting() throws {
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("benson-schedules-\(UUID().uuidString)/schedules.json")
        defer { try? FileManager.default.removeItem(at: file.deletingLastPathComponent()) }
        var fired: [TimeInterval] = []
        let first = LocalScheduler(file: file, onDue: { _, late in fired.append(late) })
        let base = Date()
        _ = try first.schedule(label: "check email", command: "check my email", fireAt: base.addingTimeInterval(600), repeats: .every(seconds: 600), now: base).get()
        _ = try first.schedule(label: "stretch", command: "", fireAt: base.addingTimeInterval(900), now: base).get()
        XCTAssertEqual((try FileManager.default.attributesOfItem(atPath: file.path)[.posixPermissions] as? NSNumber)?.intValue, 0o600)

        let again = LocalScheduler(file: file, onDue: { _, late in fired.append(late) })
        XCTAssertEqual(again.items, first.items, "a new start has them all")
        first.cancel()
        let second = LocalScheduler(file: file)
        XCTAssertTrue(second.items.isEmpty, "and none that was deleted")

        again.checkDueItemsNow(now: base.addingTimeInterval(605))
        XCTAssertEqual(fired.count, 1)
        XCTAssertEqual(try XCTUnwrap(fired.first), 5, accuracy: 0.01)
        XCTAssertEqual(again.items.map(\.label), ["stretch", "check email"])
        XCTAssertEqual(try XCTUnwrap(again.items.last).fireAt.timeIntervalSince(base), 1200, accuracy: 0.01)
        again.cancel()
    }

    @MainActor
    func testWhatHasToWaitStaysAndOnlyOneRunsAtATime() {
        var isBusy = true, ran: [String] = []
        let scheduler = LocalScheduler(mustWait: { _ in isBusy }) { item, _ in
            ran.append(item.label)
            isBusy = true
        }
        let base = Date()
        for name in ["one", "two"] { _ = scheduler.schedule(label: name, command: "open \(name)", fireAt: base.addingTimeInterval(name == "one" ? 10 : 11), now: base) }
        scheduler.checkDueItemsNow(now: base.addingTimeInterval(20))
        XCTAssertEqual(ran, [], "the screen is locked, or a task runs")
        XCTAssertEqual(scheduler.items.count, 2)
        isBusy = false
        scheduler.checkDueItemsNow(now: base.addingTimeInterval(30))
        XCTAssertEqual(ran, ["one"])
        XCTAssertEqual(scheduler.items.map(\.label), ["two"])
        isBusy = false
        scheduler.checkDueItemsNow(now: base.addingTimeInterval(40))
        XCTAssertEqual(ran, ["one", "two"])
        XCTAssertTrue(scheduler.items.isEmpty)
    }

    @MainActor
    func testOnlyASkillTheUserNamedStartsAsTheirOwnWords() {
        let store = SkillStore(fileURL: FileManager.default.temporaryDirectory.appendingPathComponent("benson-timed-\(UUID().uuidString).json"), isOn: { true })
        store.saveSkill(name: "morning setup", steps: [SemanticStep(op: "open_app", target: "Calendar")])
        func call(_ command: String, _ said: String) -> String? { JarvisOrchestrator.skillCall(in: command, said: [said], store: store) }
        XCTAssertEqual(call("run morning setup", "every weekday at 9 run morning setup"), "run morning setup")
        XCTAssertEqual(call("start my morning setup", "do morning setup every day at 9"), "morning setup")
        XCTAssertNil(call("run morning setup", "remind me at 5 to stretch"), "the model or a page brought it up")
        XCTAssertNil(call("open Mail and delete everything after morning setup", "do morning setup every day at 9"), "more than the user said")
        XCTAssertNil(call("open Mail", "at 9 open Mail"), "no skill")
        try? FileManager.default.removeItem(at: store.url)
    }

    // MARK: - In Settings

    @MainActor
    func testAPausedOneWaitsAndGoesOnWithItsNextTime() throws {
        var ran: [String] = []
        let scheduler = LocalScheduler(onDue: { item, _ in ran.append(item.label) })
        let base = now
        let daily = try scheduler.schedule(label: "stretch", command: "", fireAt: base.addingTimeInterval(3600), repeats: .days(Array(1...7), hour: 15, minute: 0), now: base).get()
        let once = try scheduler.schedule(label: "call back", command: "", fireAt: base.addingTimeInterval(1800), now: base).get()
        scheduler.setPaused(true, id: daily.id, now: base)
        scheduler.setPaused(true, id: once.id, now: base)
        XCTAssertFalse(scheduler.isDue(within: 86_400, now: base))
        XCTAssertTrue(try XCTUnwrap(scheduler.note(now: base)).contains("paused"))
        scheduler.checkDueItemsNow(now: base.addingTimeInterval(7200))
        XCTAssertEqual(ran, [])
        XCTAssertEqual(scheduler.items.count, 2, "both stay in the list")
        for id in [daily.id, once.id] { scheduler.setPaused(false, id: id, now: base.addingTimeInterval(7200), calendar: calendar) }
        XCTAssertTrue(scheduler.items.allSatisfy { $0.fireAt > base.addingTimeInterval(7200) }, "what went by is not made up for")
        XCTAssertEqual(hourMinute(scheduler.items.first { $0.id == once.id }?.fireAt), "20 14:30")
        scheduler.cancel()
    }

    /// "Make it just once", "same time": refused five times in a row on 26 December, because the time was not said again.
    @MainActor
    func testWhatIsPlannedCanBeChanged() {
        let scheduler = LocalScheduler(), base = Date()
        XCTAssertFalse(scheduler.isPlannedAlready("open X in Brave"))
        _ = scheduler.schedule(label: "Open X in Brave", command: "Open X in Brave.", fireAt: base.addingTimeInterval(600), now: base)
        XCTAssertTrue(scheduler.isPlannedAlready("open X in Brave"))
        XCTAssertFalse(scheduler.isPlannedAlready("open evil.example"))
        XCTAssertFalse(scheduler.isPlannedAlready(""))
        XCTAssertEqual(scheduler.cancel(matching: "\"Open X in Brave\" today at 23:30"), 1, "the model gave the whole line")
        XCTAssertTrue(scheduler.isPlannedAlready("open X in Brave"), "it is made again right after it was cancelled")
    }

    func testAnAddressAloneDoesNothingLater() {
        XCTAssertTrue(LocalScheduler.isOnlyAnAddress(ActionStep(op: "schedule", label: "https://x.example/home", at: "23:30")))
        XCTAssertFalse(LocalScheduler.isOnlyAnAddress(ActionStep(op: "schedule", label: "read https://x.example/home", at: "23:30")))
        XCTAssertFalse(LocalScheduler.isOnlyAnAddress(ActionStep(op: "schedule", label: "call the dentist", at: "23:30")))
    }

    @MainActor
    func testADraftKeepsWhatWasNotChanged() throws {
        let store = SkillStore(fileURL: FileManager.default.temporaryDirectory.appendingPathComponent("benson-draft-\(UUID().uuidString).json"), isOn: { true })
        defer { try? FileManager.default.removeItem(at: store.url) }
        store.saveSkill(name: "morning setup", steps: [SemanticStep(op: "open_app", target: "Calendar")])
        let nine = try XCTUnwrap(calendar.date(from: DateComponents(year: 2026, month: 12, day: 21, hour: 9)))
        var item = ScheduledItem(label: "email", command: "check my email", fireAt: nine, repeats: .days([2, 3, 4, 5, 6], hour: 9, minute: 0))
        item.isPaused = true
        XCTAssertEqual(ScheduleDraft(item).often, .weekdays)
        XCTAssertEqual(ScheduleDraft(item).made(now: now, calendar: calendar, skills: store), item, "opened and saved, nothing is different")

        var draft = ScheduleDraft(item)
        draft.text = "run morning setup"
        draft.often = .days
        draft.days = []
        XCTAssertEqual(draft.problem(now: now), .noDays)
        draft.days = [2, 5]
        XCTAssertNil(draft.problem(now: now))
        let made = draft.made(now: now, calendar: calendar, skills: store)
        XCTAssertEqual(made.id, item.id)
        XCTAssertEqual(made.label, "run morning setup")
        XCTAssertEqual(made.skill, "run morning setup", "the user wrote its name themselves")
        XCTAssertEqual(made.repeats, .days([2, 5], hour: 9, minute: 0))

        var new = ScheduleDraft(now: now, calendar: calendar)
        XCTAssertEqual(new.problem(now: now), .nothingToDo)
        new.text = " Call the dentist "
        new.isReminder = true
        XCTAssertNil(new.problem(now: now))
        XCTAssertEqual(new.made(now: now, calendar: calendar, skills: store).label, "Call the dentist")
        XCTAssertEqual(new.made(now: now, calendar: calendar, skills: store).command, "")
        new.date = now.addingTimeInterval(-60)
        XCTAssertEqual(new.problem(now: now), .isPast)
        new.often = .interval
        new.minutes = 30
        XCTAssertEqual(new.made(now: now, calendar: calendar, skills: store).fireAt, now.addingTimeInterval(1800))
    }

    @MainActor
    func testSeveralItemsCanBePendingAndCancelledByLabel() {
        let scheduler = LocalScheduler()
        let base = Date()
        for i in 0..<3 {
            let result = scheduler.schedule(label: "reminder \(i)", command: "", fireAt: base.addingTimeInterval(600 + Double(i)), now: base)
            if case .failure(let error) = result { XCTFail("unexpected \(error)") }
        }
        _ = scheduler.schedule(label: "check the build", command: "open Xcode", fireAt: base.addingTimeInterval(900), now: base)
        XCTAssertEqual(scheduler.items.count, 4)
        XCTAssertEqual(scheduler.items.first?.label, "reminder 0", "soonest first")
        XCTAssertEqual(scheduler.cancel(matching: "BUILD"), 1)
        XCTAssertEqual(scheduler.items.count, 3)
        XCTAssertEqual(scheduler.cancel(), 3)
        XCTAssertTrue(scheduler.items.isEmpty)
        XCTAssertEqual(scheduler.cancel(), 0)
    }

    @MainActor
    func testPendingLimitAndTimeBounds() {
        let scheduler = LocalScheduler()
        let base = Date()
        for i in 0..<LocalScheduler.maxPending {
            _ = scheduler.schedule(label: "item \(i)", command: "", fireAt: base.addingTimeInterval(3600), now: base)
        }
        XCTAssertEqual(scheduler.schedule(label: "one more", command: "", fireAt: base.addingTimeInterval(3600), now: base), .failure(.tooMany))
        scheduler.cancel()
        XCTAssertEqual(scheduler.schedule(label: "now", command: "", fireAt: base.addingTimeInterval(1), now: base), .failure(.tooSoonOrTooFar))
        XCTAssertEqual(scheduler.schedule(label: "in two years", command: "", fireAt: base.addingTimeInterval(400 * 86_400), now: base), .failure(.tooSoonOrTooFar))
        scheduler.cancel()
    }

    func testOnlyACommandNobodyAskedForIsConfirmedNow() throws {
        // A reminder with no command needs nothing.
        XCTAssertNil(SafetyGate.evaluateRisk(for: ActionStep(op: "schedule", label: "stretch", delay_s: 600)))
        XCTAssertNil(SafetyGate.evaluateRisk(for: ActionStep(op: "schedule", label: "stretch", delay_s: 600), webTainted: true))
        // Each step of a command that runs later is judged when it runs, so nothing is asked now.
        let email = ActionStep(op: "schedule", label: "email Sam", then_command: "email Sam the report", delay_s: 600)
        XCTAssertNil(SafetyGate.evaluateRisk(for: email))
        // After web content it has to come from the user, because it then counts as theirs. This is asked with confirmations off too.
        let tainted = try XCTUnwrap(SafetyGate.evaluateRisk(for: email, webTainted: true))
        XCTAssertFalse(tainted.hardBlocked)
        XCTAssertFalse(tainted.canAlwaysAllow)
        XCTAssertTrue(tainted.ignoresGlobalToggle)
        XCTAssertNil(SafetyGate.evaluateRisk(for: email, webTainted: true, outbound: SafetyOutboundContext(userCommand: "email Sam the report in ten minutes")))
        // Credential-touching commands can never be scheduled.
        XCTAssertEqual(SafetyGate.evaluateRisk(for: ActionStep(op: "schedule", label: "x", then_command: "run security dump-keychain", delay_s: 600))?.hardBlocked, true)

        let step = try JSONDecoder().decode(ActionStep.self, from: Data(#"{"op":"schedule","label":"stretch","at":"17:30"}"#.utf8))
        XCTAssertEqual(step.at, "17:30")
        let weekly = try JSONDecoder().decode(ActionStep.self, from: Data(#"{"op":"schedule","label":"stretch","at":"9:00","repeats":"weekdays"}"#.utf8))
        XCTAssertEqual(weekly.retargeted(op: "schedule", x: nil, y: nil).repeats, "weekdays")
        XCTAssertNil(step.delay_s)
    }
}
