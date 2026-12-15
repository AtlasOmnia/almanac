import Foundation

// Search and list (agenda) logic. Platform-neutral: tested with the same cases
// (Sync/fixtures/search-cases.json).

/// Parsed search query. Words must all match (any order); "quoted phrases" must match as written.
/// Matching ignores case and accents and looks at title, location, notes, attendees and calendar name.
struct SearchQuery: Equatable {
    var terms: [String]

    init(_ text: String) {
        var terms: [String] = []
        var rest = Substring(text)
        while let open = rest.firstIndex(of: "\"") {
            terms += SearchQuery.words(rest[..<open])
            let after = rest.index(after: open)
            if let close = rest[after...].firstIndex(of: "\"") {
                let phrase = SearchQuery.fold(String(rest[after..<close])).trimmingCharacters(in: .whitespaces)
                if !phrase.isEmpty { terms.append(phrase) }
                rest = rest[rest.index(after: close)...]
            } else {
                rest = rest[after...]   // unmatched quote: treat the rest as plain words
            }
        }
        terms += SearchQuery.words(rest)
        self.terms = terms
    }

    var isEmpty: Bool { terms.isEmpty }

    func matches(_ e: CalEvent, calendarTitle: String = "") -> Bool {
        guard !terms.isEmpty else { return false }
        let hay = SearchQuery.fold([e.title, e.location ?? "", e.notes ?? "", e.attendees.joined(separator: " "),
                                    e.attendeeEmails.joined(separator: " "), calendarTitle].joined(separator: "\n"))
        return terms.allSatisfy { hay.contains($0) }
    }

    func matches(_ r: ReminderItem, listTitle: String = "") -> Bool {
        guard !terms.isEmpty else { return false }
        let hay = SearchQuery.fold([r.title, r.notes ?? "", listTitle].joined(separator: "\n"))
        return terms.allSatisfy { hay.contains($0) }
    }

    static func fold(_ s: String) -> String {
        s.folding(options: [.caseInsensitive, .diacriticInsensitive, .widthInsensitive], locale: nil)
    }

    private static func words(_ s: Substring) -> [String] {
        s.split(whereSeparator: \.isWhitespace).map { fold(String($0)) }
    }
}

enum SearchWindow {
    /// Range searched by the app: a year back, two years ahead (EventKit allows at most 4 years per query).
    static let pastDays = 365
    static let futureDays = 730

    static func range(around now: Date, calendar: Calendar = .current) -> (start: Date, end: Date) {
        let today = calendar.startOfDay(for: now)
        return (calendar.date(byAdding: .day, value: -pastDays, to: today)!,
                calendar.date(byAdding: .day, value: futureDays, to: today)!)
    }

    /// Upcoming results first (soonest first), then past ones (most recent first).
    static func order(_ events: [CalEvent], now: Date) -> [CalEvent] {
        let upcoming = events.filter { $0.end > now }.sorted { ($0.start, $0.title) < ($1.start, $1.title) }
        let past = events.filter { $0.end <= now }.sorted { ($0.start, $0.title) > ($1.start, $1.title) }
        return upcoming + past
    }
}

/// One day in the list view.
struct AgendaDay: Identifiable, Equatable {
    let day: Date
    var events: [CalEvent]
    var reminders: [ReminderItem]
    var id: Date { day }
}

enum Agenda {
    static let defaultSpan = 30
    static let maxSpan = 365

    /// Groups events by day for `span` days starting at `from`. Multi-day events appear on every day they
    /// cover (all-day first, then by start). Days with nothing on them are left out.
    static func days(events: [CalEvent], reminders: [ReminderItem] = [], from: Date, span: Int,
                     calendar: Calendar = .current) -> [AgendaDay] {
        let start = calendar.startOfDay(for: from)
        let count = max(1, min(span, maxSpan))
        var out: [AgendaDay] = []
        for i in 0..<count {
            let day = calendar.date(byAdding: .day, value: i, to: start)!
            let next = calendar.date(byAdding: .day, value: 1, to: day)!
            let evs = events.filter { $0.overlaps(day, next) }
                .sorted { a, b in
                    if a.isAllDay != b.isAllDay { return a.isAllDay }
                    return (a.start, a.title) < (b.start, b.title)
                }
            let rems = reminders.filter { r in r.due.map { $0 >= day && $0 < next } ?? false }
                .sorted { ($0.due!, $0.title) < ($1.due!, $1.title) }
            if !evs.isEmpty || !rems.isEmpty { out.append(AgendaDay(day: day, events: evs, reminders: rems)) }
        }
        return out
    }

    /// "Today", "Tomorrow", "Yesterday", or e.g. "Wednesday, November 4".
    static func heading(_ day: Date, now: Date = Date(), calendar: Calendar = .current) -> String {
        if calendar.isDate(day, inSameDayAs: now) { return "Today" }
        if let t = calendar.date(byAdding: .day, value: 1, to: now), calendar.isDate(day, inSameDayAs: t) { return "Tomorrow" }
        if let y = calendar.date(byAdding: .day, value: -1, to: now), calendar.isDate(day, inSameDayAs: y) { return "Yesterday" }
        let sameYear = calendar.component(.year, from: day) == calendar.component(.year, from: now)
        return sameYear ? day.formatted(.dateTime.weekday(.wide).month(.wide).day())
                        : day.formatted(.dateTime.weekday(.wide).month(.wide).day().year())
    }

    /// Time column for an event on a given list day: "All day", "9:00 AM", "until 11:00 AM", "continues"…
    static func timeLabel(_ e: CalEvent, on day: Date, calendar: Calendar = .current) -> String {
        if e.isAllDay { return "All day" }
        let next = calendar.date(byAdding: .day, value: 1, to: calendar.startOfDay(for: day))!
        let startsToday = e.start >= calendar.startOfDay(for: day)
        let endsToday = e.end <= next
        switch (startsToday, endsToday) {
        case (true, _): return Fmt.time(e.start)
        case (false, true): return "until \(Fmt.time(e.end))"
        case (false, false): return "All day"
        }
    }
}
