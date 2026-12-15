import Foundation

// §4 Widgets — groundwork only (DEVELOPMENT.md). Almanac keeps a small summary of what's coming up that a
// future widget (for example, a WidgetKit extension) reads instead of querying calendars.
// Schema: DEVELOPMENT.md, see WidgetSnapshotTests.

struct WidgetSnapshot: Codable, Equatable {
    struct Event: Codable, Equatable {
        var title: String
        var start: Date
        var end: Date
        var allDay: Bool
        var color: String
        var calendar: String
        var location: String?
        var hasCall: Bool
    }

    struct Reminder: Codable, Equatable {
        var title: String
        var due: Date?
        var dueHasTime: Bool
        var overdue: Bool
        var color: String
    }

    static let version = 1
    static let maxEvents = 12
    static let maxReminders = 6

    var version = WidgetSnapshot.version
    var generated: Date
    /// Day the snapshot is "today" for (start of day, device zone). Widgets older than this day should redraw
    /// "today" from `events` by date, not trust labels.
    var day: Date
    var timeZone: String
    /// Happening now or later today and tomorrow, soonest first (all-day first per day).
    var events: [Event]
    /// Overdue and due today, overdue first.
    var reminders: [Reminder]
    var remindersDueToday: Int
    var accessGranted: Bool

    /// The event in progress, else the next timed one.
    var nowOrNext: Event? {
        events.first { !$0.allDay && $0.end > generated }
    }

    static func make(events: [CalEvent], reminders: [ReminderItem], color: (String) -> String, calendarTitle: (String) -> String,
                     now: Date, accessGranted: Bool = true, calendar: Calendar = .current) -> WidgetSnapshot {
        let today = calendar.startOfDay(for: now)
        let horizon = calendar.date(byAdding: .day, value: 2, to: today)!
        let tomorrow = calendar.date(byAdding: .day, value: 1, to: today)!
        let upcoming = events
            .filter { $0.end > now && $0.start < horizon }
            .sorted { a, b in
                let da = calendar.startOfDay(for: max(a.start, today)), db = calendar.startOfDay(for: max(b.start, today))
                if da != db { return da < db }
                if a.isAllDay != b.isAllDay { return a.isAllDay }
                return (a.start, a.title) < (b.start, b.title)
            }
            .prefix(maxEvents)
            .map { e in
                Event(title: e.title.isEmpty ? "Untitled" : e.title, start: e.start, end: e.end, allDay: e.isAllDay,
                      color: color(e.calendarID), calendar: calendarTitle(e.calendarID),
                      location: (e.location ?? "").isEmpty ? nil : e.location, hasCall: e.conference != nil)
            }
        let due = reminders.compactMap { r -> Reminder? in
            guard let d = r.due else { return nil }
            let overdue = r.dueHasTime ? d < now : d < today
            guard overdue || d < tomorrow else { return nil }
            return Reminder(title: r.title, due: d, dueHasTime: r.dueHasTime, overdue: overdue, color: r.colorHex)
        }
        .sorted { a, b in a.overdue != b.overdue ? a.overdue : (a.due ?? now, a.title) < (b.due ?? now, b.title) }
        return WidgetSnapshot(generated: now, day: today, timeZone: calendar.timeZone.identifier, events: Array(upcoming),
                              reminders: Array(due.prefix(maxReminders)), remindersDueToday: due.count, accessGranted: accessGranted)
    }

    static let encoder: JSONEncoder = {
        let e = JSONEncoder()
        e.dateEncodingStrategy = .iso8601
        e.outputFormatting = [.sortedKeys, .prettyPrinted]
        return e
    }()

    static let decoder: JSONDecoder = {
        let d = JSONDecoder()
        d.dateDecodingStrategy = .iso8601
        return d
    }()

    /// Writes atomically with owner-only permissions. Skips the write when nothing but `generated` changed.
    @discardableResult
    func write(to url: URL) throws -> Bool {
        if let old = try? Self.decoder.decode(WidgetSnapshot.self, from: Data(contentsOf: url)) {
            var a = old, b = self
            a.generated = .distantPast; b.generated = .distantPast
            if a == b { return false }
        }
        try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true,
                                                attributes: [.posixPermissions: 0o700])
        try Self.encoder.encode(self).write(to: url, options: [.atomic])
        try FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: url.path)
        return true
    }
}
