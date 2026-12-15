import AppKit
import EventKit
import Observation
import SwiftUI

// MARK: - Preferences

struct CalendarSet: Codable, Identifiable, Hashable {
    var id = UUID()
    var name: String
    /// CalendarInfo.stableKey values, so sets survive on other devices.
    var calendarKeys: Set<String>
}

@Observable final class Preferences {
    static let shared = Preferences()
    @ObservationIgnored private let defaults: UserDefaults
    @ObservationIgnored private var loading = true

    var hiddenCalendarKeys: Set<String> = [] { didSet { save() } }
    var calendarSets: [CalendarSet] = [] { didSet { save() } }
    var activeSetID: UUID? { didSet { save() } }
    var weatherCity = "" { didSet { save() } }
    var useFahrenheit = true { didSet { save() } }
    var secondaryTimeZoneID = "" { didSet { save() } }
    var workdayStartHour = 9 { didSet { save() } }
    var workdayEndHour = 17 { didSet { save() } }
    var minimumSlotMinutes = 30 { didSet { save() } }
    var includeWeekends = false { didSet { save() } }
    var homeAddress = "" { didSet { save() } }
    var defaultTransport: Transport = .driving { didSet { save() } }
    var autoTravelForLocations = false { didSet { save() } }
    var leaveBufferMinutes = 5 { didSet { save() } }
    var myName = "" { didSet { save() } }
    var myEmail = "" { didSet { save() } }
    /// Theme (DEVELOPMENT.md). `themeChosen` stays false until the user picks something, so a fresh
    /// device doesn't push the default over another device's choice.
    var theme: ThemeSelection = .default { didSet { save() } }
    var themeChosen = false { didSet { save() } }
    /// Local event templates.
    var templates: [EventTemplate] = [] { didSet { save() } }
    /// Open meeting proposals with held times (§3). Per device.
    var proposals: [Proposal] = [] { didSet { save() } }
    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        let d = defaults
        hiddenCalendarKeys = Set(d.stringArray(forKey: "hiddenCalendarKeys") ?? [])
        if let data = d.data(forKey: "calendarSets.v2"), let sets = try? JSONDecoder().decode([CalendarSet].self, from: data) {
            calendarSets = sets
        }
        activeSetID = d.string(forKey: "activeSetID").flatMap(UUID.init(uuidString:))
        weatherCity = d.string(forKey: "weatherCity") ?? ""
        useFahrenheit = d.object(forKey: "useFahrenheit") as? Bool ?? true
        secondaryTimeZoneID = d.string(forKey: "secondaryTimeZoneID") ?? ""
        workdayStartHour = d.object(forKey: "workdayStartHour") as? Int ?? 9
        workdayEndHour = d.object(forKey: "workdayEndHour") as? Int ?? 17
        minimumSlotMinutes = d.object(forKey: "minimumSlotMinutes") as? Int ?? 30
        includeWeekends = d.bool(forKey: "includeWeekends")
        homeAddress = d.string(forKey: "homeAddress") ?? ""
        defaultTransport = Transport(rawValue: d.string(forKey: "defaultTransport") ?? "") ?? .driving
        autoTravelForLocations = d.bool(forKey: "autoTravelForLocations")
        leaveBufferMinutes = d.object(forKey: "leaveBufferMinutes") as? Int ?? 5
        myName = d.string(forKey: "myName") ?? ""
        myEmail = d.string(forKey: "myEmail") ?? ""
        if let data = d.data(forKey: "theme.v1"), let t = try? JSONDecoder().decode(ThemeSelection.self, from: data) { theme = t }
        themeChosen = d.bool(forKey: "themeChosen")
        if let data = d.data(forKey: "templates.v1"), let t = try? JSONDecoder().decode([EventTemplate].self, from: data) {
            templates = t
        }
        if let data = d.data(forKey: "proposals.v1"), let p = try? JSONDecoder().decode([Proposal].self, from: data) {
            proposals = p
        }
        loading = false
    }

    var secondaryTimeZone: TimeZone? {
        secondaryTimeZoneID.isEmpty ? nil : TimeZone(identifier: secondaryTimeZoneID)
    }

    private func save() {
        guard !loading else { return }
        let d = defaults
        d.set(Array(hiddenCalendarKeys), forKey: "hiddenCalendarKeys")
        d.set(try? JSONEncoder().encode(calendarSets), forKey: "calendarSets.v2")
        d.set(activeSetID?.uuidString, forKey: "activeSetID")
        d.set(try? JSONEncoder().encode(templates), forKey: "templates.v1")
        d.set(try? JSONEncoder().encode(proposals), forKey: "proposals.v1")
        d.set(weatherCity, forKey: "weatherCity")
        d.set(useFahrenheit, forKey: "useFahrenheit")
        d.set(secondaryTimeZoneID, forKey: "secondaryTimeZoneID")
        d.set(workdayStartHour, forKey: "workdayStartHour")
        d.set(workdayEndHour, forKey: "workdayEndHour")
        d.set(minimumSlotMinutes, forKey: "minimumSlotMinutes")
        d.set(includeWeekends, forKey: "includeWeekends")
        d.set(homeAddress, forKey: "homeAddress")
        d.set(defaultTransport.rawValue, forKey: "defaultTransport")
        d.set(autoTravelForLocations, forKey: "autoTravelForLocations")
        d.set(leaveBufferMinutes, forKey: "leaveBufferMinutes")
        d.set(myName, forKey: "myName")
        d.set(myEmail, forKey: "myEmail")
        d.set(try? JSONEncoder().encode(theme), forKey: "theme.v1")
        d.set(themeChosen, forKey: "themeChosen")
    }
}

// MARK: - Navigation state


@MainActor @Observable final class AppState {
    @ObservationIgnored private let defaults: UserDefaults
    var selectedDate = Date()
    var mode: ViewMode = .week { didSet { defaults.set(mode.rawValue, forKey: "viewMode") } }
    /// Days shown by the "Days" view (1–14). Per device, not synced.
    var dayCount = DaySpan.defaultCount {
        didSet {
            if dayCount != DaySpan.clamp(dayCount) { dayCount = DaySpan.clamp(dayCount); return }
            defaults.set(dayCount, forKey: "dayCount")
        }
    }
    /// Show dated reminders in the calendar grid. Per device, not synced.
    var remindersOnCalendar = true { didSet { defaults.set(remindersOnCalendar, forKey: "remindersOnCalendar") } }
    var showReminders = true
    /// Days shown by the List view, from the selected date. Grows with "Show more"; resets when you move.
    var listSpan = Agenda.defaultSpan
    /// Toolbar search text; while non-empty, results replace the calendar.
    var searchText = ""
    var editing: EventDraft?
    var inviting: CalEvent?
    var showAvailability = false
    var showFindTime = false
    /// Template being edited in a sheet (new from "Save as Template…", or from Settings).
    var editingTemplate: EventTemplate?
    var quickAddFocusRequest = 0
    var searchFocusRequest = 0

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        mode = ViewMode(rawValue: defaults.string(forKey: "viewMode") ?? "") ?? .week
        dayCount = DaySpan.clamp(defaults.object(forKey: "dayCount") as? Int ?? DaySpan.defaultCount)
        remindersOnCalendar = defaults.object(forKey: "remindersOnCalendar") as? Bool ?? true
    }

    func goToday() { selectedDate = Date() }

    func changeDayCount(by delta: Int) { dayCount = DaySpan.clamp(dayCount + delta) }

    /// Days shown by the current Day / Week / Days view.
    var visibleDays: [Date] {
        let cal = Calendar.current
        return switch mode {
        case .day: [cal.startOfDay(for: selectedDate)]
        case .week: cal.weekDays(for: selectedDate)
        case .days: DaySpan.days(from: selectedDate, count: dayCount)
        case .month, .year, .list: []
        }
    }

    /// Shows an event's day (from search or the list) and ends the search.
    func reveal(_ e: CalEvent) {
        searchText = ""
        selectedDate = e.start
        if mode == .list || mode == .year || mode == .month { mode = .day }
    }

    func step(_ direction: Int) {
        if mode == .days {
            selectedDate = DaySpan.step(selectedDate, count: dayCount, direction: direction)
            return
        }
        if mode == .list {
            selectedDate = Calendar.current.date(byAdding: .day, value: direction * Agenda.defaultSpan, to: selectedDate) ?? selectedDate
            listSpan = Agenda.defaultSpan
            return
        }
        let component: Calendar.Component = switch mode {
        case .day, .days, .list: .day
        case .week: .weekOfYear
        case .month: .month
        case .year: .year
        }
        selectedDate = Calendar.current.date(byAdding: component, value: direction, to: selectedDate) ?? selectedDate
    }

    var title: String {
        let d = visibleDays
        if mode == .days, let f = d.first, let l = d.last, d.count > 1 {
            return "\(f.formatted(.dateTime.month(.abbreviated).day())) – \(l.formatted(.dateTime.month(.abbreviated).day().year()))"
        }
        if mode == .list {
            let end = Calendar.current.date(byAdding: .day, value: listSpan - 1, to: selectedDate)!
            return "\(selectedDate.formatted(.dateTime.month(.abbreviated).day())) – \(end.formatted(.dateTime.month(.abbreviated).day().year()))"
        }
        switch mode {
        case .day, .days: return selectedDate.formatted(.dateTime.weekday(.wide).month(.wide).day().year())
        case .week, .month, .list: return selectedDate.formatted(.dateTime.month(.wide).year())
        case .year: return selectedDate.formatted(.dateTime.year())
        }
    }
}

// MARK: - Draft

struct EventDraft: Identifiable {
    let id = UUID()
    var original: CalEvent?
    var title = ""
    var start: Date
    var end: Date
    var isAllDay = false
    var location = ""
    var notes = ""
    var urlString = ""
    var calendarID: String?
    var recurrence: Recurrence?
    var alertMinutes: Int?
    /// Zone the start/end are entered in; nil = floating. New events use this Mac's zone.
    var timeZoneID: String? = TimeZone.current.identifier
    var travel = TravelSetting()
    /// Files chosen in the editor of a not-yet-saved event; copied after the save.
    var pendingAttachments: [URL] = []

    init(new start: Date, duration: TimeInterval = 3600) {
        self.start = start
        self.end = start.addingTimeInterval(duration)
    }

    /// New event prefilled from a template (§9); `calendarID` is the template's calendar on this device, if any.
    init(template t: EventTemplate, anchor: Date, anchorHasTime: Bool, calendarID: String?, now: Date = Date()) {
        let times = t.times(anchor: anchor, anchorHasTime: anchorHasTime, now: now)
        start = times.start
        end = times.end
        title = t.title
        isAllDay = t.allDay
        location = t.location
        notes = t.notes
        urlString = t.url
        self.calendarID = calendarID
        alertMinutes = t.alertMinutes
        timeZoneID = t.allDay ? TimeZone.current.identifier : (t.timeZoneID ?? TimeZone.current.identifier)
        if t.allDay { end = Calendar.current.date(byAdding: .second, value: -1, to: end) ?? end }
    }

    init(editing e: CalEvent, travel: TravelSetting) {
        original = e
        title = e.title
        start = e.start
        end = e.end
        isAllDay = e.isAllDay
        location = e.location ?? ""
        notes = e.notes ?? ""
        urlString = e.url?.absoluteString ?? ""
        calendarID = e.calendarID
        recurrence = e.recurrence
        alertMinutes = e.alarmMinutes.first { $0 != travel.leaveAlarmMinutes }
        timeZoneID = e.isAllDay ? TimeZone.current.identifier : e.timeZoneID
        self.travel = travel
    }
}

enum StoreError: LocalizedError {
    case noAccess(String), notFound, readOnly
    var errorDescription: String? {
        switch self {
        case .noAccess(let what): "Almanac doesn’t have access to \(what) yet. Allow it in System Settings → Privacy & Security."
        case .notFound: "That event couldn’t be found. It may have been changed on another device."
        case .readOnly: "That calendar is read-only."
        }
    }
}

extension Recurrence {
    var ekFrequency: EKRecurrenceFrequency {
        switch self {
        case .daily: .daily
        case .weekly: .weekly
        case .monthly: .monthly
        case .yearly: .yearly
        }
    }

    init(ek: EKRecurrenceFrequency) {
        switch ek {
        case .daily: self = .daily
        case .weekly: self = .weekly
        case .monthly: self = .monthly
        default: self = .yearly
        }
    }
}

extension Color {
    /// `#RRGGBB` or `#RRGGBBAA` (alpha last). Invalid input → gray.
    init(hex: String) {
        let c = HexColor.components(hex.hasPrefix("#") ? hex : "#" + hex) ?? (0.5, 0.5, 0.5, 1)
        self.init(.sRGB, red: c.r, green: c.g, blue: c.b, opacity: c.a)
    }
}

extension NSColor {
    var hexString: String {
        guard let c = usingColorSpace(.sRGB) else { return "#3B82F6" }
        return String(format: "#%02X%02X%02X", Int(c.redComponent * 255), Int(c.greenComponent * 255), Int(c.blueComponent * 255))
    }
}

struct SourceGroup: Identifiable {
    let id: String
    let title: String
    let calendars: [CalendarInfo]
}

// MARK: - Store

/// Single facade over the calendar backend: EventKit (real data) or an in-memory demo calendar.
@MainActor @Observable final class CalendarStore {
    enum Backend { case eventKit, demo }

    @ObservationIgnored let ek = EKEventStore()
    @ObservationIgnored private var observer: NSObjectProtocol?
    @ObservationIgnored private var cache: [String: [CalEvent]] = [:]
    let backend: Backend
    let prefs: Preferences

    private(set) var eventAccess = false
    private(set) var reminderAccess = false
    var lastError: String?
    private(set) var calendars: [CalendarInfo] = []
    private(set) var reminderLists: [CalendarInfo] = []
    private(set) var reminders: [ReminderItem] = []
    private(set) var revision = 0

    private var demoEvents: [CalEvent] = []

    var isDemo: Bool { backend == .demo }

    init(prefs: Preferences, demo: Bool = false) {
        self.prefs = prefs
        backend = demo ? .demo : .eventKit
        if demo {
            let d = DemoData.make()
            calendars = d.calendars
            reminderLists = d.lists
            demoEvents = d.events
            reminders = d.reminders
            eventAccess = true
            reminderAccess = true
            return
        }
        eventAccess = EKEventStore.authorizationStatus(for: .event) == .fullAccess
        reminderAccess = EKEventStore.authorizationStatus(for: .reminder) == .fullAccess
        observer = NotificationCenter.default.addObserver(forName: .EKEventStoreChanged, object: ek, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { self?.reload() }
        }
        if eventAccess || reminderAccess { reload() }
    }

    func requestAccess() async {
        guard !isDemo else { return }
        if !eventAccess {
            do { eventAccess = try await ek.requestFullAccessToEvents() } catch { lastError = error.localizedDescription }
        }
        if !reminderAccess {
            do { reminderAccess = try await ek.requestFullAccessToReminders() } catch { lastError = error.localizedDescription }
        }
        reload()
    }

    func reload() {
        cache = [:]
        if !isDemo {
            if eventAccess {
                calendars = ek.calendars(for: .event).map(info).sorted { ($0.sourceTitle, $0.title) < ($1.sourceTitle, $1.title) }
            }
            if reminderAccess { reminderLists = ek.calendars(for: .reminder).map(info) }
        }
        revision &+= 1
        Task { await loadReminders() }
    }

    // MARK: calendars

    private func info(_ c: EKCalendar) -> CalendarInfo {
        CalendarInfo(id: c.calendarIdentifier, title: c.title, colorHex: c.color?.hexString ?? "#3B82F6",
                     sourceID: c.source?.sourceIdentifier ?? "local", sourceTitle: c.source?.title ?? "On My Mac",
                     writable: c.allowsContentModifications)
    }

    var sourceGroups: [SourceGroup] {
        var order: [String] = []
        var map: [String: (String, [CalendarInfo])] = [:]
        for c in calendars {
            if map[c.sourceID] == nil { order.append(c.sourceID); map[c.sourceID] = (c.sourceTitle, []) }
            map[c.sourceID]!.1.append(c)
        }
        return order.map { SourceGroup(id: $0, title: map[$0]!.0, calendars: map[$0]!.1) }
    }

    var visibleCalendars: [CalendarInfo] {
        if let id = prefs.activeSetID, let set = prefs.calendarSets.first(where: { $0.id == id }) {
            return calendars.filter { set.calendarKeys.contains($0.stableKey) }
        }
        return calendars.filter { !prefs.hiddenCalendarKeys.contains($0.stableKey) }
    }

    var writableCalendars: [CalendarInfo] { calendars.filter(\.writable) }

    func calendarInfo(_ id: String) -> CalendarInfo? {
        calendars.first { $0.id == id } ?? reminderLists.first { $0.id == id }
    }

    func color(for calendarID: String) -> Color {
        Color(hex: colorHex(for: calendarID))
    }

    func colorHex(for calendarID: String) -> String {
        calendarInfo(calendarID)?.colorHex ?? "#3B82F6"
    }

    var defaultEventCalendarID: String? {
        isDemo ? writableCalendars.first?.id : ek.defaultCalendarForNewEvents?.calendarIdentifier
    }

    // MARK: events

    func events(from start: Date, to end: Date) -> [CalEvent] {
        _ = revision
        guard eventAccess, end > start else { return [] }
        let visible = visibleCalendars
        guard !visible.isEmpty else { return [] }
        let key = "\(start.timeIntervalSinceReferenceDate)|\(end.timeIntervalSinceReferenceDate)|\(visible.map(\.id).joined(separator: ","))"
        if let hit = cache[key] { return hit }

        let ids = Set(visible.map(\.id))
        let result: [CalEvent]
        if isDemo {
            result = demoEvents.filter { ids.contains($0.calendarID) && $0.overlaps(start, end) }
        } else {
            let cals = visible.compactMap { ek.calendar(withIdentifier: $0.id) }
            let predicate = ek.predicateForEvents(withStart: start, end: end, calendars: cals)
            result = ek.events(matching: predicate).map(model)
        }
        let sorted = result.sorted { $0.isAllDay != $1.isAllDay ? $0.isAllDay : $0.start < $1.start }
        cache[key] = sorted
        return sorted
    }

    func events(onDayOf date: Date) -> [CalEvent] {
        let s = Calendar.current.startOfDay(for: date)
        return events(from: s, to: Calendar.current.date(byAdding: .day, value: 1, to: s)!)
    }

    func busyDays(from start: Date, to end: Date) -> Set<Date> {
        let cal = Calendar.current
        var days = Set<Date>()
        for e in events(from: start, to: end) {
            var d = cal.startOfDay(for: max(e.start, start))
            let last = min(e.end, end)
            repeat {
                days.insert(d)
                guard let next = cal.date(byAdding: .day, value: 1, to: d) else { break }
                d = next
            } while d < last
        }
        return days
    }

    func model(_ e: EKEvent) -> CalEvent {
        let people = e.attendees ?? []
        return CalEvent(
            itemID: e.calendarItemIdentifier, externalID: e.calendarItemExternalIdentifier,
            title: e.title ?? "", start: e.startDate, end: e.endDate, isAllDay: e.isAllDay,
            location: e.location, notes: e.notes, url: e.url,
            calendarID: e.calendar?.calendarIdentifier ?? "",
            attendees: people.map { $0.name ?? Self.email($0.url) },
            attendeeEmails: people.map { Self.email($0.url) }.filter { $0.contains("@") },
            isRecurring: e.hasRecurrenceRules, isFree: e.availability == .free,
            editable: e.calendar?.allowsContentModifications ?? false,
            alarmMinutes: (e.alarms ?? []).compactMap { $0.absoluteDate == nil ? Int(-$0.relativeOffset / 60) : nil },
            recurrence: e.recurrenceRules?.first.map { Recurrence(ek: $0.frequency) },
            timeZoneID: e.isAllDay ? nil : e.timeZone?.identifier
        )
    }

    private static func email(_ url: URL) -> String {
        url.absoluteString.replacingOccurrences(of: "mailto:", with: "")
    }

    func ekEvent(for e: CalEvent) -> EKEvent? {
        if let cal = ek.calendar(withIdentifier: e.calendarID) {
            let p = ek.predicateForEvents(withStart: e.start.addingTimeInterval(-1), end: e.end.addingTimeInterval(1), calendars: [cal])
            if let m = ek.events(matching: p).first(where: { $0.calendarItemIdentifier == e.itemID && $0.startDate == e.start }) {
                return m
            }
        }
        return ek.calendarItem(withIdentifier: e.itemID) as? EKEvent
    }

    func match(_ hint: String?, in list: [CalendarInfo]) -> CalendarInfo? {
        guard let hint = hint?.lowercased(), !hint.isEmpty else { return nil }
        return list.first { $0.title.lowercased() == hint }
            ?? list.first { $0.title.lowercased().hasPrefix(hint) }
            ?? list.first { $0.title.lowercased().contains(hint) }
    }

    func calendarName(for hint: String?, kind: ParsedKind) -> String? {
        if kind == .event {
            return (match(hint, in: writableCalendars) ?? defaultEventCalendarID.flatMap(calendarInfo))?.title
        }
        let lists = reminderLists.filter(\.writable)
        if let m = match(hint, in: lists) { return m.title }
        return isDemo ? lists.first?.title : ek.defaultCalendarForNewReminders()?.title
    }

    // MARK: writes

    @discardableResult
    func create(_ item: ParsedItem) throws -> Date? {
        switch item.kind {
        case .event:
            guard eventAccess else { throw StoreError.noAccess("your calendars") }
            let start = item.start ?? .nextHour
            let rawEnd = item.end ?? start.addingTimeInterval(3600)
            let end = item.isAllDay ? max(start, rawEnd.addingTimeInterval(-1)) : rawEnd
            let calID = match(item.calendarHint, in: writableCalendars)?.id ?? defaultEventCalendarID
            let notes = item.attendees.isEmpty ? nil : "With: " + item.attendees.joined(separator: ", ")
            if isDemo {
                demoEvents.append(CalEvent(itemID: UUID().uuidString, externalID: nil, title: item.title, start: start, end: end,
                                           isAllDay: item.isAllDay, location: item.location, notes: notes, url: item.url,
                                           calendarID: calID ?? "", attendees: item.attendees, isRecurring: item.recurrence != nil,
                                           alarmMinutes: item.alertMinutes.map { [$0] } ?? [], recurrence: item.recurrence))
                reload()
                return start
            }
            let e = EKEvent(eventStore: ek)
            e.title = item.title
            e.isAllDay = item.isAllDay
            e.startDate = start
            e.endDate = end
            e.location = item.location
            e.url = item.url
            e.notes = notes
            e.calendar = calID.flatMap { ek.calendar(withIdentifier: $0) } ?? ek.defaultCalendarForNewEvents
            if let r = item.recurrence { e.addRecurrenceRule(EKRecurrenceRule(recurrenceWith: r.ekFrequency, interval: 1, end: nil)) }
            if let a = item.alertMinutes { e.addAlarm(EKAlarm(relativeOffset: TimeInterval(-a * 60))) }
            try ek.save(e, span: .futureEvents, commit: true)
            reload()
            return start
        case .reminder:
            guard reminderAccess else { throw StoreError.noAccess("your reminders") }
            let lists = reminderLists.filter(\.writable)
            if isDemo {
                let list = match(item.calendarHint, in: lists) ?? lists.first
                reminders.append(ReminderItem(id: UUID().uuidString, title: item.title, due: item.start, dueHasTime: item.hasTime,
                                              listID: list?.id ?? "", colorHex: list?.colorHex ?? "#F59E0B"))
                reminders.sort { ($0.due ?? .distantFuture) < ($1.due ?? .distantFuture) }
                return nil
            }
            let r = EKReminder(eventStore: ek)
            r.title = item.title
            r.calendar = match(item.calendarHint, in: lists).flatMap { ek.calendar(withIdentifier: $0.id) } ?? ek.defaultCalendarForNewReminders()
            if let start = item.start {
                let comps: Set<Calendar.Component> = item.hasTime ? [.year, .month, .day, .hour, .minute] : [.year, .month, .day]
                r.dueDateComponents = Calendar.current.dateComponents(comps, from: start)
                if item.hasTime { r.addAlarm(EKAlarm(absoluteDate: start)) }
                if let a = item.alertMinutes { r.addAlarm(EKAlarm(absoluteDate: start.addingTimeInterval(TimeInterval(-a * 60)))) }
            }
            if let rec = item.recurrence { r.addRecurrenceRule(EKRecurrenceRule(recurrenceWith: rec.ekFrequency, interval: 1, end: nil)) }
            var notes: [String] = []
            if !item.attendees.isEmpty { notes.append("With: " + item.attendees.joined(separator: ", ")) }
            if let loc = item.location { notes.append("At: " + loc) }
            if !notes.isEmpty { r.notes = notes.joined(separator: "\n") }
            r.url = item.url
            try ek.save(r, commit: true)
            reload()
            return nil
        }
    }

    /// Saves a new or edited event. `leaveAlarmMinutes` adds a "time to leave" alert.
    @discardableResult
    func save(_ draft: EventDraft, leaveAlarmMinutes: Int?) throws -> CalEvent {
        guard eventAccess else { throw StoreError.noAccess("your calendars") }
        let cal = Calendar.current
        let start = draft.isAllDay ? cal.startOfDay(for: draft.start) : draft.start
        let end = draft.isAllDay ? max(start, cal.startOfDay(for: draft.end)) : max(draft.start, draft.end)
        let title = draft.title.isEmpty ? "New Event" : draft.title
        let calID = draft.calendarID ?? draft.original?.calendarID ?? defaultEventCalendarID ?? ""
        var alarms: [Int] = draft.alertMinutes.map { [$0] } ?? []
        if let leave = leaveAlarmMinutes, !alarms.contains(leave) { alarms.append(leave) }

        if isDemo {
            var e = draft.original ?? CalEvent(itemID: UUID().uuidString, externalID: nil, title: title, start: start, end: end, calendarID: calID)
            e.title = title; e.start = start; e.end = end; e.isAllDay = draft.isAllDay
            e.location = draft.location.isEmpty ? nil : draft.location
            e.notes = draft.notes.isEmpty ? nil : draft.notes
            e.url = draft.urlString.isEmpty ? nil : URL(string: draft.urlString)
            e.calendarID = calID; e.recurrence = draft.recurrence; e.isRecurring = draft.recurrence != nil
            e.alarmMinutes = alarms
            e.timeZoneID = draft.isAllDay ? nil : draft.timeZoneID
            if let orig = draft.original, let i = demoEvents.firstIndex(where: { $0.id == orig.id }) { demoEvents[i] = e } else { demoEvents.append(e) }
            reload()
            return e
        }

        let e: EKEvent
        if let orig = draft.original {
            guard let found = ekEvent(for: orig) else { throw StoreError.notFound }
            e = found
        } else {
            e = EKEvent(eventStore: ek)
        }
        e.title = title
        e.isAllDay = draft.isAllDay
        e.timeZone = draft.isAllDay ? nil : draft.timeZoneID.flatMap(TimeZone.init(identifier:))
        e.startDate = start
        e.endDate = end
        e.location = draft.location.isEmpty ? nil : draft.location
        e.notes = draft.notes.isEmpty ? nil : draft.notes
        e.url = draft.urlString.isEmpty ? nil : URL(string: draft.urlString)
        if let c = ek.calendar(withIdentifier: calID) { e.calendar = c } else if e.calendar == nil { e.calendar = ek.defaultCalendarForNewEvents }
        e.alarms = (e.alarms ?? []).filter { $0.absoluteDate != nil }
        for m in alarms { e.addAlarm(EKAlarm(relativeOffset: TimeInterval(-m * 60))) }

        var span: EKSpan = .thisEvent
        if draft.recurrence != draft.original?.recurrence || draft.original == nil {
            e.recurrenceRules = draft.recurrence.map { [EKRecurrenceRule(recurrenceWith: $0.ekFrequency, interval: 1, end: nil)] } ?? []
            span = .futureEvents
        }
        try ek.save(e, span: span, commit: true)
        reload()
        return model(e)
    }

    func move(_ event: CalEvent, start: Date, end: Date) throws {
        guard event.editable else { throw StoreError.readOnly }
        if isDemo {
            guard let i = demoEvents.firstIndex(where: { $0.id == event.id }) else { throw StoreError.notFound }
            demoEvents[i].start = start
            demoEvents[i].end = end
            reload()
            return
        }
        guard let e = ekEvent(for: event) else { throw StoreError.notFound }
        e.startDate = start
        e.endDate = end
        try ek.save(e, span: .thisEvent, commit: true)
        reload()
    }

    func changeCalendar(_ event: CalEvent, to calendarID: String) throws {
        if isDemo {
            guard let i = demoEvents.firstIndex(where: { $0.id == event.id }) else { throw StoreError.notFound }
            demoEvents[i].calendarID = calendarID
            reload()
            return
        }
        guard let e = ekEvent(for: event), let c = ek.calendar(withIdentifier: calendarID) else { throw StoreError.notFound }
        e.calendar = c
        try ek.save(e, span: .futureEvents, commit: true)
        reload()
    }

    @discardableResult
    func duplicate(_ event: CalEvent) throws -> CalEvent {
        var d = EventDraft(new: event.start, duration: event.end.timeIntervalSince(event.start))
        d.title = event.title
        d.isAllDay = event.isAllDay
        d.location = event.location ?? ""
        d.notes = event.notes ?? ""
        d.urlString = event.url?.absoluteString ?? ""
        d.calendarID = event.editable ? event.calendarID : defaultEventCalendarID
        d.alertMinutes = event.alarmMinutes.first
        return try save(d, leaveAlarmMinutes: nil)
    }

    func delete(_ event: CalEvent) throws {
        if isDemo {
            demoEvents.removeAll { $0.id == event.id }
            reload()
            return
        }
        guard let e = ekEvent(for: event) else { throw StoreError.notFound }
        try ek.remove(e, span: .thisEvent, commit: true)
        reload()
    }

    // MARK: proposals (§3)

    /// Creates one tentative "Hold: …" event per time. Returns the proposal with its holds filled in.
    /// If any save fails, the holds already made are removed.
    func createHolds(_ proposal: Proposal, times: [DateInterval]) throws -> Proposal {
        guard eventAccess else { throw StoreError.noAccess("your calendars") }
        var p = proposal
        p.holds = []
        let calID = p.calendarID ?? defaultEventCalendarID ?? ""
        do {
            for t in times {
                if isDemo {
                    let e = CalEvent(itemID: UUID().uuidString, externalID: nil, title: Proposal.holdTitle(p.title), start: t.start,
                                     end: t.end, location: p.location.isEmpty ? nil : p.location,
                                     notes: Proposal.holdNotes(p, count: times.count), calendarID: calID,
                                     timeZoneID: TimeZone.current.identifier)
                    demoEvents.append(e)
                    p.holds.append(.init(itemID: e.itemID, start: t.start, end: t.end))
                    continue
                }
                let e = EKEvent(eventStore: ek)
                e.title = Proposal.holdTitle(p.title)
                e.startDate = t.start
                e.endDate = t.end
                e.location = p.location.isEmpty ? nil : p.location
                e.notes = Proposal.holdNotes(p, count: times.count)
                e.availability = .tentative
                e.calendar = ek.calendar(withIdentifier: calID) ?? ek.defaultCalendarForNewEvents
                try ek.save(e, span: .thisEvent, commit: true)
                p.holds.append(.init(itemID: e.calendarItemIdentifier, start: t.start, end: t.end))
            }
        } catch {
            for h in p.holds { deleteItem(itemID: h.itemID) }
            throw error
        }
        reload()
        return p
    }

    /// Turns one hold into the real event (title, busy, notes cleared) and deletes the other holds.
    func confirmHold(_ hold: CalEvent, of p: Proposal) throws -> CalEvent {
        if isDemo {
            guard let i = demoEvents.firstIndex(where: { $0.itemID == hold.itemID }) else { throw StoreError.notFound }
            demoEvents[i].title = p.title.isEmpty ? "Meeting" : p.title
            demoEvents[i].notes = nil
            let confirmed = demoEvents[i]
            for h in p.holds where h.itemID != hold.itemID { demoEvents.removeAll { $0.itemID == h.itemID } }
            reload()
            return confirmed
        }
        guard let e = ekEvent(for: hold) else { throw StoreError.notFound }
        e.title = p.title.isEmpty ? "Meeting" : p.title
        e.availability = .busy
        e.notes = nil
        try ek.save(e, span: .thisEvent, commit: true)
        for h in p.holds where h.itemID != hold.itemID {
            if let other = ek.calendarItem(withIdentifier: h.itemID) as? EKEvent { try? ek.remove(other, span: .thisEvent, commit: false) }
        }
        try? ek.commit()
        reload()
        return model(e)
    }

    /// Deletes every hold of a proposal.
    func cancelHolds(_ p: Proposal) {
        for h in p.holds { deleteItem(itemID: h.itemID) }
    }

    func deleteItem(itemID: String) {
        if isDemo {
            demoEvents.removeAll { $0.itemID == itemID }
            reload()
            return
        }
        if let e = ek.calendarItem(withIdentifier: itemID) as? EKEvent {
            try? ek.remove(e, span: .thisEvent, commit: true)
            reload()
        }
    }

    /// Creates a busy "Travel" event that ends when `event` starts, so travel shows on every device.
    func createTravelBlock(for event: CalEvent, minutes: Int, transport: Transport) throws -> String {
        var d = EventDraft(new: event.start.addingTimeInterval(TimeInterval(-minutes * 60)), duration: TimeInterval(minutes * 60))
        d.title = "\(transport.label) to \(event.location ?? event.title)"
        d.notes = "Travel time for “\(event.title)”. Added by Almanac."
        d.calendarID = event.calendarID
        return try save(d, leaveAlarmMinutes: nil).itemID
    }

    // MARK: reminders

    func complete(_ r: ReminderItem) {
        if isDemo {
            reminders.removeAll { $0.id == r.id }
            return
        }
        guard let item = ek.calendarItem(withIdentifier: r.id) as? EKReminder else { return }
        item.isCompleted = true
        do { try ek.save(item, commit: true) } catch { lastError = error.localizedDescription }
        Task { await loadReminders() }
    }

    func deleteReminder(_ r: ReminderItem) {
        if isDemo {
            reminders.removeAll { $0.id == r.id }
            return
        }
        guard let item = ek.calendarItem(withIdentifier: r.id) as? EKReminder else { return }
        do { try ek.remove(item, commit: true) } catch { lastError = error.localizedDescription }
        Task { await loadReminders() }
    }

    func loadReminders() async {
        guard !isDemo else { return }
        guard reminderAccess else { reminders = []; return }
        let predicate = ek.predicateForIncompleteReminders(withDueDateStarting: nil, ending: nil, calendars: nil)
        let result: [EKReminder] = await withCheckedContinuation { cont in
            ek.fetchReminders(matching: predicate) { cont.resume(returning: $0 ?? []) }
        }
        reminders = result.map { r in
            ReminderItem(id: r.calendarItemIdentifier, title: r.title ?? "",
                         due: r.dueDateComponents.flatMap { Calendar.current.date(from: $0) },
                         dueHasTime: r.dueDateComponents?.hour != nil,
                         listID: r.calendar?.calendarIdentifier ?? "",
                         colorHex: r.calendar?.color?.hexString ?? "#F59E0B",
                         notes: r.notes)
        }
        .sorted { ($0.due ?? .distantFuture) < ($1.due ?? .distantFuture) }
    }
}
