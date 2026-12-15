import AppIntents
import Foundation

// §5 Siri and Shortcuts (DEVELOPMENT.md). App Intents run inside Almanac (launched in the background if needed)
// and use the same store as the window, so they need Almanac's Calendar/Reminders permission.

/// What intents act on; set by AlmanacApp at launch.
@MainActor enum IntentContext {
    static var store: CalendarStore?
    static var app: AppState?
    static var prefs: Preferences?

    static func requireStore() async throws -> CalendarStore {
        guard let s = store else { throw IntentFailure("Almanac isn't ready yet. Open it once and try again.") }
        if !s.eventAccess { await s.requestAccess() }
        guard s.eventAccess else { throw IntentFailure("Almanac doesn't have calendar access. Open Almanac and allow it.") }
        return s
    }
}

struct IntentFailure: Error, CustomLocalizedStringResourceConvertible {
    let message: String
    init(_ m: String) { message = m }
    var localizedStringResource: LocalizedStringResource { "\(message)" }
}

/// Plain functions behind the intents, so the smoke test can run them without Siri.
@MainActor enum IntentActions {
    /// "Lunch with Sam Fri 1pm at Joe's" → event or reminder. Returns the confirmation sentence.
    static func quickAdd(_ text: String, store: CalendarStore) throws -> String {
        let p = NaturalLanguageParser().parse(text)
        guard !p.title.trimmingCharacters(in: .whitespaces).isEmpty else { throw IntentFailure("Tell me what to add.") }
        try store.create(p)
        switch p.kind {
        case .event:
            let s = p.start ?? .nextHour
            return "Added “\(p.title)”, \(Fmt.day(s))\(p.isAllDay ? "" : " at \(Fmt.time(s))")."
        case .reminder:
            return "Added reminder “\(p.title)”" + (p.start.map { ", due \(Fmt.day($0))" } ?? "") + "."
        }
    }

    /// Next events from now (today and the following 7 days), as spoken/printed lines.
    static func upcoming(count: Int, store: CalendarStore, now: Date = Date()) -> [String] {
        let end = Calendar.current.date(byAdding: .day, value: 8, to: Calendar.current.startOfDay(for: now))!
        let events = store.events(from: now, to: end).filter { $0.end > now }.sorted { $0.start < $1.start }
        return events.prefix(max(1, min(count, 20))).map { e in
            let when = e.isAllDay ? "\(Agenda.heading(e.start, now: now)), all day"
                                  : "\(Agenda.heading(e.start, now: now)) at \(Fmt.time(e.start))"
            return "\(e.title.isEmpty ? "Untitled" : e.title) — \(when)"
        }
    }

    /// The first free slot of at least `minutes` in working hours over the next 7 days.
    static func nextFree(minutes: Int, store: CalendarStore, prefs: Preferences, now: Date = Date()) -> DateInterval? {
        let cal = Calendar.current
        let start = cal.startOfDay(for: now)
        let days = (0..<7).compactMap { cal.date(byAdding: .day, value: $0, to: start) }
            .filter { prefs.includeWeekends || !cal.isDateInWeekend($0) }
        let busy = store.events(from: start, to: cal.date(byAdding: .day, value: 8, to: start)!)
            .filter { !$0.isAllDay && !$0.isFree }.map { DateInterval(start: $0.start, end: max($0.start, $0.end)) }
        return GroupScheduling.candidates(people: [PersonBusy(who: "me", busy: busy)], days: days,
                                          startHour: prefs.workdayStartHour, endHour: prefs.workdayEndHour,
                                          durationMinutes: minutes, stepMinutes: 15, now: now, calendar: cal).first
    }

    /// Creates an event straight from a template on `day` (no editor). Returns the confirmation sentence.
    static func fromTemplate(named name: String, day: Date, store: CalendarStore, prefs: Preferences) throws -> String {
        let key = name.trimmingCharacters(in: .whitespaces).lowercased()
        guard let t = prefs.templates.first(where: { $0.name.lowercased() == key })
                ?? prefs.templates.first(where: { !key.isEmpty && $0.name.lowercased().hasPrefix(key) }) else {
            throw IntentFailure("There's no template called “\(name)”.")
        }
        let calID = t.calendarKey.flatMap { k in store.writableCalendars.first { $0.stableKey == k }?.id }
        var d = EventDraft(template: t, anchor: day, anchorHasTime: false, calendarID: calID)
        if d.title.isEmpty { d.title = t.name }
        let e = try store.save(d, leaveAlarmMinutes: nil)
        return "Added “\(e.title)”, \(Fmt.day(e.start))\(e.isAllDay ? "" : " at \(Fmt.time(e.start))")."
    }
}

// MARK: - Intents

struct QuickAddIntent: AppIntent {
    static let title: LocalizedStringResource = "Add to Almanac"
    static let description = IntentDescription("Adds an event or reminder from a sentence, like “Lunch with Sam Friday 1pm at Joe’s” or “remind me to call Mom tomorrow”.")
    @Parameter(title: "What to add") var text: String

    static var parameterSummary: some ParameterSummary { Summary("Add \(\.$text) to Almanac") }

    @MainActor func perform() async throws -> some IntentResult & ReturnsValue<String> & ProvidesDialog {
        let store = try await IntentContext.requireStore()
        let said = try IntentActions.quickAdd(text, store: store)
        return .result(value: said, dialog: "\(said)")
    }
}

struct UpcomingEventsIntent: AppIntent {
    static let title: LocalizedStringResource = "What's Next in Almanac"
    static let description = IntentDescription("Lists your next events.")
    @Parameter(title: "How many", default: 3, inclusiveRange: (1, 20)) var count: Int

    @MainActor func perform() async throws -> some IntentResult & ReturnsValue<[String]> & ProvidesDialog {
        let store = try await IntentContext.requireStore()
        let lines = IntentActions.upcoming(count: count, store: store)
        let dialog = lines.isEmpty ? "Nothing coming up in the next week." : lines.joined(separator: "\n")
        return .result(value: lines, dialog: "\(dialog)")
    }
}

struct NextFreeTimeIntent: AppIntent {
    static let title: LocalizedStringResource = "Find Free Time in Almanac"
    static let description = IntentDescription("Finds your next free time in working hours.")
    @Parameter(title: "Minutes", default: 30, inclusiveRange: (5, 480)) var minutes: Int

    @MainActor func perform() async throws -> some IntentResult & ReturnsValue<Date?> & ProvidesDialog {
        let store = try await IntentContext.requireStore()
        guard let prefs = IntentContext.prefs else { throw IntentFailure("Almanac isn't ready yet.") }
        guard let slot = IntentActions.nextFree(minutes: minutes, store: store, prefs: prefs) else {
            return .result(value: nil, dialog: "No free \(minutes) minutes in working hours this week.")
        }
        return .result(value: slot.start, dialog: "You're free \(Agenda.heading(slot.start)) at \(Fmt.time(slot.start)).")
    }
}

struct NewEventFromTemplateIntent: AppIntent {
    static let title: LocalizedStringResource = "Add Event from Almanac Template"
    static let description = IntentDescription("Adds an event using one of your Almanac templates.")
    @Parameter(title: "Template") var template: String
    @Parameter(title: "Day") var day: Date?

    static var parameterSummary: some ParameterSummary { Summary("Add \(\.$template) on \(\.$day)") }

    @MainActor func perform() async throws -> some IntentResult & ReturnsValue<String> & ProvidesDialog {
        let store = try await IntentContext.requireStore()
        guard let prefs = IntentContext.prefs else { throw IntentFailure("Almanac isn't ready yet.") }
        let said = try IntentActions.fromTemplate(named: template, day: day ?? Date(), store: store, prefs: prefs)
        return .result(value: said, dialog: "\(said)")
    }
}

struct OpenDateIntent: AppIntent {
    static let title: LocalizedStringResource = "Show Day in Almanac"
    static let description = IntentDescription("Opens Almanac on a day.")
    static let openAppWhenRun = true
    @Parameter(title: "Day") var day: Date

    @MainActor func perform() async throws -> some IntentResult {
        IntentContext.app?.selectedDate = day
        IntentContext.app?.mode = .day
        return .result()
    }
}

struct AlmanacShortcuts: AppShortcutsProvider {
    static var appShortcuts: [AppShortcut] {
        AppShortcut(intent: QuickAddIntent(), phrases: ["Add to \(.applicationName)", "New \(.applicationName) event"],
                    shortTitle: "Add to Almanac", systemImageName: "plus.circle")
        AppShortcut(intent: UpcomingEventsIntent(), phrases: ["What's next in \(.applicationName)", "My next events in \(.applicationName)"],
                    shortTitle: "What's Next", systemImageName: "list.bullet")
        AppShortcut(intent: NextFreeTimeIntent(), phrases: ["When am I free in \(.applicationName)", "Find free time in \(.applicationName)"],
                    shortTitle: "Next Free Time", systemImageName: "clock.badge.checkmark")
        AppShortcut(intent: OpenDateIntent(), phrases: ["Show today in \(.applicationName)"],
                    shortTitle: "Show Day", systemImageName: "calendar")
    }
}
