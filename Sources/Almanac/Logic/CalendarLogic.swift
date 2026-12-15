import Foundation

// MARK: - Date helpers

extension Calendar {
    func startOfWeek(for date: Date) -> Date { dateInterval(of: .weekOfYear, for: date)?.start ?? startOfDay(for: date) }
    func startOfMonth(for date: Date) -> Date { dateInterval(of: .month, for: date)?.start ?? startOfDay(for: date) }

    func weekDays(for date: Date) -> [Date] {
        let s = startOfWeek(for: date)
        return (0..<7).compactMap { self.date(byAdding: .day, value: $0, to: s) }
    }

    /// 6 x 7 grid covering the month that contains `date`.
    func monthGrid(for date: Date) -> [Date] {
        let s = startOfWeek(for: startOfMonth(for: date))
        return (0..<42).compactMap { self.date(byAdding: .day, value: $0, to: s) }
    }

    var orderedVeryShortWeekdaySymbols: [String] { rotate(veryShortWeekdaySymbols) }
    var orderedShortWeekdaySymbols: [String] { rotate(shortWeekdaySymbols) }

    private func rotate(_ s: [String]) -> [String] {
        let f = (firstWeekday - 1) % s.count
        return Array(s[f...] + s[..<f])
    }
}

extension Date {
    static var nextHour: Date {
        Calendar.current.nextDate(after: Date(), matching: DateComponents(minute: 0), matchingPolicy: .nextTime) ?? Date()
    }
}

// MARK: - Formatting

enum Fmt {
    static func time(_ d: Date, tz: TimeZone? = nil) -> String {
        var style = Date.FormatStyle(date: .omitted, time: .shortened)
        if let tz { style.timeZone = tz }
        return d.formatted(style)
    }

    static func day(_ d: Date) -> String {
        d.formatted(.dateTime.weekday(.abbreviated).month(.abbreviated).day())
    }

    static func range(start: Date, end: Date, allDay: Bool, calendar: Calendar = .current) -> String {
        if allDay {
            let last = end > start ? end.addingTimeInterval(-1) : start
            return calendar.isDate(start, inSameDayAs: last)
                ? "\(day(start)) · All day"
                : "\(day(start)) – \(day(last)) · All day"
        }
        if calendar.isDate(start, inSameDayAs: end) {
            return "\(day(start)) · \(time(start)) – \(time(end))"
        }
        return "\(day(start)) \(time(start)) – \(day(end)) \(time(end))"
    }
}

// MARK: - Overlapping event layout

struct LayoutSlot: Equatable {
    let column: Int
    let columnCount: Int
}

enum EventLayout {
    /// Assigns side-by-side columns to overlapping intervals (like a day view).
    static func columns(for intervals: [(start: Double, end: Double)]) -> [LayoutSlot] {
        var result = Array(repeating: LayoutSlot(column: 0, columnCount: 1), count: intervals.count)
        let order = intervals.indices.sorted {
            intervals[$0].start == intervals[$1].start
                ? intervals[$0].end > intervals[$1].end
                : intervals[$0].start < intervals[$1].start
        }
        var columnEnds: [Double] = []
        var cluster: [(idx: Int, col: Int)] = []
        var clusterEnd = -Double.infinity

        func flush() {
            for c in cluster { result[c.idx] = LayoutSlot(column: c.col, columnCount: max(1, columnEnds.count)) }
            cluster = []
            columnEnds = []
        }

        for i in order {
            let iv = intervals[i]
            if iv.start >= clusterEnd {
                flush()
                clusterEnd = -Double.infinity
            }
            let col: Int
            if let free = columnEnds.firstIndex(where: { $0 <= iv.start }) {
                columnEnds[free] = iv.end
                col = free
            } else {
                columnEnds.append(iv.end)
                col = columnEnds.count - 1
            }
            cluster.append((i, col))
            clusterEnd = max(clusterEnd, iv.end)
        }
        flush()
        return result
    }
}

// MARK: - Availability

struct FreeSlot: Equatable {
    let start: Date
    let end: Date
}

enum Availability {
    static func freeSlots(busy: [DateInterval], days: [Date], startHour: Int, endHour: Int,
                          minimumMinutes: Int, now: Date, calendar: Calendar) -> [FreeSlot] {
        var result: [FreeSlot] = []
        let minimum = TimeInterval(minimumMinutes * 60)
        let sortedBusy = busy.sorted { $0.start < $1.start }

        for day in days {
            let d0 = calendar.startOfDay(for: day)
            guard var cursor = calendar.date(byAdding: .hour, value: startHour, to: d0),
                  let windowEnd = calendar.date(byAdding: .hour, value: endHour, to: d0),
                  windowEnd > cursor else { continue }
            if now > cursor {
                // round "now" up to the next quarter hour
                let q = 15.0 * 60
                cursor = Date(timeIntervalSinceReferenceDate: (now.timeIntervalSinceReferenceDate / q).rounded(.up) * q)
            }
            guard cursor < windowEnd else { continue }

            for b in sortedBusy where b.end > cursor && b.start < windowEnd {
                if b.start > cursor, b.start.timeIntervalSince(cursor) >= minimum {
                    result.append(FreeSlot(start: cursor, end: b.start))
                }
                cursor = max(cursor, b.end)
                if cursor >= windowEnd { break }
            }
            if cursor < windowEnd, windowEnd.timeIntervalSince(cursor) >= minimum {
                result.append(FreeSlot(start: cursor, end: windowEnd))
            }
        }
        return result
    }

    static func format(_ slots: [FreeSlot], calendar: Calendar = .current) -> String {
        guard !slots.isEmpty else { return "No free time in this range." }
        var lines: [String] = []
        var currentDay: Date?
        var parts: [String] = []
        for slot in slots {
            let d = calendar.startOfDay(for: slot.start)
            if d != currentDay {
                if let currentDay { lines.append("\(Fmt.day(currentDay)): " + parts.joined(separator: ", ")) }
                currentDay = d
                parts = []
            }
            parts.append("\(Fmt.time(slot.start, tz: calendar.timeZone)) – \(Fmt.time(slot.end, tz: calendar.timeZone))")
        }
        if let currentDay { lines.append("\(Fmt.day(currentDay)): " + parts.joined(separator: ", ")) }
        return lines.joined(separator: "\n")
    }
}

// MARK: - Video-call links

struct ConferenceLink: Equatable {
    let service: String
    let url: URL
}

enum Conferencing {
    static let services: [(domain: String, name: String)] = [
        ("zoom.us", "Zoom"), ("meet.google.com", "Google Meet"),
        ("teams.microsoft.com", "Microsoft Teams"), ("teams.live.com", "Microsoft Teams"),
        ("webex.com", "Webex"), ("facetime.apple.com", "FaceTime"), ("whereby.com", "Whereby"),
        ("gotomeeting.com", "GoTo Meeting"), ("chime.aws", "Amazon Chime"), ("discord.gg", "Discord"),
    ]

    static func detect(in texts: [String?]) -> ConferenceLink? {
        guard let detector = try? NSDataDetector(types: NSTextCheckingResult.CheckingType.link.rawValue) else { return nil }
        for case let text? in texts {
            let ns = text as NSString
            for m in detector.matches(in: text, range: NSRange(location: 0, length: ns.length)) {
                guard let url = m.url, let host = url.host?.lowercased() else { continue }
                for s in services where host == s.domain || host.hasSuffix("." + s.domain) {
                    return ConferenceLink(service: s.name, url: url)
                }
            }
        }
        return nil
    }
}
