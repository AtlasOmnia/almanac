import Foundation

// §8 Time zone per event (DEVELOPMENT.md). Platform-neutral; fixture Sync/fixtures/timezone-cases.json.

enum EventTimeZone {
    /// Zones offered first in pickers, by commonly used city name. Any IANA identifier is accepted elsewhere.
    static let common: [(id: String, city: String)] = [
        ("Pacific/Honolulu", "Honolulu"), ("America/Anchorage", "Anchorage"), ("America/Los_Angeles", "Los Angeles"),
        ("America/Denver", "Denver"), ("America/Phoenix", "Phoenix"), ("America/Chicago", "Chicago"),
        ("America/New_York", "New York"), ("America/Puerto_Rico", "San Juan"), ("America/Halifax", "Halifax"),
        ("America/Mexico_City", "Mexico City"), ("America/Bogota", "Bogotá"), ("America/Sao_Paulo", "São Paulo"),
        ("America/Argentina/Buenos_Aires", "Buenos Aires"), ("Atlantic/Reykjavik", "Reykjavík"), ("Europe/London", "London"),
        ("Europe/Lisbon", "Lisbon"), ("Europe/Madrid", "Madrid"), ("Europe/Paris", "Paris"), ("Europe/Berlin", "Berlin"),
        ("Europe/Rome", "Rome"), ("Europe/Athens", "Athens"), ("Africa/Cairo", "Cairo"), ("Africa/Johannesburg", "Johannesburg"),
        ("Africa/Lagos", "Lagos"), ("Europe/Istanbul", "Istanbul"), ("Europe/Moscow", "Moscow"), ("Asia/Dubai", "Dubai"),
        ("Asia/Kolkata", "Mumbai / Delhi"), ("Asia/Bangkok", "Bangkok"), ("Asia/Singapore", "Singapore"),
        ("Asia/Shanghai", "Shanghai"), ("Asia/Hong_Kong", "Hong Kong"), ("Asia/Manila", "Manila"), ("Asia/Seoul", "Seoul"),
        ("Asia/Tokyo", "Tokyo"), ("Australia/Perth", "Perth"), ("Australia/Sydney", "Sydney"), ("Pacific/Auckland", "Auckland"),
        ("UTC", "UTC"),
    ]

    /// City label for a zone: the common name if known, else the last identifier component ("Kathmandu").
    static func city(_ id: String) -> String {
        common.first { $0.id == id }?.city
            ?? id.split(separator: "/").last.map { $0.replacingOccurrences(of: "_", with: " ") } ?? id
    }

    /// Whether to show an event's own zone next to its time: only when it has one and its clock differs from the
    /// viewer's at that moment (same offset → no label, e.g. New York vs Toronto).
    static func needsLabel(eventZone: String?, viewer: TimeZone, at date: Date) -> Bool {
        guard let id = eventZone, let tz = TimeZone(identifier: id) else { return false }
        return tz.secondsFromGMT(for: date) != viewer.secondsFromGMT(for: date)
    }

    /// The same wall-clock time in another zone: 9:00 in New York → 9:00 in Los Angeles. Used when the user changes
    /// an event's zone in the editor (the times they typed stay as typed). A time skipped by spring-forward moves
    /// forward an hour; a repeated fall-back time resolves to its first occurrence.
    static func keepWallClock(_ date: Date, from: TimeZone, to: TimeZone) -> Date {
        var src = Calendar(identifier: .gregorian); src.timeZone = from
        var dst = Calendar(identifier: .gregorian); dst.timeZone = to
        let c = src.dateComponents([.year, .month, .day, .hour, .minute, .second], from: date)
        return dst.date(from: c)!
    }

    /// "9:00 – 10:00 AM PST"-style range in the event's zone.
    static func range(start: Date, end: Date, zone: TimeZone) -> String {
        "\(Fmt.time(start, tz: zone)) – \(Fmt.time(end, tz: zone)) \(abbreviation(zone, at: start))"
    }

    static func abbreviation(_ zone: TimeZone, at date: Date) -> String {
        let a = zone.abbreviation(for: date) ?? zone.identifier
        return a.hasPrefix("GMT") && a.count > 3 ? "\(city(zone.identifier)) (\(a))" : a
    }

    /// Offset text "UTC−5", "UTC+5:30".
    static func offsetLabel(_ zone: TimeZone, at date: Date) -> String {
        let s = zone.secondsFromGMT(for: date)
        let sign = s < 0 ? "−" : "+"
        let h = abs(s) / 3600, m = abs(s) % 3600 / 60
        return s == 0 ? "UTC" : "UTC\(sign)\(h)" + (m == 0 ? "" : ":" + String(format: "%02d", m))
    }
}

// MARK: - Bridge dates (DEVELOPMENT.md, "Dates and time zones")

/// Dates in Hermes bridge requests. A date alone ("2026-11-05") is a day on this Mac's calendar, never an instant, so
/// it can't slip a day when the event has its own zone. A date-time with an offset is exact. One without an offset is a
/// wall clock in the event's zone (else this Mac's). A time skipped by spring-forward moves forward an hour; a repeated
/// fall-back time resolves to its first occurrence (as `EventTimeZone.keepWallClock`).
enum BridgeDates {
    struct Value: Equatable {
        let date: Date
        let hasTime: Bool
    }

    struct Problem: Error, Equatable {
        let message: String
    }

    /// `calendar` supplies this Mac's days and zone; `zone` (if any) is where wall-clock times are read.
    static func parse(_ value: Any?, zone: TimeZone? = nil, calendar: Calendar = .current) -> Value? {
        guard let s = (value as? String)?.trimmingCharacters(in: .whitespaces), !s.isEmpty, s.count <= 64 else { return nil }
        let full = ISO8601DateFormatter()
        full.formatOptions = [.withInternetDateTime]
        if let d = full.date(from: s) { return Value(date: d, hasTime: true) }
        full.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        if let d = full.date(from: s) { return Value(date: d, hasTime: true) }
        // yyyy-MM-dd, optionally followed by T/space HH:mm[:ss]
        let c = Array(s.utf8)
        func num(_ from: Int, _ len: Int) -> Int? {
            guard from + len <= c.count else { return nil }
            var v = 0
            for b in c[from..<(from + len)] { guard (48...57).contains(b) else { return nil }; v = v * 10 + Int(b - 48) }
            return v
        }
        guard [10, 16, 19].contains(c.count), c[4] == UInt8(ascii: "-"), c[7] == UInt8(ascii: "-"),
              let y = num(0, 4), let mo = num(5, 2), let d = num(8, 2), (1...12).contains(mo), (1...31).contains(d) else { return nil }
        var comps = DateComponents(year: y, month: mo, day: d)
        var cal = calendar
        if c.count > 10 {
            guard c[10] == UInt8(ascii: "T") || c[10] == UInt8(ascii: " "), c[13] == UInt8(ascii: ":"),
                  let h = num(11, 2), let mi = num(14, 2), h < 24, mi < 60 else { return nil }
            var sec = 0
            if c.count == 19 {
                guard c[16] == UInt8(ascii: ":"), let v = num(17, 2), v < 60 else { return nil }
                sec = v
            }
            comps.hour = h; comps.minute = mi; comps.second = sec
            if let zone { cal.timeZone = zone }
        }
        guard let date = cal.date(from: comps) else { return nil }
        let back = cal.dateComponents([.year, .month, .day], from: date)
        guard back.year == y, back.month == mo, back.day == d else { return nil }   // no Feb 30
        return Value(date: date, hasTime: c.count > 10)
    }

    /// "yyyy-MM-dd" of `date` on `calendar`.
    static func day(_ date: Date, calendar: Calendar = .current) -> String {
        let c = calendar.dateComponents([.year, .month, .day], from: date)
        return String(format: "%04d-%02d-%02d", c.year ?? 0, c.month ?? 0, c.day ?? 0)
    }

    /// Start of the last day an event covers. EventKit ends all-day events at 23:59:59 on their last day; an end
    /// exactly at a midnight after the start (an exclusive end, or a timed event ending at midnight) belongs to the day before.
    static func lastDayStart(start: Date, end: Date, calendar: Calendar = .current) -> Date {
        let first = calendar.startOfDay(for: start)
        let endDay = calendar.startOfDay(for: end)
        let last = end > start && endDay == end ? calendar.date(byAdding: .day, value: -1, to: endDay)! : endDay
        return max(first, last)
    }

    /// First and last day (inclusive) of an all-day event, as "yyyy-MM-dd" on this Mac's calendar.
    static func allDayDays(start: Date, end: Date, calendar: Calendar = .current) -> (first: String, last: String) {
        (day(start, calendar: calendar), day(lastDayStart(start: start, end: end, calendar: calendar), calendar: calendar))
    }

    /// End of a request's search window: a date alone includes that whole day.
    static func inclusiveEnd(_ v: Value, calendar: Calendar = .current) -> Date {
        v.hasTime ? v.date : calendar.date(byAdding: .day, value: 1, to: calendar.startOfDay(for: v.date))!
    }

    /// The event before a change.
    struct Existing: Equatable {
        var start: Date
        var end: Date
        var allDay: Bool
        var zone: TimeZone?
    }

    /// The event's times after a change. All-day events run from their first day's midnight to 23:59:59 on their last
    /// day (EventKit's own form, which no reading can take for the next day) and have no zone. `zoneID` nil on a timed
    /// event = floating.
    struct Times: Equatable {
        var start: Date
        var end: Date
        var allDay: Bool
        var zoneID: String?
    }

    /// Start, end, all-day and zone from request fields (`start`, `end`, `durationMinutes`, `allDay`, `timeZone`).
    /// `existing` nil = a new event. New timed events get this Mac's zone unless `timeZone` names another (or null for
    /// floating), so the zone is always explicit. A date alone means all day; it is refused on a timed event.
    static func resolve(_ f: [String: Any], existing x: Existing?, calendar cal: Calendar = .current) throws -> Times {
        enum Choice { case keep, set(TimeZone), floating }
        var choice = Choice.keep
        if let z = f["timeZone"] as? String, !z.isEmpty {
            guard let tz = TimeZone(identifier: z) else {
                throw Problem(message: "Unknown time zone \"\(z)\". Use an IANA name like America/Los_Angeles.")
            }
            choice = .set(tz)
        } else if f["timeZone"] is NSNull || (f["timeZone"] as? String) == "" {
            choice = .floating
        }
        func value(_ key: String, zone: TimeZone?) throws -> Value? {
            guard let raw = f[key], !(raw is NSNull) else { return nil }
            guard let v = parse(raw, zone: zone, calendar: cal) else {
                throw Problem(message: "\(key) must be a date (2026-11-05) or an ISO 8601 date-time (2026-11-05T09:00:00-05:00).")
            }
            return v
        }
        let s0 = try value("start", zone: nil), e0 = try value("end", zone: nil)
        let allDay = f["allDay"] as? Bool ?? x?.allDay ?? (s0?.hasTime == false)
        if !allDay, s0?.hasTime == false || e0?.hasTime == false {
            throw Problem(message: "A date alone means all day. Give a time (2026-11-05T09:00) or set allDay to true.")
        }
        guard x != nil || s0 != nil else { throw Problem(message: "A start date/time is required (ISO 8601).") }
        let zone: TimeZone?
        switch choice {
        case _ where allDay: zone = nil
        case let .set(tz): zone = tz
        case .floating: zone = nil
        case .keep: zone = x.map { $0.allDay ? cal.timeZone : $0.zone } ?? cal.timeZone
        }
        let mins = (f["durationMinutes"] as? Int).flatMap { $0 > 0 ? $0 : nil }
        if let x, s0 == nil, e0 == nil, mins == nil, allDay == x.allDay {
            return Times(start: x.start, end: x.end, allDay: allDay, zoneID: zone?.identifier)   // only the zone may change
        }
        var start: Date, end: Date
        if allDay {
            // Days, not instants: read in this Mac's calendar whatever the event's zone.
            start = cal.startOfDay(for: s0?.date ?? x!.start)
            let lastDay: Date
            if let e0 {
                lastDay = cal.startOfDay(for: e0.date)
            } else if let mins {
                lastDay = cal.date(byAdding: .day, value: max(1, Int((Double(mins) / 1440).rounded(.up))) - 1, to: start)!
            } else if let x {
                // Keep the number of days (not hours, which a DST change in between would shift by one).
                let first = cal.startOfDay(for: x.start), last = lastDayStart(start: x.start, end: x.end, calendar: cal)
                lastDay = cal.date(byAdding: .day, value: cal.dateComponents([.day], from: first, to: last).day ?? 0, to: start)!
            } else {
                lastDay = start
            }
            if lastDay < start { throw Problem(message: "The end is before the start.") }
            end = cal.date(byAdding: .day, value: 1, to: lastDay)!.addingTimeInterval(-1)
        } else {
            let s = try value("start", zone: zone), e = try value("end", zone: zone)   // wall clocks in the event's zone
            start = s?.date ?? x!.start
            if let e {
                end = e.date
            } else if let mins {
                end = start.addingTimeInterval(TimeInterval(mins * 60))
            } else if let x, !x.allDay {
                end = start.addingTimeInterval(x.end.timeIntervalSince(x.start))   // keep the length
            } else {
                end = start.addingTimeInterval(3600)
            }
        }
        if end < start { throw Problem(message: "The end is before the start.") }
        return Times(start: start, end: end, allDay: allDay, zoneID: zone?.identifier)
    }
}
