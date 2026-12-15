import Foundation

/// Which calendar a Hermes or panel request means. Several accounts can each have a calendar with the same
/// name ("Calendar" in iCloud and in Google, "Work" in two Exchange accounts), so a name alone never picks
/// one of several: the caller must pass the calendar's id (`calendarId` from the calendars list). Nothing here
/// falls back to another calendar; the caller decides what "nothing asked for" means (the default calendar).
enum CalendarIdentity {
    enum Outcome: Equatable {
        /// Neither an id nor a name was given.
        case none
        case found(CalendarInfo)
        /// No calendar has that id (or matches that name).
        case unknown
        /// The name matches more than one calendar.
        case ambiguous([CalendarInfo])
        /// The id exists but the name given with it is another calendar's (e.g. renamed since it was looked up).
        case mismatch(CalendarInfo)
    }

    /// An id is matched exactly. A name alone is matched case-insensitively as a whole name first, then as the
    /// start of a name, then anywhere in a name; the first of those that matches anything must match exactly one.
    static func resolve(id: String?, title: String?, in calendars: [CalendarInfo]) -> Outcome {
        let id = id?.trimmingCharacters(in: .whitespaces) ?? ""
        let name = (title ?? "").trimmingCharacters(in: .whitespaces).lowercased()
        if !id.isEmpty {
            guard let c = calendars.first(where: { $0.id == id }) else { return .unknown }
            if !name.isEmpty && c.title.lowercased() != name { return .mismatch(c) }
            return .found(c)
        }
        guard !name.isEmpty else { return .none }
        let tiers: [(CalendarInfo) -> Bool] = [
            { $0.title.lowercased() == name },
            { $0.title.lowercased().hasPrefix(name) },
            { $0.title.lowercased().contains(name) },
        ]
        for tier in tiers {
            let hits = calendars.filter(tier)
            if hits.count == 1 { return .found(hits[0]) }
            if hits.count > 1 { return .ambiguous(hits) }
        }
        return .unknown
    }

    /// A template's saved calendar (`CalendarInfo.stableKey`, "Account/Calendar"). Two accounts with the same
    /// name can each have a calendar with the same name, so the key can match more than one.
    static func resolve(stableKey: String, in calendars: [CalendarInfo]) -> Outcome {
        let hits = calendars.filter { $0.stableKey == stableKey }
        switch hits.count {
        case 0: return .unknown
        case 1: return .found(hits[0])
        default: return .ambiguous(hits)
        }
    }

    /// "Work (Exchange)" — how a calendar is named to a person choosing between same-named ones.
    static func label(_ c: CalendarInfo) -> String {
        c.sourceTitle.isEmpty ? c.title : "\(c.title) (\(c.sourceTitle))"
    }

    /// The message for an ambiguous name: every candidate with its account, id and whether it can be changed.
    static func ambiguityMessage(_ name: String, _ hits: [CalendarInfo]) -> String {
        let list = hits.map { "\(label($0)) calendarId \($0.id)\($0.writable ? "" : ", read-only")" }.joined(separator: "; ")
        return "\"\(name)\" matches \(hits.count) calendars: \(list). Pass calendarId to choose one."
    }
}
