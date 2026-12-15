import Foundation

/// Sample calendar used with `--demo` (and by smoke tests) so the app can be explored
/// without touching real calendars. Everything lives in memory.
enum DemoData {
    struct Bundle {
        var calendars: [CalendarInfo]
        var lists: [CalendarInfo]
        var events: [CalEvent]
        var reminders: [ReminderItem]
    }

    static func make(now: Date = Date(), calendar cal: Calendar = .current) -> Bundle {
        let calendars = [
            CalendarInfo(id: "demo-work", title: "Work", colorHex: "#3B82F6", sourceID: "demo-icloud", sourceTitle: "iCloud (Demo)", writable: true),
            CalendarInfo(id: "demo-personal", title: "Personal", colorHex: "#22C55E", sourceID: "demo-icloud", sourceTitle: "iCloud (Demo)", writable: true),
            CalendarInfo(id: "demo-family", title: "Family", colorHex: "#F97316", sourceID: "demo-google", sourceTitle: "Google (Demo)", writable: true),
            CalendarInfo(id: "demo-holidays", title: "US Holidays", colorHex: "#EF4444", sourceID: "demo-subscribed", sourceTitle: "Subscribed (Demo)", writable: false),
        ]
        let lists = [
            CalendarInfo(id: "demo-reminders", title: "Reminders", colorHex: "#F59E0B", sourceID: "demo-icloud", sourceTitle: "iCloud (Demo)", writable: true),
            CalendarInfo(id: "demo-groceries", title: "Groceries", colorHex: "#A855F7", sourceID: "demo-icloud", sourceTitle: "iCloud (Demo)", writable: true),
        ]

        let today = cal.startOfDay(for: now)
        let week = cal.startOfWeek(for: now)
        func day(_ offset: Int, from base: Date) -> Date { cal.date(byAdding: .day, value: offset, to: base)! }
        func at(_ d: Date, _ h: Int, _ m: Int = 0) -> Date { d.addingTimeInterval(TimeInterval(h * 3600 + m * 60)) }
        func ev(_ id: String, _ title: String, _ s: Date, _ e: Date, _ cal: String, allDay: Bool = false,
                loc: String? = nil, notes: String? = nil, url: String? = nil, people: [String] = [],
                emails: [String] = [], recurring: Recurrence? = nil, free: Bool = false, editable: Bool = true,
                tz: String? = nil) -> CalEvent {
            CalEvent(itemID: id, externalID: "\(id)@demo", title: title, start: s, end: e, isAllDay: allDay, location: loc,
                     notes: notes, url: url.flatMap(URL.init(string:)), calendarID: cal, attendees: people, attendeeEmails: emails,
                     isRecurring: recurring != nil, isFree: free, editable: editable, recurrence: recurring,
                     timeZoneID: allDay ? nil : (tz ?? TimeZone.current.identifier))
        }

        var events: [CalEvent] = []
        // Daily standup on weekdays, this week and next
        for offset in 0..<14 {
            let d = day(offset, from: week)
            guard !cal.isDateInWeekend(d) else { continue }
            events.append(ev("standup", "Standup", at(d, 9, 30), at(d, 9, 45), "demo-work",
                             notes: "Join: https://meet.google.com/abc-defg-hij", recurring: .daily))
        }
        let mon = cal.nextDate(after: day(-1, from: week), matching: DateComponents(weekday: 2), matchingPolicy: .nextTime)!
        events += [
            ev("design-review", "Design review", at(mon, 11), at(mon, 12), "demo-work",
               url: "https://us02web.zoom.us/j/1234567890", people: ["Priya Shah", "Alex Kim"],
               emails: ["priya@example.com", "alex@example.com"]),
            ev("one-on-one", "1:1 with Sam", at(mon, 11, 30), at(mon, 12, 15), "demo-work", loc: "Room 4B"),
            ev("lunch-sam", "Lunch with Sam", at(day(1, from: mon), 12, 30), at(day(1, from: mon), 13, 30), "demo-personal",
               loc: "Ferry Building, San Francisco", people: ["Sam"]),
            ev("dentist", "Dentist", at(day(2, from: mon), 14), at(day(2, from: mon), 15), "demo-personal",
               loc: "Apple Park Visitor Center, Cupertino"),
            ev("family-dinner", "Dinner with family", at(day(3, from: mon), 18, 30), at(day(3, from: mon), 20), "demo-family",
               loc: "Nobu Palo Alto"),
            ev("offsite", "Company offsite", day(4, from: mon), day(6, from: mon).addingTimeInterval(-1), "demo-work",
               allDay: true, loc: "Half Moon Bay"),
            ev("focus", "Focus time", at(today, 15), at(today, 16), "demo-work", free: true),
            ev("gym", "Gym", at(today, 17, 30), at(today, 18, 30), "demo-personal", loc: "Equinox Palo Alto"),
            ev("teams-sync", "Vendor sync", at(today, 13), at(today, 13, 30), "demo-work",
               notes: "https://teams.microsoft.com/l/meetup-join/19%3ameeting"),
            ev("holiday", "Demo Holiday", day(7, from: mon), day(8, from: mon).addingTimeInterval(-1), "demo-holidays",
               allDay: true, editable: false),
            ev("tokyo-call", "Call with Tokyo office", at(day(1, from: mon), 19), at(day(1, from: mon), 19, 45), "demo-work",
               notes: "Their morning.", tz: "Asia/Tokyo"),
            ev("planning", "Quarterly planning", at(day(9, from: mon), 10), at(day(9, from: mon), 12), "demo-work"),
            ev("birthday", "Mom’s birthday", day(12, from: mon), day(13, from: mon).addingTimeInterval(-1), "demo-family", allDay: true),
            ev("haircut", "Haircut", at(day(16, from: mon), 10), at(day(16, from: mon), 10, 45), "demo-personal", loc: "Main St Barbers"),
        ]

        let reminders = [
            ReminderItem(id: "r1", title: "Renew passport", due: day(-1, from: today), dueHasTime: false, listID: "demo-reminders", colorHex: "#F59E0B"),
            ReminderItem(id: "r2", title: "Pay rent", due: at(today, 9), dueHasTime: true, listID: "demo-reminders", colorHex: "#F59E0B"),
            ReminderItem(id: "r3", title: "Call Mom", due: at(day(2, from: today), 17), dueHasTime: true, listID: "demo-reminders", colorHex: "#F59E0B"),
            ReminderItem(id: "r4", title: "Buy milk", due: nil, dueHasTime: false, listID: "demo-groceries", colorHex: "#A855F7"),
        ]
        return Bundle(calendars: calendars, lists: lists, events: events, reminders: reminders)
    }

    static let travelSettings: [String: TravelSetting] = [
        "lunch-sam@demo": TravelSetting(mode: .fixed, fixedMinutes: 20, transport: .driving, leaveAlert: true),
        "dentist@demo": TravelSetting(mode: .fixed, fixedMinutes: 45, transport: .transit, leaveAlert: true),
    ]
}
