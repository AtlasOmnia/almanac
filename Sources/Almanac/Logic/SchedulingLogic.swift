import Foundation

// §3 Group scheduling and free/busy (DEVELOPMENT.md). Platform-neutral.
// Fixture: Sync/fixtures/scheduling-cases.json.

/// Someone's busy times, from this device's calendars or supplied by a plugin (e.g. Google free/busy via Hermes).
struct PersonBusy: Equatable {
    var who: String
    var busy: [DateInterval]
}

enum GroupScheduling {
    static let maxProposedTimes = 6

    /// Start times when everyone is free for `durationMinutes`, inside working hours on `days`, stepping by
    /// `stepMinutes` from the start of each free gap (gaps are aligned to the step).
    static func candidates(people: [PersonBusy], days: [Date], startHour: Int, endHour: Int, durationMinutes: Int,
                           stepMinutes: Int = 30, now: Date, calendar: Calendar) -> [DateInterval] {
        let duration = TimeInterval(max(5, durationMinutes) * 60)
        let step = TimeInterval(max(5, stepMinutes) * 60)
        let busy = merge(people.flatMap(\.busy))
        let free = Availability.freeSlots(busy: busy, days: days, startHour: startHour, endHour: endHour,
                                          minimumMinutes: max(5, durationMinutes), now: now, calendar: calendar)
        var out: [DateInterval] = []
        for gap in free {
            // align to the step on the wall clock (e.g. :00/:30)
            let dayStart = calendar.startOfDay(for: gap.start)
            let offset = gap.start.timeIntervalSince(dayStart)
            var s = dayStart.addingTimeInterval((offset / step).rounded(.up) * step)
            while s.addingTimeInterval(duration) <= gap.end {
                out.append(DateInterval(start: s, duration: duration))
                s = s.addingTimeInterval(step)
            }
        }
        return out
    }

    /// Picks up to `limit` times spread across days: earliest time of each day first, then later times.
    static func suggest(_ candidates: [DateInterval], limit: Int = maxProposedTimes, calendar: Calendar) -> [DateInterval] {
        var byDay: [Date: [DateInterval]] = [:]
        for c in candidates { byDay[calendar.startOfDay(for: c.start), default: []].append(c) }
        let days = byDay.keys.sorted()
        var picked: [DateInterval] = []
        var round = 0
        while picked.count < limit {
            var added = false
            for d in days {
                guard let list = byDay[d], round < list.count else { continue }
                // in later rounds prefer times at least 2 h after the previous pick that day
                let earlier = picked.filter { calendar.isDate($0.start, inSameDayAs: d) }
                if let next = list.first(where: { c in !picked.contains(c) && earlier.allSatisfy { abs(c.start.timeIntervalSince($0.start)) >= 7200 } }) {
                    picked.append(next)
                    added = true
                    if picked.count == limit { break }
                }
            }
            round += 1
            if !added { break }
        }
        // not enough spread-out times: fill with the earliest remaining ones
        for c in candidates where picked.count < limit && !picked.contains(c) { picked.append(c) }
        return picked.sorted { $0.start < $1.start }
    }

    /// Union of overlapping/touching intervals.
    static func merge(_ intervals: [DateInterval]) -> [DateInterval] {
        let sorted = intervals.filter { $0.duration >= 0 }.sorted { $0.start < $1.start }
        var out: [DateInterval] = []
        for i in sorted {
            if let last = out.last, i.start <= last.end {
                out[out.count - 1] = DateInterval(start: last.start, end: max(last.end, i.end))
            } else {
                out.append(i)
            }
        }
        return out
    }

    /// Text to paste into a message: "Proposed times for Design review (EST): …".
    static func proposalText(title: String, times: [DateInterval], zone: TimeZone = .current) -> String {
        var cal = Calendar.current
        cal.timeZone = zone
        let lines = times.map { t in
            "• \(t.start.formatted(Date.FormatStyle(date: .abbreviated, time: .omitted, timeZone: zone).weekday(.abbreviated))), "
                + "\(Fmt.time(t.start, tz: zone)) – \(Fmt.time(t.end, tz: zone))"
        }
        let abbr = zone.abbreviation(for: times.first?.start ?? Date()) ?? zone.identifier
        return "Proposed times for \(title.isEmpty ? "our meeting" : title) (\(abbr)):\n" + lines.joined(separator: "\n")
            + "\nLet me know which works."
    }
}

/// A set of tentative "Hold" events for one meeting until one time is confirmed (per device; holds are real
/// events, so other devices see them as normal tentative events).
struct Proposal: Codable, Identifiable, Hashable {
    struct Hold: Codable, Hashable {
        var itemID: String
        var start: Date
        var end: Date
    }

    var id = UUID()
    var title: String
    var durationMinutes: Int
    var attendees: [String] = []
    var location = ""
    var calendarID: String?
    var holds: [Hold] = []
    var created = Date()

    static let holdPrefix = "Hold: "

    static func holdTitle(_ title: String) -> String { holdPrefix + (title.isEmpty ? "Meeting" : title) }

    static func holdNotes(_ p: Proposal, count: Int) -> String {
        "Almanac held time (\(count) proposed). Confirm one from its menu and the others are removed.\nproposal:\(p.id.uuidString.lowercased())"
    }

    /// Proposal id written into a hold's notes, if any.
    static func id(inNotes notes: String?) -> UUID? {
        guard let n = notes, let r = n.range(of: "proposal:") else { return nil }
        return UUID(uuidString: String(n[r.upperBound...].prefix(36)))
    }
}
