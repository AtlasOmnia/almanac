import Foundation

enum ParsedKind: String, Equatable { case event, reminder }

enum Recurrence: String, Equatable, CaseIterable { case daily, weekly, monthly, yearly }

struct ParsedItem: Equatable {
    var kind: ParsedKind = .event
    var title: String = ""
    var start: Date?
    var end: Date?
    var isAllDay = false
    var hasTime = false
    var location: String?
    var attendees: [String] = []
    var calendarHint: String?
    var recurrence: Recurrence?
    var alertMinutes: Int?
    var url: URL?
}

/// Fantastical-style sentence parser:
/// "Lunch with Sam Friday 1pm at Joe's #work alert 15 min"
/// "remind me to call Mom tomorrow 5pm"
/// "Standup every weekday 9:30am for 15 minutes"
struct NaturalLanguageParser {
    var now: Date = Date()
    var calendar: Calendar = .current

    static let timePattern = #"\d{1,2}\s*(?::\d{2})?\s*(?:a\.?m\.?|p\.?m\.?)|\b\d{1,2}:\d{2}\b|\bnoon\b|\bmidnight\b|\bmorning\b|\bafternoon\b|\bevening\b|\btonight\b|\bat\s+\d{1,2}\b|\bin\s+\d+\s*(?:min|mins|minutes?|hours?|hrs?)\b"#
    static let meridiemPattern = #"a\.?m\.?|p\.?m\.?|\bnoon\b|\bmidnight\b|\bmorning\b|\bin\s+\d"#

    func parse(_ input: String, as forcedKind: ParsedKind? = nil) -> ParsedItem {
        var item = ParsedItem()
        var s = " " + input.trimmingCharacters(in: .whitespacesAndNewlines) + " "

        // 1. Event or reminder
        let trimmed = s.trimmingCharacters(in: .whitespaces)
        for prefix in ["remind me to ", "remind me ", "reminder ", "todo ", "to do ", "task "]
        where trimmed.lowercased().hasPrefix(prefix) {
            item.kind = .reminder
            s = " " + String(trimmed.dropFirst(prefix.count)) + " "
            break
        }
        if let forcedKind { item.kind = forcedKind }

        // 2. Link, calendar hint (#work or /work), alert
        if let g = Self.extract(#"https?://\S+"#, from: &s) { item.url = URL(string: g[0]) }
        if let g = Self.extract(#"(?<=\s)[/#]([\p{L}\p{N}_\-]+)"#, from: &s) { item.calendarHint = g[1] }
        if let g = Self.extract(#"\b(?:alert|remind(?:er)?)\s+(?:me\s+)?(\d+)\s*(minutes?|mins?|m|hours?|hrs?|h|days?|d)\b(?:\s+(?:before|early|ahead))?"#, from: &s) {
            item.alertMinutes = (Int(g[1]) ?? 0) * Self.unitMinutes(g[2])
        }

        // 3. Recurrence
        if let g = Self.extract(#"\bevery\s+(sunday|monday|tuesday|wednesday|thursday|friday|saturday)s?\b"#, from: &s) {
            item.recurrence = .weekly
            s += " \(g[1]) "
        } else if let g = Self.extract(#"\b(?:every\s+(day|week|month|year)|(daily|weekly|monthly|yearly|annually))\b"#, from: &s) {
            switch (g[1].isEmpty ? g[2] : g[1]).lowercased() {
            case "day", "daily": item.recurrence = .daily
            case "week", "weekly": item.recurrence = .weekly
            case "month", "monthly": item.recurrence = .monthly
            default: item.recurrence = .yearly
            }
        }

        // 4. Duration
        var duration: TimeInterval?
        if Self.extract(#"\bfor\s+half\s+an?\s+hour\b"#, from: &s) != nil {
            duration = 1800
        } else if Self.extract(#"\bfor\s+(?:an|one)\s+hour\b"#, from: &s) != nil {
            duration = 3600
        } else if let g = Self.extract(#"\bfor\s+(\d+(?:\.\d+)?)\s*(hours?|hrs?|h|minutes?|mins?|m|days?|d)\b"#, from: &s) {
            duration = (Double(g[1]) ?? 1) * Double(Self.unitMinutes(g[2])) * 60
        }

        // 5. Date and time
        if let detector = try? NSDataDetector(types: NSTextCheckingResult.CheckingType.date.rawValue) {
            let ns = s as NSString
            if let m = detector.firstMatch(in: s, range: NSRange(location: 0, length: ns.length)), var date = m.date {
                let text = ns.substring(with: m.range)
                item.hasTime = Self.matches(Self.timePattern, text)
                // "at 3" without am/pm: assume afternoon like Fantastical does.
                if item.hasTime, !Self.matches(Self.meridiemPattern, text) {
                    let hour = calendar.component(.hour, from: date)
                    if (1...6).contains(hour) { date = date.addingTimeInterval(12 * 3600) }
                }
                item.start = date
                if m.duration > 0, item.hasTime { item.end = date.addingTimeInterval(m.duration) }
                s = ns.replacingCharacters(in: m.range, with: " ")
            }
        }

        // 6. People, then place
        if let g = Self.extract(#"\bwith\s+(.+?)(?=\s+(?:at|@)\s+|\s*$)"#, from: &s) {
            item.attendees = g[1]
                .replacingOccurrences(of: #"\s+and\s+|\s*&\s*"#, with: ",", options: [.regularExpression, .caseInsensitive])
                .split(separator: ",")
                .map { $0.trimmingCharacters(in: .whitespaces) }
                .filter { !$0.isEmpty }
        }
        if let g = Self.extract(#"\s(?:at|@)\s+((?:(?!\s(?:at|@)\s).)+?)\s*$"#, from: &s) {
            let loc = g[1].trimmingCharacters(in: .whitespaces)
            item.location = loc.isEmpty ? nil : loc
        } else if let g = Self.extract(#"\s[Ii]n\s+(\p{Lu}.*?)\s*$"#, from: &s, caseInsensitive: false) {
            item.location = g[1].trimmingCharacters(in: .whitespaces)
        }

        // 7. Title cleanup
        var title = s.replacingOccurrences(of: #"\s+"#, with: " ", options: .regularExpression)
            .trimmingCharacters(in: .whitespaces)
        var previous = ""
        let junk = CharacterSet.whitespaces.union(CharacterSet(charactersIn: ",-–"))
        while previous != title {
            previous = title
            title = title.replacingOccurrences(
                of: #"^(?:on|at|by|due|from|starting)\s+|\s+(?:on|at|by|due|from|starting)$"#,
                with: "", options: [.regularExpression, .caseInsensitive]
            ).trimmingCharacters(in: junk)
        }
        item.title = title.isEmpty ? (item.kind == .event ? "New Event" : "New Reminder") : title

        // 8. Defaults
        if item.kind == .event {
            if item.start == nil {
                item.start = calendar.nextDate(after: now, matching: DateComponents(minute: 0), matchingPolicy: .nextTime) ?? now
                item.hasTime = true
            }
            if item.hasTime {
                if item.end == nil { item.end = item.start!.addingTimeInterval(duration ?? 3600) }
            } else {
                item.isAllDay = true
                let day = calendar.startOfDay(for: item.start!)
                item.start = day
                let days = max(1, Int(((duration ?? 0) / 86_400).rounded(.up)))
                item.end = calendar.date(byAdding: .day, value: days, to: day)
            }
        } else if let start = item.start, !item.hasTime {
            item.start = calendar.startOfDay(for: start)
        }
        return item
    }

    // MARK: helpers

    static func unitMinutes(_ unit: String) -> Int {
        switch unit.lowercased().first {
        case "h": return 60
        case "d": return 1440
        default: return 1
        }
    }

    static func matches(_ pattern: String, _ text: String) -> Bool {
        text.range(of: pattern, options: [.regularExpression, .caseInsensitive]) != nil
    }

    /// Finds the first match, removes it from `s`, and returns the full match plus capture groups.
    static func extract(_ pattern: String, from s: inout String, caseInsensitive: Bool = true) -> [String]? {
        guard let re = try? NSRegularExpression(pattern: pattern, options: caseInsensitive ? [.caseInsensitive] : []) else { return nil }
        let ns = s as NSString
        guard let m = re.firstMatch(in: s, range: NSRange(location: 0, length: ns.length)) else { return nil }
        var groups: [String] = []
        for i in 0..<m.numberOfRanges {
            let r = m.range(at: i)
            groups.append(r.location == NSNotFound ? "" : ns.substring(with: r))
        }
        s = ns.replacingCharacters(in: m.range, with: " ")
        return groups
    }
}
