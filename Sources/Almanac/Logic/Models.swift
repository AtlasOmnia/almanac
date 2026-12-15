import Foundation

// Platform-neutral models. Nothing here imports EventKit/AppKit, so this layer can be shared
// with an iOS app and mirrored (with the same test fixtures) by a Windows implementation.

struct CalendarInfo: Identifiable, Hashable {
    let id: String              // device-local identifier
    var title: String
    var colorHex: String
    var sourceID: String
    var sourceTitle: String
    var writable: Bool
    /// Identifier that survives across devices (device-local IDs differ per machine).
    var stableKey: String { "\(sourceTitle)/\(title)" }
}

struct CalEvent: Identifiable, Hashable {
    var itemID: String          // device-local item identifier
    var externalID: String?     // server UID, shared across devices
    var title: String
    var start: Date
    var end: Date
    var isAllDay = false
    var location: String?
    var notes: String?
    var url: URL?
    var calendarID: String
    var attendees: [String] = []
    var attendeeEmails: [String] = []
    var isRecurring = false
    var isFree = false
    var editable = true
    var alarmMinutes: [Int] = []
    var recurrence: Recurrence?
    /// IANA zone the event was scheduled in (nil: all-day or "floating" — same clock time everywhere).
    var timeZoneID: String?

    var id: String { "\(itemID)|\(start.timeIntervalSinceReferenceDate)" }
    /// Key used for Almanac-only metadata (travel settings etc.).
    var syncKey: String { externalID ?? itemID }
    var conference: ConferenceLink? { Conferencing.detect(in: [url?.absoluteString, location, notes]) }

    func overlaps(_ s: Date, _ e: Date) -> Bool {
        start < e && (end > s || (start == end && start >= s))
    }
}

struct ReminderItem: Identifiable, Hashable {
    let id: String
    var title: String
    var due: Date?
    var dueHasTime: Bool
    var listID: String
    var colorHex: String
    var notes: String? = nil
}

// MARK: - Travel time

enum Transport: String, Codable, CaseIterable, Identifiable {
    case driving, transit, walking
    var id: Self { self }
    var symbol: String {
        switch self {
        case .driving: "car.fill"
        case .transit: "tram.fill"
        case .walking: "figure.walk"
        }
    }
    var label: String {
        switch self {
        case .driving: "Driving"
        case .transit: "Transit"
        case .walking: "Walking"
        }
    }
}

struct TravelSetting: Codable, Hashable {
    enum Mode: String, Codable, CaseIterable { case none, fixed, automatic }
    var mode: Mode = .none
    var fixedMinutes = 30
    var transport: Transport = .driving
    var leaveAlert = true
    var blockInCalendar = false
    var blockEventItemID: String?
    /// The leave-by alert Almanac added (minutes before start), so it isn't mistaken for the event's own alert.
    var leaveAlarmMinutes: Int?

    static let fixedChoices = [5, 10, 15, 20, 30, 45, 60, 90, 120]
}

struct TravelEstimate: Equatable {
    let minutes: Int
    let transport: Transport
    let origin: String?
    let automatic: Bool
}

enum TravelPlanner {
    private static let virtualHints = ["zoom", "teams", "meet.google", "webex", "facetime", "online", "virtual", "remote", "http://", "https://"]

    static func looksVirtual(_ location: String) -> Bool {
        let l = location.lowercased()
        return virtualHints.contains { l.contains($0) }
    }

    static func needsTravel(_ e: CalEvent) -> Bool {
        guard !e.isAllDay, let loc = e.location?.trimmingCharacters(in: .whitespaces), !loc.isEmpty else { return false }
        return !looksVirtual(loc)
    }

    /// Where you're coming from: the latest in-person event that ends shortly before, else home.
    static func origin(for event: CalEvent, dayEvents: [CalEvent], home: String?, maxGapHours: Double = 3) -> String? {
        let prior = previousEvent(for: event, dayEvents: dayEvents, maxGapHours: maxGapHours)
        if let loc = prior?.location, loc.caseInsensitiveCompare(event.location ?? "") != .orderedSame { return loc }
        if prior != nil { return nil } // already there
        let h = home?.trimmingCharacters(in: .whitespaces) ?? ""
        return h.isEmpty ? nil : h
    }

    /// The in-person event `origin` starts from, if any (nil: start from home).
    static func previousEvent(for event: CalEvent, dayEvents: [CalEvent], maxGapHours: Double = 3) -> CalEvent? {
        dayEvents
            .filter { $0.id != event.id && needsTravel($0) && $0.end <= event.start
                && event.start.timeIntervalSince($0.end) <= maxGapHours * 3600 }
            .max { $0.end < $1.end }
    }

    static func leaveBy(_ e: CalEvent, minutes: Int) -> Date {
        e.start.addingTimeInterval(TimeInterval(-minutes * 60))
    }
}

// MARK: - Drag math

enum DragMath {
    static func snappedMinutes(_ raw: Double, step: Int = 15) -> Int {
        Int((raw / Double(step)).rounded()) * step
    }

    /// New (start, end) after dragging an event by `minutes` and `days`; keeps duration.
    static func moved(start: Date, end: Date, minutes: Int, days: Int, calendar: Calendar = .current) -> (Date, Date) {
        let s = (calendar.date(byAdding: .day, value: days, to: start) ?? start).addingTimeInterval(TimeInterval(minutes * 60))
        return (s, s.addingTimeInterval(end.timeIntervalSince(start)))
    }

    /// New end after dragging the bottom edge; never shorter than `minimum` minutes.
    static func resized(start: Date, end: Date, minutes: Int, minimum: Int = 15) -> Date {
        max(end.addingTimeInterval(TimeInterval(minutes * 60)), start.addingTimeInterval(TimeInterval(minimum * 60)))
    }

    /// Moves an event to another day, keeping its time of day.
    static func movedToDay(start: Date, end: Date, day: Date, calendar: Calendar = .current) -> (Date, Date) {
        let days = calendar.dateComponents([.day], from: calendar.startOfDay(for: start), to: calendar.startOfDay(for: day)).day ?? 0
        return moved(start: start, end: end, minutes: 0, days: days, calendar: calendar)
    }
}

// MARK: - iCalendar invitations

enum ICS {
    static func invitation(uid: String, title: String, start: Date, end: Date, allDay: Bool,
                           location: String?, notes: String?, url: URL?,
                           organizerName: String?, organizerEmail: String?, attendees: [String],
                           now: Date = Date(), calendar: Calendar = .current) -> String {
        var lines = [
            "BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//Almanac//Personal Calendar//EN",
            "CALSCALE:GREGORIAN", "METHOD:REQUEST", "BEGIN:VEVENT",
            "UID:\(uid)", "DTSTAMP:\(utc(now))", "SEQUENCE:0", "STATUS:CONFIRMED",
        ]
        if allDay {
            let endDay = max(calendar.startOfDay(for: end.addingTimeInterval(-1)), calendar.startOfDay(for: start))
            lines.append("DTSTART;VALUE=DATE:\(dateOnly(start, calendar))")
            lines.append("DTEND;VALUE=DATE:\(dateOnly(calendar.date(byAdding: .day, value: 1, to: endDay)!, calendar))")
        } else {
            lines.append("DTSTART:\(utc(start))")
            lines.append("DTEND:\(utc(end))")
        }
        lines.append("SUMMARY:\(escape(title))")
        if let location, !location.isEmpty { lines.append("LOCATION:\(escape(location))") }
        if let notes, !notes.isEmpty { lines.append("DESCRIPTION:\(escape(notes))") }
        if let url { lines.append("URL:\(url.absoluteString)") }
        if let organizerEmail, !organizerEmail.isEmpty {
            let cn = organizerName.map { ";CN=\(quoted($0))" } ?? ""
            lines.append("ORGANIZER\(cn):mailto:\(organizerEmail)")
        }
        for a in attendees where a.contains("@") {
            lines.append("ATTENDEE;ROLE=REQ-PARTICIPANT;PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:\(a)")
        }
        lines += ["END:VEVENT", "END:VCALENDAR"]
        return lines.map(fold).joined(separator: "\r\n") + "\r\n"
    }

    static func escape(_ s: String) -> String {
        s.replacingOccurrences(of: "\\", with: "\\\\")
            .replacingOccurrences(of: ";", with: "\\;")
            .replacingOccurrences(of: ",", with: "\\,")
            .replacingOccurrences(of: "\r\n", with: "\\n")
            .replacingOccurrences(of: "\n", with: "\\n")
    }

    private static func quoted(_ s: String) -> String { "\"\(s.replacingOccurrences(of: "\"", with: "'"))\"" }

    /// RFC 5545 line folding at 75 octets.
    static func fold(_ line: String) -> String {
        var out = ""
        var count = 0
        for ch in line {
            let n = String(ch).utf8.count
            if count + n > 75 {
                out += "\r\n "
                count = 1
            }
            out.append(ch)
            count += n
        }
        return out
    }

    static func utc(_ d: Date) -> String {
        var c = Calendar(identifier: .gregorian)
        c.timeZone = TimeZone(identifier: "UTC")!
        let p = c.dateComponents([.year, .month, .day, .hour, .minute, .second], from: d)
        return String(format: "%04d%02d%02dT%02d%02d%02dZ", p.year!, p.month!, p.day!, p.hour!, p.minute!, p.second!)
    }

    static func dateOnly(_ d: Date, _ calendar: Calendar) -> String {
        let p = calendar.dateComponents([.year, .month, .day], from: d)
        return String(format: "%04d%02d%02d", p.year!, p.month!, p.day!)
    }
}

enum ViewMode: String, CaseIterable, Identifiable {
    case day = "Day", week = "Week", days = "Days", month = "Month", year = "Year", list = "List"
    var id: Self { self }
}
