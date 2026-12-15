import Foundation

// §9 Event templates (DEVELOPMENT.md). Platform-neutral; synced as `template:<uuid>` records.
// Fixture: Sync/fixtures/template-cases.json.

struct EventTemplate: Codable, Identifiable, Hashable {
    var id = UUID()
    /// Shown in menus ("Gym", "1:1").
    var name: String
    var title: String
    var durationMinutes = 60
    var allDay = false
    var location = ""
    var notes = ""
    var url = ""
    /// CalendarInfo.stableKey ("Account/Calendar"); nil or unknown → default calendar.
    var calendarKey: String?
    var alertMinutes: Int?
    /// Fixed start time "HH:mm" (e.g. "18:00"); nil → the time you picked, or the next hour.
    var startTime: String?
    /// IANA zone; nil → this device's zone.
    var timeZoneID: String?

    static let maxDurationMinutes = 20_160   // 14 days

    /// Sync payload: everything but the id (the id is in the record id).
    struct Payload: Codable, Equatable {
        var name: String
        var title: String
        var durationMinutes: Int
        var allDay: Bool
        var location: String
        var notes: String
        var url: String
        var calendarKey: String?
        var alertMinutes: Int?
        var startTime: String?
        var timeZoneID: String?
    }

    var payload: Payload {
        Payload(name: name, title: title, durationMinutes: durationMinutes, allDay: allDay, location: location, notes: notes,
                url: url, calendarKey: calendarKey, alertMinutes: alertMinutes, startTime: startTime, timeZoneID: timeZoneID)
    }

    init(id: UUID = UUID(), name: String, title: String, durationMinutes: Int = 60, allDay: Bool = false, location: String = "",
         notes: String = "", url: String = "", calendarKey: String? = nil, alertMinutes: Int? = nil,
         startTime: String? = nil, timeZoneID: String? = nil) {
        self.id = id; self.name = name; self.title = title; self.durationMinutes = durationMinutes; self.allDay = allDay
        self.location = location; self.notes = notes; self.url = url; self.calendarKey = calendarKey
        self.alertMinutes = alertMinutes; self.startTime = startTime; self.timeZoneID = timeZoneID
        sanitize()
    }

    init(id: UUID, payload p: Payload) {
        self.init(id: id, name: p.name, title: p.title, durationMinutes: p.durationMinutes, allDay: p.allDay, location: p.location,
                  notes: p.notes, url: p.url, calendarKey: p.calendarKey, alertMinutes: p.alertMinutes,
                  startTime: p.startTime, timeZoneID: p.timeZoneID)
    }

    /// Clamps values from other devices / old versions into range.
    mutating func sanitize() {
        name = String(name.trimmingCharacters(in: .whitespacesAndNewlines).prefix(80))
        if name.isEmpty { name = title.isEmpty ? "Template" : String(title.prefix(80)) }
        durationMinutes = min(max(durationMinutes, 5), Self.maxDurationMinutes)
        if let a = alertMinutes, a < 0 || a > 40_320 { alertMinutes = nil }
        if let t = startTime, Self.parseTime(t) == nil { startTime = nil }
        if let z = timeZoneID, TimeZone(identifier: z) == nil { timeZoneID = nil }
    }

    static func parseTime(_ s: String) -> (hour: Int, minute: Int)? {
        let parts = s.split(separator: ":")
        guard parts.count == 2, let h = Int(parts[0]), let m = Int(parts[1]), (0...23).contains(h), (0...59).contains(m),
              parts[0].count == 2, parts[1].count == 2 else { return nil }
        return (h, m)
    }

    /// Start and end for a new event from this template.
    /// - anchor: the day (or slot) the user chose. `anchorHasTime` = a time slot was clicked.
    /// Fixed `startTime` wins over a clicked time; otherwise the clicked time, else the next whole hour after `now`
    /// when the anchor is today, else 9:00. Times are in the template's zone (or `calendar`'s).
    func times(anchor: Date, anchorHasTime: Bool, now: Date = Date(), calendar base: Calendar = .current) -> (start: Date, end: Date) {
        var cal = base
        if let z = timeZoneID, let tz = TimeZone(identifier: z) { cal.timeZone = tz }
        let day = cal.startOfDay(for: anchor)
        if allDay {
            let days = max(1, Int((Double(durationMinutes) / 1440).rounded(.up)))
            return (day, cal.date(byAdding: .day, value: days, to: day)!)
        }
        let start: Date
        if let t = startTime.flatMap(Self.parseTime) {
            start = cal.date(bySettingHour: t.hour, minute: t.minute, second: 0, of: day)!
        } else if anchorHasTime {
            start = anchor
        } else if cal.isDate(day, inSameDayAs: now) {
            let hourStart = cal.dateInterval(of: .hour, for: now)!.start
            start = cal.date(byAdding: .hour, value: 1, to: hourStart)!
        } else {
            start = cal.date(bySettingHour: 9, minute: 0, second: 0, of: day)!
        }
        return (start, start.addingTimeInterval(TimeInterval(durationMinutes * 60)))
    }

    /// A template made from an existing event ("Save as Template").
    static func from(_ e: CalEvent, calendarKey: String?, calendar: Calendar = .current) -> EventTemplate {
        var cal = calendar
        if let z = e.timeZoneID, let tz = TimeZone(identifier: z) { cal.timeZone = tz }
        let c = cal.dateComponents([.hour, .minute], from: e.start)
        let minutes = e.isAllDay
            ? max(1, cal.dateComponents([.day], from: cal.startOfDay(for: e.start), to: cal.startOfDay(for: e.end)).day ?? 1) * 1440
            : Int(e.end.timeIntervalSince(e.start) / 60)
        return EventTemplate(name: e.title, title: e.title, durationMinutes: minutes, allDay: e.isAllDay,
                             location: e.location ?? "", notes: e.notes ?? "", url: e.url?.absoluteString ?? "",
                             calendarKey: calendarKey, alertMinutes: e.alarmMinutes.first,
                             startTime: e.isAllDay ? nil : String(format: "%02d:%02d", c.hour ?? 9, c.minute ?? 0),
                             timeZoneID: e.isAllDay ? nil : e.timeZoneID)
    }
}
