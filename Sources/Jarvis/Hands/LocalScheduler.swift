import AppKit
import Foundation

/// How often a timed command comes back.
public enum ScheduleRepeat: Codable, Equatable, Sendable {
    /// On these days of the week (1 is Sunday) at this local time.
    case days([Int], hour: Int, minute: Int)
    case every(seconds: Int)

    static let shortestSeconds = 300

    /// `daily`, `weekdays`, `weekends`, names of days, or `interval` for every `seconds`.
    static func parse(_ raw: String, at time: Date, seconds: Int?, calendar: Calendar = .current) -> ScheduleRepeat? {
        let words = raw.lowercased().split { !$0.isLetter }.map(String.init)
        if words == ["interval"] { return seconds.flatMap { $0 >= shortestSeconds ? .every(seconds: $0) : nil } }
        var days = Set<Int>()
        for word in words {
            switch word {
            case "daily": days.formUnion(1...7)
            case "weekdays", "weekday": days.formUnion(2...6)
            case "weekends", "weekend": days.formUnion([1, 7])
            default:
                let names = ["sundays", "mondays", "tuesdays", "wednesdays", "thursdays", "fridays", "saturdays"]
                guard word.count >= 3, let day = names.firstIndex(where: { $0.hasPrefix(word) }) else { return nil }
                days.insert(day + 1)
            }
        }
        guard !days.isEmpty else { return nil }
        let clock = calendar.dateComponents([.hour, .minute], from: time)
        return .days(days.sorted(), hour: clock.hour ?? 0, minute: clock.minute ?? 0)
    }

    /// The next time after `now`. What was missed in between is not made up for.
    func next(after now: Date, last: Date, calendar: Calendar = .current) -> Date? {
        switch self {
        case .every(let seconds):
            let step = Double(max(Self.shortestSeconds, seconds))
            return last.addingTimeInterval((max(0, (now.timeIntervalSince(last) / step).rounded(.down)) + 1) * step)
        case .days(let days, let hour, let minute):
            return days.compactMap {
                calendar.nextDate(after: now, matching: DateComponents(hour: hour, minute: minute, second: 0, weekday: $0), matchingPolicy: .nextTime)
            }.min()
        }
    }

    func text(calendar: Calendar = .current) -> String {
        switch self {
        case .every(let seconds):
            guard seconds.isMultiple(of: 3600) else { return "every \(LocalScheduler.describe(delay: Double(seconds)))" }
            return seconds == 3600 ? "every hour" : "every \(seconds / 3600) hours"
        case .days(let days, _, _):
            switch days {
            case [1, 2, 3, 4, 5, 6, 7]: return "every day"
            case [2, 3, 4, 5, 6]: return "every weekday"
            case [1, 7]: return "every weekend day"
            default: return "every " + days.map { calendar.weekdaySymbols[($0 - 1) % 7] }.formatted(.list(type: .and))
            }
        }
    }
}

/// One command or reminder waiting for its time.
public struct ScheduledItem: Codable, Sendable, Equatable, Identifiable {
    public let id: UUID
    /// What the user will see when it fires ("stretch", "check the build").
    public var label: String
    /// Command to run when it fires. Empty means a plain reminder.
    public var command: String
    public var fireAt: Date
    public var repeats: ScheduleRepeat?
    /// The user's own words that start one of their saved skills. They count then as if just said.
    public var skill: String?
    /// Turned off in Settings: it stays in the list and does nothing.
    public var isPaused = false

    public init(id: UUID = UUID(), label: String, command: String, fireAt: Date, repeats: ScheduleRepeat? = nil, skill: String? = nil) {
        self.id = id
        self.label = label
        self.command = command
        self.fireAt = fireAt
        self.repeats = repeats
        self.skill = skill
    }

    /// "every weekday at 09:00", "today at 17:00", "3 Jan at 09:00".
    public func when(now: Date = Date(), calendar: Calendar = .current, locale: Locale = .current) -> String {
        var style = Date.FormatStyle(date: .omitted, time: .shortened, locale: locale, calendar: calendar)
        style.timeZone = calendar.timeZone
        let time = fireAt.formatted(style)
        if let repeats {
            if case .every = repeats { return "\(repeats.text(calendar: calendar)), next at \(time)" }
            return "\(repeats.text(calendar: calendar)) at \(time)"
        }
        if calendar.isDate(fireAt, inSameDayAs: now) { return "today at \(time)" }
        if let next = calendar.date(byAdding: .day, value: 1, to: now), calendar.isDate(fireAt, inSameDayAs: next) { return "tomorrow at \(time)" }
        var day = Date.FormatStyle(locale: locale, calendar: calendar).day().month(.abbreviated)
        day.timeZone = calendar.timeZone
        return "\(fireAt.formatted(day)) at \(time)"
    }

    /// What Benson says once it is saved: the time that was really saved, not the one the model thinks it was.
    func confirmation(now: Date = Date(), calendar: Calendar = .current, locale: Locale = .current) -> String {
        "Scheduled\(repeats == nil ? " for" : "") \(when(now: now, calendar: calendar, locale: locale)): \(label)"
    }
}

/// Reminders and commands for later, once or again and again. They cost no tokens while waiting and are kept in
/// `~/Library/Application Support/Benson/schedules.json` (`0600`), so quitting Benson does not lose them. A command that
/// fires runs as untrusted origin (the same path as a screen watcher's follow-up), so it is confirmed like anything else
/// that did not come straight from the user. Only a saved skill that the user named runs as their own word.
@MainActor
public final class LocalScheduler {
    public static let shared = LocalScheduler()
    /// Posted after a change, so an open Settings page follows.
    public nonisolated static let didChange = Notification.Name("BensonSchedulesDidChange")

    public nonisolated static let maxPending = 20
    public nonisolated static let minDelaySeconds: TimeInterval = 5
    /// For "in ten minutes". Later than this takes a date.
    public nonisolated static let maxDelaySeconds: TimeInterval = 24 * 60 * 60
    public nonisolated static let maxAheadSeconds: TimeInterval = 366 * 24 * 60 * 60
    /// The clock can be set, so a far time is looked at again now and then. Waking the Mac from sleep looks at once.
    public nonisolated static let maxPollChunkSeconds: TimeInterval = 60
    /// Later than this it is not carried out by itself any more: the Mac was asleep, locked or busy, and the user may be
    /// in the middle of something else by now.
    public nonisolated static let stillOnTime: TimeInterval = 600

    public enum ScheduleError: Error, Equatable {
        case tooMany
        case noTime
        case tooSoonOrTooFar
        case unknownRepeat
    }

    private var pending: [UUID: ScheduledItem] = [:]
    /// What was just cancelled: to change one, the model cancels it and makes it again.
    private var cancelled: [ScheduledItem] = []
    private var driverTask: Task<Void, Never>?
    private let wakeObserver = WakeObserverBox()
    private var file: URL?
    /// Takes what is due, and how many seconds late it is.
    private var onDue: @MainActor (ScheduledItem, TimeInterval) -> Void
    /// What cannot be done just now (the screen is locked, a task runs) stays until it can.
    private var mustWait: @MainActor (ScheduledItem) -> Bool

    public init(
        file: URL? = nil,
        mustWait: @escaping @MainActor (ScheduledItem) -> Bool = { _ in false },
        onDue: @escaping @MainActor (ScheduledItem, TimeInterval) -> Void = { _, _ in }
    ) {
        self.file = file
        self.mustWait = mustWait
        self.onDue = onDue
        load()
    }

    /// The app's own list, from its file. Until this is called nothing is read or written.
    public func begin(
        file: URL = LocalScheduler.savedFile,
        mustWait: @escaping @MainActor (ScheduledItem) -> Bool,
        onDue: @escaping @MainActor (ScheduledItem, TimeInterval) -> Void
    ) {
        self.file = file
        self.mustWait = mustWait
        self.onDue = onDue
        load()
        rescheduleDriver()
    }

    public nonisolated static var savedFile: URL {
        (FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first
            ?? FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library/Application Support", isDirectory: true))
            .appendingPathComponent("Benson", isDirectory: true)
            .appendingPathComponent("schedules.json")
    }

    private func load() {
        guard let file, let data = try? Data(contentsOf: file), let saved = try? JSONDecoder().decode([ScheduledItem].self, from: data) else { return }
        for item in saved.prefix(Self.maxPending) { pending[item.id] = item }
    }

    private func changed() {
        if let file {
            try? FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
            if let data = try? JSONEncoder().encode(items), (try? data.write(to: file, options: .atomic)) != nil {
                try? FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: file.path)
            }
        }
        NotificationCenter.default.post(name: Self.didChange, object: nil)
    }

    public var items: [ScheduledItem] {
        pending.values.sorted { $0.fireAt < $1.fireAt }
    }

    /// Something is about to happen, so this is no time to relaunch.
    public func isDue(within seconds: TimeInterval, now: Date = Date()) -> Bool {
        pending.values.contains { !$0.isPaused && $0.fireAt.timeIntervalSince(now) <= seconds }
    }

    /// For the model, so it can answer "what have I got scheduled" and cancel by name.
    public func note(now: Date = Date()) -> String? {
        guard !pending.isEmpty else { return nil }
        return "SCHEDULED BY THE USER (to change one, cancel it and schedule it again): "
            + items.map { "\"\($0.label)\" \($0.when(now: now))\($0.isPaused ? ", paused" : "")" }.joined(separator: "; ") + "."
    }

    /// The same command is waiting, or was until it was cancelled to be changed ("make it just once"). So it came from the
    /// user before, and it is still theirs at another time.
    func isPlannedAlready(_ command: String) -> Bool {
        let words = SkillText.words(command)
        return !words.isEmpty && (items + cancelled).contains { SkillText.words($0.command) == words }
    }

    /// A page to open, and nothing that says to open it.
    nonisolated static func isOnlyAnAddress(_ step: ActionStep) -> Bool {
        if let url = step.url, !url.isEmpty { return true }
        return [step.label, step.text].contains { $0?.lowercased().contains(/^\s*https?:\/\/\S+\s*$/) == true }
    }

    // MARK: - Pure time resolution

    /// Parses "17:30", "5:30pm", "5 pm" or "0900" as the next occurrence of that local time.
    public nonisolated static func nextOccurrence(ofClockTime raw: String, now: Date, calendar: Calendar = .current) -> Date? {
        var text = raw.lowercased().trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty else { return nil }
        var meridiem: String? = nil
        for marker in ["a.m.", "p.m.", "am", "pm"] where text.hasSuffix(marker) {
            meridiem = marker.hasPrefix("a") ? "am" : "pm"
            text = String(text.dropLast(marker.count)).trimmingCharacters(in: .whitespaces)
            break
        }
        var hour: Int?
        var minute = 0
        if text.contains(":") {
            let parts = text.split(separator: ":").map(String.init)
            guard parts.count == 2, let h = Int(parts[0]), let m = Int(parts[1]) else { return nil }
            hour = h
            minute = m
        } else if text.count == 4, let packed = Int(text), meridiem == nil {
            hour = packed / 100
            minute = packed % 100
        } else if let h = Int(text) {
            hour = h
        }
        guard var h = hour, (0...59).contains(minute) else { return nil }
        if let meridiem {
            guard (1...12).contains(h) else { return nil }
            if meridiem == "am" { h = (h == 12) ? 0 : h } else { h = (h == 12) ? 12 : h + 12 }
        }
        guard (0...23).contains(h) else { return nil }
        var components = calendar.dateComponents([.year, .month, .day], from: now)
        components.hour = h
        components.minute = minute
        components.second = 0
        guard let today = calendar.date(from: components) else { return nil }
        let delta = today.timeIntervalSince(now)
        if delta >= minDelaySeconds { return today }
        if delta > 0 { return now.addingTimeInterval(minDelaySeconds) }
        return calendar.date(byAdding: .day, value: 1, to: today)
    }

    /// "2026-12-30 09:00", in local time. A day by itself has no time, so it does not count.
    private nonisolated static func day(_ raw: String, calendar: Calendar) -> Date? {
        guard let parts = raw.wholeMatch(of: /\s*(\d{4})-(\d{1,2})-(\d{1,2})[T ]+(\d{1,2}):(\d{2})(?::\d{2})?\s*/),
              let year = Int(parts.1), let month = Int(parts.2), let day = Int(parts.3), let hour = Int(parts.4), let minute = Int(parts.5) else { return nil }
        let wanted = DateComponents(year: year, month: month, day: day, hour: hour, minute: minute)
        guard let date = calendar.date(from: wanted), calendar.dateComponents([.month, .day], from: date) == DateComponents(month: month, day: day) else { return nil }
        return date
    }

    /// When an item should fire: a delay in seconds, or a clock time, with a date or without. Nil when neither is usable.
    public nonisolated static func resolveFireDate(
        now: Date,
        delaySeconds: Int?,
        at clockTime: String?,
        calendar: Calendar = .current
    ) -> Result<Date, ScheduleError> {
        if let delaySeconds {
            let delay = TimeInterval(delaySeconds)
            guard delay >= minDelaySeconds, delay <= maxDelaySeconds else { return .failure(.tooSoonOrTooFar) }
            return .success(now.addingTimeInterval(delay))
        }
        if let clockTime, let date = nextOccurrence(ofClockTime: clockTime, now: now, calendar: calendar) ?? day(clockTime, calendar: calendar) {
            let delay = date.timeIntervalSince(now)
            guard delay >= minDelaySeconds, delay <= maxAheadSeconds else { return .failure(.tooSoonOrTooFar) }
            return .success(date)
        }
        return .failure(.noTime)
    }

    public nonisolated static func describe(delay: TimeInterval) -> String {
        let seconds = Int(delay.rounded())
        if seconds < 90 { return "\(seconds) seconds" }
        let minutes = Int((delay / 60).rounded())
        if minutes < 90 { return "\(minutes) minutes" }
        let hours = delay / 3600
        return hours == hours.rounded() ? "\(Int(hours)) hours" : String(format: "%.1f hours", hours)
    }

    private nonisolated static func isCompactDurationToken(_ token: String) -> Bool {
        let suffixes = ["secs", "sec", "mins", "min", "hrs", "hr", "s", "m", "h"]
        for suffix in suffixes where token.hasSuffix(suffix) && token.count > suffix.count {
            let numPart = String(token.dropLast(suffix.count))
            if let value = Int(numPart), value > 0 {
                return true
            }
        }
        return false
    }

    private nonisolated static func isExplicitClockToken(_ token: String) -> Bool {
        var core = token
        var hasMeridiem = false
        for marker in ["a.m.", "p.m.", "a.m", "p.m", "am", "pm"] where core.hasSuffix(marker) && core.count > marker.count {
            hasMeridiem = true
            core = String(core.dropLast(marker.count))
            break
        }
        if core.contains(":") {
            let parts = core.split(separator: ":", omittingEmptySubsequences: false).map(String.init)
            guard parts.count == 2, parts[1].count == 2,
                  let h = Int(parts[0]), let m = Int(parts[1]),
                  (0...59).contains(m) else {
                return false
            }
            return hasMeridiem ? (1...12).contains(h) : (0...23).contains(h)
        }
        if hasMeridiem {
            guard let h = Int(core), (1...12).contains(h) else { return false }
            return true
        }
        if core.count == 4, core.allSatisfy(\.isNumber), let packed = Int(core) {
            let h = packed / 100
            let m = packed % 100
            return (0...23).contains(h) && (0...59).contains(m)
        }
        return false
    }

    /// Whether these words ask for something later. It knows common ways to say it, so a no means little:
    /// `namesTheTime` is the general check.
    public nonisolated static func commandAsksForLater(_ command: String) -> Bool {
        let normalized = command
            .replacingOccurrences(of: "\u{2019}", with: "'")
            .lowercased()
        let low = " " + normalized + " "
        let explicitCues = [
            "remind me", "reminder", "schedule", "set a timer", "set timer", "timer for",
            "later today", "tonight", "tomorrow", "after lunch", "after dinner", "wake me",
            "at noon", "at midnight", "every day", "every morning", "every evening", "every night",
            "every hour", "every minute", "every week",
            " in an hour", " in a minute", " in a second", " in half an hour",
            " in a few minutes", " in a couple minutes", " in a couple of minutes",
            " after an hour", " after a minute", " after half an hour"
        ]
        if explicitCues.contains(where: { low.contains($0) }) { return true }
        // "every Monday", "on Fridays".
        let days = Calendar(identifier: .gregorian).weekdaySymbols.map { $0.lowercased() } + ["weekday", "weekend"]
        if days.contains(where: { low.contains("every \($0)") || low.contains("\($0)s") || low.contains("on \($0)") || low.contains("next \($0)") }) { return true }

        let punct = CharacterSet.punctuationCharacters.subtracting(CharacterSet(charactersIn: ":'"))
        let tokens = normalized
            .split(whereSeparator: { $0.isWhitespace })
            .map { String($0).trimmingCharacters(in: punct) }
            .filter { !$0.isEmpty }
        guard !tokens.isEmpty else { return false }

        let numberWords: Set<String> = [
            "a", "an", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
            "eleven", "twelve", "fifteen", "twenty", "thirty", "forty", "forty-five", "fifty", "sixty", "half"
        ]
        let timeUnits: Set<String> = [
            "second", "seconds", "sec", "secs",
            "minute", "minutes", "min", "mins",
            "hour", "hours", "hr", "hrs"
        ]
        let durationPrepositions: Set<String> = ["in", "after", "every"]

        func isNumberToken(_ tok: String) -> Bool {
            if numberWords.contains(tok) { return true }
            if let n = Double(tok), n > 0 { return true }
            return false
        }

        // Relative durations must be introduced by a scheduling preposition ("in 5 minutes", "after 10 mins", "every 15 minutes").
        for i in 0..<tokens.count {
            let tok = tokens[i]
            if durationPrepositions.contains(tok) {
                if i + 2 < tokens.count && isNumberToken(tokens[i + 1]) && timeUnits.contains(tokens[i + 2]) {
                    return true
                }
                if i + 1 < tokens.count && isCompactDurationToken(tokens[i + 1]) {
                    return true
                }
            }
        }

        // Clock times: "at 5pm", "at 17:30", "at 7:30 am", "at 5 o'clock", or bare "at 5 open my calendar"
        // (excluding non-time phrases such as "look at 5 items" or "click at 500 300").
        let nonTimeVerbsBeforeAt: Set<String> = [
            "look", "looking", "looked", "stare", "staring", "point", "pointing",
            "click", "clicking", "tap", "tapping", "hover", "hovering", "zoom", "zooming",
            "scroll", "scrolling", "glance", "peek", "aim", "stop", "stopped", "capped", "priced", "starts", "starting"
        ]
        let nonTimeWordsAfterBareHour: Set<String> = [
            "item", "items", "thing", "things", "people", "person", "percent", "dollars", "bucks",
            "euros", "pounds", "px", "pixels", "points", "page", "pages", "line", "lines",
            "file", "files", "result", "results", "option", "options", "tab", "tabs",
            "window", "windows", "message", "messages", "email", "emails", "photo", "photos",
            "video", "videos", "song", "songs", "second", "seconds", "minute", "minutes",
            "hour", "hours", "x", "by", "of", "out"
        ]
        let meridiemTokens: Set<String> = ["am", "pm", "a.m", "p.m", "a.m.", "p.m.", "o'clock", "oclock"]
        let clockPrepositions: Set<String> = ["at", "by", "around", "until"]

        for i in 0..<tokens.count where clockPrepositions.contains(tokens[i]) && i + 1 < tokens.count {
            let prep = tokens[i]
            let prev = i > 0 ? tokens[i - 1] : ""
            if prep == "at" && nonTimeVerbsBeforeAt.contains(prev) { continue }
            let next = tokens[i + 1]
            let after = (i + 2 < tokens.count) ? tokens[i + 2] : nil

            if isExplicitClockToken(next) {
                return true
            }
            if let hour = Int(next), (1...23).contains(hour) {
                if let after, meridiemTokens.contains(after) {
                    return true
                }
                if prep == "at" {
                    if let after, nonTimeWordsAfterBareHour.contains(after) || after.first?.isNumber == true {
                        continue
                    }
                    return true
                }
            }
        }
        return false
    }

    /// Every number in what was said, however it was written down: "11:00 p.m.", "5pm", "eleven P. M.", "twenty five".
    /// "One" by itself is left out: it is said about anything.
    nonisolated static func numbers(in said: String) -> Set<Int> {
        let speller = NumberFormatter()
        speller.numberStyle = .spellOut
        speller.locale = Locale(identifier: "en_US")
        let words = said.lowercased().split { !$0.isLetter && !$0.isNumber }.map(String.init)
        var found: Set<Int> = []
        for (i, word) in words.enumerated() {
            for digits in word.split(whereSeparator: { !$0.isASCII || !$0.isNumber }) {
                guard let number = Int(digits) else { continue }
                found.insert(number)
                // "1700", "0930".
                if digits.count == 4 { found.insert(number / 100) }
            }
            if word != "one", let number = speller.number(from: word) { found.insert(number.intValue) }
            if i + 1 < words.count, let number = speller.number(from: word + "-" + words[i + 1]) { found.insert(number.intValue) }
        }
        return found
    }

    /// Whether the time asked for is one the user said. The words around it do not matter, so it holds for any way of
    /// saying it, and a time that only a page named does not pass.
    public nonisolated static func namesTheTime(
        _ said: String, delaySeconds: Int?, at clockTime: String?, now: Date = Date(), calendar: Calendar = .current
    ) -> Bool {
        let spoken = numbers(in: said)
        guard !spoken.isEmpty, case .success(let date) = resolveFireDate(now: now, delaySeconds: delaySeconds, at: clockTime, calendar: calendar) else { return false }
        var wanted: Set<Int> = []
        if let delaySeconds {
            wanted.insert(delaySeconds)
            for unit in [60, 3_600] where delaySeconds % unit == 0 && delaySeconds > unit { wanted.insert(delaySeconds / unit) }
        }
        let time = calendar.dateComponents([.hour, .minute], from: date)
        let hour = time.hour ?? 0
        // "Quarter to eleven" is 10:45.
        for hour in (time.minute ?? 0) > 30 ? [hour, (hour + 1) % 24] : [hour] {
            wanted.formUnion([hour, hour % 12 == 0 ? 12 : hour % 12])
        }
        return !spoken.isDisjoint(with: wanted)
    }

    /// A command that sits and waits, to do the rest later. Nobody sees it, it is gone after a restart, and it cannot be cancelled.
    nonisolated static func isAHiddenTimer(_ command: String) -> Bool {
        let low = command.lowercased()
        if low.contains(/\b(?:nohup|crontab|launchctl)\b/) { return true }
        return low.matches(of: /(?:^|[;&|({\n'"]|\bdo\b|\bthen\b)\s*sleep\s+(\d+)/).contains { (Int($0.1) ?? 0) >= 5 } || low.contains(/\b(?:while|until)\b.*\bsleep\b/.dotMatchesNewlines())
    }

    // MARK: - Scheduling

    /// A repeated one starts with the first of its times that is still to come.
    @discardableResult
    public func schedule(
        label: String,
        command: String,
        fireAt: Date,
        repeats: ScheduleRepeat? = nil,
        skill: String? = nil,
        now: Date = Date()
    ) -> Result<ScheduledItem, ScheduleError> {
        guard pending.count < Self.maxPending else { return .failure(.tooMany) }
        return put(ScheduledItem(label: label, command: command, fireAt: fireAt, repeats: repeats, skill: skill), now: now)
    }

    /// Changed in Settings: everything about it but its place in the list.
    @discardableResult
    public func change(_ item: ScheduledItem, now: Date = Date()) -> Result<ScheduledItem, ScheduleError> {
        guard pending[item.id] != nil || pending.count < Self.maxPending else { return .failure(.tooMany) }
        return put(item, now: now)
    }

    private func put(_ wanted: ScheduledItem, now: Date) -> Result<ScheduledItem, ScheduleError> {
        var item = wanted
        if case .days = item.repeats {
            item.fireAt = item.repeats?.next(after: max(now, item.fireAt.addingTimeInterval(-1)), last: item.fireAt) ?? item.fireAt
        }
        let delay = item.fireAt.timeIntervalSince(now)
        guard delay >= Self.minDelaySeconds - 0.5, delay <= Self.maxAheadSeconds else { return .failure(.tooSoonOrTooFar) }
        pending[item.id] = item
        changed()
        rescheduleDriver()
        return .success(item)
    }

    /// A time that went by meanwhile is not made up for: it goes on with the next one, the same time tomorrow for a single one.
    public func setPaused(_ paused: Bool, id: UUID, now: Date = Date(), calendar: Calendar = .current) {
        guard var item = pending[id], item.isPaused != paused else { return }
        item.isPaused = paused
        if !paused, item.fireAt <= now {
            let clock = calendar.dateComponents([.hour, .minute], from: item.fireAt)
            item.fireAt = item.repeats?.next(after: now, last: item.fireAt, calendar: calendar)
                ?? calendar.nextDate(after: now, matching: clock, matchingPolicy: .nextTime) ?? item.fireAt
        }
        pending[id] = item
        changed()
        rescheduleDriver()
    }

    /// Immediately evaluates wall-clock deadlines (called on system wake from sleep and on each scheduler poll).
    public func checkDueItemsNow(now: Date = Date()) {
        fireDueItems(now: now)
        rescheduleDriver()
    }

    /// Cancels everything, or only items whose label contains `matching`. Returns how many were cancelled.
    @discardableResult
    public func cancel(matching: String? = nil) -> Int {
        let needle = (matching ?? "").trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        // The model may give more than the name: "Open X in Brave" today at 23:30.
        return remove { item in
            let label = item.label.lowercased()
            return needle.isEmpty || label.contains(needle) || (!label.isEmpty && needle.contains(label)) || item.command.lowercased() == needle
        }
    }

    public func cancel(id: UUID) { _ = remove { $0.id == id } }

    private func remove(_ matches: (ScheduledItem) -> Bool) -> Int {
        let gone = pending.values.filter(matches)
        guard !gone.isEmpty else { return 0 }
        for item in gone { pending[item.id] = nil }
        cancelled = Array((cancelled + gone).suffix(5))
        changed()
        rescheduleDriver()
        return gone.count
    }

    private func fireDueItems(now: Date) {
        let due = items.filter { !$0.isPaused && now >= $0.fireAt && !mustWait($0) }
        guard !due.isEmpty else { return }
        for item in due {
            pending[item.id] = nil
            if let next = item.repeats?.next(after: now, last: item.fireAt) {
                var again = item
                again.fireAt = next
                pending[item.id] = again
            }
        }
        changed()
        for item in due {
            // One command at a time: the next one waits for this one.
            if mustWait(item) { putBack(item) } else { onDue(item, max(0, now.timeIntervalSince(item.fireAt))) }
        }
    }

    private func putBack(_ item: ScheduledItem) {
        pending[item.id] = item
        changed()
    }

    private func rescheduleDriver() {
        driverTask?.cancel()
        driverTask = nil
        guard pending.values.contains(where: { !$0.isPaused }) else {
            wakeObserver.remove()
            return
        }
        wakeObserver.installIfNeeded { [weak self] in
            Task { @MainActor in
                self?.checkDueItemsNow()
            }
        }
        driverTask = Task { @MainActor [weak self] in
            while !Task.isCancelled, let self, !self.pending.isEmpty {
                self.fireDueItems(now: Date())
                guard !Task.isCancelled, let next = self.items.first(where: { !$0.isPaused })?.fireAt else { break }
                // One that is due and has to wait is asked about again after a moment.
                let remaining = next.timeIntervalSinceNow
                let chunk = remaining > 0 ? min(remaining, Self.maxPollChunkSeconds) : 2
                try? await Task.sleep(for: .seconds(max(0.05, chunk)), tolerance: .seconds(chunk > 10 ? 5 : 0.05))
            }
            if !Task.isCancelled, let self, self.pending.isEmpty {
                self.driverTask = nil
                self.wakeObserver.remove()
            }
        }
    }
}

private final class WakeObserverBox: @unchecked Sendable {
    private let lock = NSLock()
    private var token: NSObjectProtocol?

    func installIfNeeded(handler: @escaping @Sendable () -> Void) {
        let alreadyInstalled = lock.withLock { token != nil }
        guard !alreadyInstalled else { return }
        let obs = NSWorkspace.shared.notificationCenter.addObserver(
            forName: NSWorkspace.didWakeNotification,
            object: nil,
            queue: .main
        ) { _ in
            handler()
        }
        let duplicate: NSObjectProtocol? = lock.withLock {
            if token != nil { return obs }
            token = obs
            return nil
        }
        if let duplicate {
            NSWorkspace.shared.notificationCenter.removeObserver(duplicate)
        }
    }

    func remove() {
        let existing: NSObjectProtocol? = lock.withLock {
            let t = token
            token = nil
            return t
        }
        if let existing {
            NSWorkspace.shared.notificationCenter.removeObserver(existing)
        }
    }

    deinit {
        remove()
    }
}
