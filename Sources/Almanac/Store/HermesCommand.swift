import AlmanacSyncKit
import AppKit
import EventKit
import Foundation

/// Headless command mode for the Hermes `almanac` plugin (Bridge/almanac, DEVELOPMENT.md).
///
///     open -g -n -W -a Almanac --args --hermes-command=<request.json>
///
/// Reads one JSON request, performs it with the same EventKit store the app uses (so Almanac's existing
/// calendar/reminder permission applies and no new permission is needed), writes `<request>.result.json`, exits.
/// Never asks for permission and never shows a window. Confirmation happens in the plugin, before the request.
enum HermesCommand {
    static let argPrefix = "--hermes-command="
    static let commandTimeout: TimeInterval = 25
    static let attachmentsChanged = Notification.Name("com.atlasomnia.almanac.attachmentsChanged")

    static var requestPath: String? {
        ProcessInfo.processInfo.arguments.first { $0.hasPrefix(argPrefix) }.map { String($0.dropFirst(argPrefix.count)) }
    }

    /// Called first thing in `AlmanacApp.init`; never returns in command mode.
    static func runIfRequested() {
        guard let path = requestPath else { return }
        NSApplication.shared.setActivationPolicy(.prohibited)
        let reqURL = URL(fileURLWithPath: path)
        let resultURL = URL(fileURLWithPath: path + ".result.json")
        // Command-only hard deadline, on a queue independent of the main actor.
        // Cancelling a Task cannot interrupt a blocked EventKit/main-thread call.
        // Terminating the process does not roll back a write that EventKit accepted.
        let watchdog = DispatchSource.makeTimerSource(queue: DispatchQueue.global(qos: .userInitiated))
        watchdog.schedule(deadline: .now() + commandTimeout)
        watchdog.setEventHandler {
            let out: [String: Any] = ["ok": false, "code": "timeout",
                                      "error": "Almanac's command exceeded its 25 second deadline."]
            if let data = try? JSONSerialization.data(withJSONObject: out, options: [.sortedKeys]) {
                try? data.write(to: resultURL, options: .atomic)
            }
            _exit(124)
        }
        watchdog.resume()
        // Keep the dispatch source alive until either path exits this process.
        defer { watchdog.cancel() }
        Task { @MainActor in
            var out: [String: Any]
            do {
                let data = try Data(contentsOf: reqURL)
                guard let req = try JSONSerialization.jsonObject(with: data) as? [String: Any] else { throw Failure.bad("Request must be a JSON object.") }
                out = try await Handler().handle(req)
                out["ok"] = true
            } catch let f as Failure {
                out = ["ok": false, "code": f.code, "error": f.message]
            } catch let f as EditGuard.Failure {
                out = ["ok": false, "code": f.code, "error": f.message]
            } catch {
                out = ["ok": false, "code": "error", "error": error.localizedDescription]
            }
            if let data = try? JSONSerialization.data(withJSONObject: out, options: [.sortedKeys]) {
                try? data.write(to: resultURL, options: .atomic)
            }
            exit(0)
        }
        while true { RunLoop.main.run(mode: .default, before: .distantFuture) }
    }

    struct Failure: Error {
        let code: String
        let message: String
        static func bad(_ m: String) -> Failure { Failure(code: "bad_request", message: m) }
        static let notFound = Failure(code: "not_found", message: "That event or reminder wasn't found. It may have been changed or deleted.")
    }

    // MARK: - Dates

    /// A date alone is a day on this Mac (never shifted by `zone`); wall-clock times are read in `zone` (see BridgeDates).
    static func parseDate(_ value: Any?, zone: TimeZone? = nil) -> (date: Date, hasTime: Bool)? {
        BridgeDates.parse(value, zone: zone).map { ($0.date, $0.hasTime) }
    }

    static func day(_ d: Date) -> String { BridgeDates.day(d) }

    static func iso(_ d: Date) -> String {
        let f = ISO8601DateFormatter()
        f.formatOptions = [.withInternetDateTime]
        f.timeZone = .current
        return f.string(from: d)
    }

    // MARK: - Handler

    @MainActor final class Handler {
        let store = CalendarStore(prefs: Preferences.shared)
        lazy var attachments: AttachmentStore = {
            let support = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            return AttachmentStore(root: support.appendingPathComponent("Almanac/Attachments", isDirectory: true))
        }()
        var ek: EKEventStore { store.ek }
        /// Reads the app's travel settings; the bridge never writes them.
        lazy var travel = TravelService(prefs: store.prefs, demo: false)

        func handle(_ req: [String: Any]) async throws -> [String: Any] {
            let op = req["op"] as? String ?? ""
            switch op {
            case "status":
                return ["calendarAccess": store.eventAccess, "reminderAccess": store.reminderAccess, "version": Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") ?? ""]
            case "calendars":
                try needEvents()
                let def = store.defaultEventCalendarID.flatMap(store.calendarInfo)
                return ["calendars": store.calendars.map(calendarJSON), "default": def?.title ?? "", "defaultId": def?.id ?? ""]
            case "find": return try find(req)
            case "get": return ["event": try json(resolve(req), detail: true)]
            case "create": return try create(req)
            case "find_time": return try findTime(req)
            case "search": return try search(req)
            case "templates": return ["templates": store.prefs.templates.map(templateJSON)]
            case "apply_template": return try applyTemplate(req)
            case "update": return try update(req)
            case "delete": return try delete(req)
            case "reminders": return try await reminders(req)
            case "reminder_lists":
                try needReminders()
                return ["lists": store.reminderLists.map(calendarJSON),
                        "defaultId": ek.defaultCalendarForNewReminders()?.calendarIdentifier ?? ""]
            case "create_reminder_pinned": return try await createReminder(req)
            case "complete_reminder", "delete_reminder": return try await changeReminder(req, delete: op == "delete_reminder")
            case "attachments": let e = try resolve(req); return ["event": json(e), "attachments": attachments.list(e.itemID).map(attachmentJSON)]
            case "attach": return try attach(req)
            case "attachment_file": return try attachmentFile(req)
            case "detach": return try detach(req)
            case "travel": return try await travelOp(req)
            default: throw Failure.bad("Unknown op \"\(op)\".")
            }
        }

        private func needEvents() throws {
            guard store.eventAccess else {
                throw Failure(code: "no_access", message: "Almanac doesn't have calendar access. Open Almanac on the Mac and allow access to Calendars.")
            }
        }

        private func needReminders() throws {
            guard store.reminderAccess else {
                throw Failure(code: "no_access", message: "Almanac doesn't have reminders access. Open Almanac on the Mac and allow access to Reminders.")
            }
        }

        // MARK: events

        private func allEvents(from start: Date, to end: Date, calendars: [EKCalendar]? = nil) -> [CalEvent] {
            ek.events(matching: ek.predicateForEvents(withStart: start, end: end, calendars: calendars)).map(store.model)
                .sorted { $0.start < $1.start }
        }

        private func calendarJSON(_ c: CalendarInfo) -> [String: Any] {
            ["id": c.id, "title": c.title, "account": c.sourceTitle, "accountId": c.sourceID, "writable": c.writable, "color": c.colorHex]
        }

        func json(_ e: CalEvent, detail: Bool = false) -> [String: Any] {
            let info = store.calendarInfo(e.calendarID)
            var d: [String: Any] = [
                "id": e.itemID, "occurrence": HermesCommand.iso(e.start), "title": e.title,
                "start": HermesCommand.iso(e.start), "end": HermesCommand.iso(e.end), "allDay": e.isAllDay,
                "calendar": info?.title ?? "", "calendarId": e.calendarID, "color": info?.colorHex ?? "#3B82F6",
                "account": info?.sourceTitle ?? "", "editable": e.editable,
                "recurring": e.isRecurring, "attachments": attachments.list(e.itemID).count,
            ]
            if let z = e.timeZoneID { d["timeZone"] = z }
            if e.isAllDay {
                // The days themselves, so clients in other zones don't read the Mac's midnight as the day before/after.
                let days = BridgeDates.allDayDays(start: e.start, end: e.end)
                d["startDate"] = days.first
                d["endDate"] = days.last
            }
            if let l = e.location, !l.isEmpty { d["location"] = l }
            if detail {
                if let n = e.notes, !n.isEmpty { d["notes"] = String(n.prefix(EditGuard.notesPreviewLimit)) }
                // Fingerprint of the full notes for `expect`, and whether `notes` above is only a preview.
                d["notesDigest"] = EditGuard.notesDigest(e.notes)
                if EditGuard.notesArePreview(e.notes) { d["notesTruncated"] = true }
                if let u = e.url { d["url"] = u.absoluteString }
                if !e.attendees.isEmpty { d["attendees"] = Array(e.attendees.prefix(30)) }
                if !e.alarmMinutes.isEmpty { d["alertMinutes"] = e.alarmMinutes }
                if let r = e.recurrence { d["recurrence"] = r.rawValue }
            }
            return d
        }

        private func find(_ req: [String: Any]) throws -> [String: Any] {
            try needEvents()
            let now = Date()
            let start = HermesCommand.parseDate(req["start"])?.date ?? Calendar.current.startOfDay(for: now)
            var end = BridgeDates.parse(req["end"]).map { BridgeDates.inclusiveEnd($0) }   // a date alone includes that day
                ?? Calendar.current.date(byAdding: .day, value: 7, to: start)!
            if end <= start { end = Calendar.current.date(byAdding: .day, value: 1, to: start)! }
            guard end.timeIntervalSince(start) <= 400 * 86_400 else { throw Failure.bad("Search at most about 13 months at a time.") }
            var cals: [EKCalendar]?
            if let info = try namedCalendar(id: req["calendarId"], title: req["calendar"]) { cals = [try ekCalendar(info)] }
            var events = allEvents(from: start, to: end, calendars: cals)
            if let text = req["query"] as? String, case let q = SearchQuery(text), !q.isEmpty {
                // Same matching as the app's search field (words in any order, "exact phrases", accents ignored).
                events = events.filter { q.matches($0, calendarTitle: store.calendarInfo($0.calendarID)?.title ?? "") }
            }
            let limit = min(max(req["limit"] as? Int ?? 25, 1), 2000)
            return ["events": events.prefix(limit).map { json($0) }, "total": events.count, "truncated": events.count > limit,
                    "start": HermesCommand.iso(start), "end": HermesCommand.iso(end)]
        }

        /// The exact occurrence named by {event: {id, occurrence}}.
        func resolve(_ req: [String: Any]) throws -> CalEvent { try resolveExact(req, write: false).event }

        /// The occurrence whose id and start match exactly, with its EventKit object. A given occurrence that no longer
        /// matches is never replaced by another one (for a repeating event that would be the first in the series).
        /// Only reads of a non-repeating event may leave out the occurrence.
        func resolveExact(_ req: [String: Any], write: Bool) throws -> (event: CalEvent, ek: EKEvent) {
            try needEvents()
            guard let ref = req["event"] as? [String: Any], let id = ref["id"] as? String, !id.isEmpty else {
                throw Failure.bad("Missing event.id (from a find result).")
            }
            guard ref["occurrence"] != nil else {
                guard !write else { throw Failure.bad("Changes need event.occurrence from a find result.") }
                guard let e = ek.calendarItem(withIdentifier: id) as? EKEvent else { throw Failure.notFound }
                if e.hasRecurrenceRules { throw Failure.bad("This event repeats; pass event.occurrence from a find result.") }
                return (store.model(e), e)
            }
            guard let occ = HermesCommand.parseDate(ref["occurrence"])?.date else {
                throw Failure.bad("event.occurrence must be the ISO 8601 start from a find result.")
            }
            let hits = ek.events(matching: ek.predicateForEvents(withStart: occ.addingTimeInterval(-1), end: occ.addingTimeInterval(86_400 * 2), calendars: nil))
            if let e = EditGuard.exactOccurrence(hits, id: id, at: occ, idOf: { $0.calendarItemIdentifier }, startOf: { $0.startDate }) {
                return (store.model(e), e)
            }
            if ek.calendarItem(withIdentifier: id) != nil {
                throw Failure(code: "changed", message: "That event is no longer at the time that was reviewed: it was moved, changed or removed "
                              + "elsewhere. Nothing was changed. Reload it to see the latest version.")
            }
            throw Failure.notFound
        }

        private func current(_ e: CalEvent) -> EditGuard.Current {
            EditGuard.Current(title: e.title, start: e.start, end: e.end, allDay: e.isAllDay, timeZone: e.timeZoneID,
                              location: e.location, notes: e.notes, url: e.url?.absoluteString, calendarId: e.calendarID,
                              alertMinutes: e.alarmMinutes)
        }

        /// Serializes Almanac edits across processes; see `EditGuard.guarded`.
        private var editLock: URL {
            FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
                .appendingPathComponent("Almanac/HermesEdit.lock")
        }

        /// Validates `expect`, then under the edit lock finds the exact occurrence, refuses if it changed since it was
        /// reviewed (including every field this edit overwrites), and only then writes. Never retries.
        private func guardedEdit<T>(_ req: [String: Any], fields: [String: Any]?, _ write: (CalEvent, EKEvent) throws -> T) throws -> T {
            try EditGuard.guarded(expect: req["expect"], fields: fields, lock: editLock,
                                  parseDate: { HermesCommand.parseDate($0)?.date },
                                  resolve: { () throws -> (EditGuard.Current, (CalEvent, EKEvent)) in
                                      let (target, e) = try resolveExact(req, write: true)
                                      guard target.editable else { throw Failure(code: "read_only", message: "That calendar is read-only.") }
                                      return (current(target), (target, e))
                                  },
                                  write: { try write($0.0, $0.1) })
        }

        /// The one calendar named by `calendarId` and/or `calendar` (a name), or nil when neither is given.
        /// A name shared by calendars in different accounts is refused, never guessed (CalendarIdentity).
        private func namedCalendar(id: Any?, title: Any?) throws -> CalendarInfo? {
            if let id, !(id is String) { throw Failure.bad("calendarId must be text.") }
            if let title, !(title is String) { throw Failure.bad("calendar must be a calendar name.") }
            let id = id as? String, name = title as? String ?? ""
            switch CalendarIdentity.resolve(id: id, title: name, in: store.calendars) {
            case .none: return nil
            case let .found(c): return c
            case .unknown:
                if let id, !id.isEmpty {
                    throw Failure(code: "unknown_calendar", message: "No calendar on this Mac has calendarId \"\(id)\". Look the calendars up again.")
                }
                throw Failure(code: "unknown_calendar", message: "No calendar matches \"\(name)\".")
            case let .ambiguous(hits):
                throw Failure(code: "ambiguous_calendar", message: CalendarIdentity.ambiguityMessage(name, hits))
            case let .mismatch(c):
                throw Failure(code: "calendar_mismatch", message: "calendarId \(c.id) is \(CalendarIdentity.label(c)), not \"\(name)\". Look the calendars up again.")
            }
        }

        private func ekCalendar(_ info: CalendarInfo) throws -> EKCalendar {
            guard let c = ek.calendar(withIdentifier: info.id) else {
                throw Failure(code: "unknown_calendar", message: "\(CalendarIdentity.label(info)) is no longer on this Mac.")
            }
            return c
        }

        /// The calendar an event is to be put in, from fields.calendarId / fields.calendar; nil keeps the current one
        /// (or the default for a new event). A read-only calendar is refused, never swapped for another.
        private func calendarFor(_ f: [String: Any]) throws -> EKCalendar? {
            guard let info = try namedCalendar(id: f["calendarId"], title: f["calendar"]) else { return nil }
            guard info.writable else {
                throw Failure(code: "read_only", message: "\(CalendarIdentity.label(info)) is read-only. Nothing was changed.")
            }
            return try ekCalendar(info)
        }

        private func apply(_ f: [String: Any], to e: EKEvent, isNew: Bool) throws {
            let calendar = try calendarFor(f)
            if let t = f["title"] as? String { e.title = String(t.prefix(500)) }
            // Dates alone are Mac days; wall clocks are read in the event's (new or kept) zone; new timed events always
            // get an explicit zone (the given one, else this Mac's). See BridgeDates.resolve.
            let was = isNew ? nil : BridgeDates.Existing(start: e.startDate, end: e.endDate, allDay: e.isAllDay, zone: e.timeZone)
            let t: BridgeDates.Times
            do { t = try BridgeDates.resolve(f, existing: was) } catch let p as BridgeDates.Problem { throw Failure.bad(p.message) }
            if isNew || e.isAllDay != t.allDay { e.isAllDay = t.allDay }
            if isNew || e.timeZone?.identifier != t.zoneID { e.timeZone = t.zoneID.flatMap(TimeZone.init(identifier:)) }
            if isNew || e.startDate != t.start { e.startDate = t.start }
            if isNew || e.endDate != t.end { e.endDate = t.end }
            if let l = f["location"] as? String { e.location = l.isEmpty ? nil : String(l.prefix(500)) }
            if let n = f["notes"] as? String { e.notes = n.isEmpty ? nil : String(n.prefix(10_000)) }
            if let u = f["url"] as? String { e.url = u.isEmpty ? nil : URL(string: u) }
            if let calendar { e.calendar = calendar }
            if let a = f["alertMinutes"] {
                e.alarms = (e.alarms ?? []).filter { $0.absoluteDate != nil }
                if let m = a as? Int, m >= 0 { e.addAlarm(EKAlarm(relativeOffset: TimeInterval(-m * 60))) }
            }
            if isNew, let r = (f["recurrence"] as? String).flatMap(Recurrence.init(rawValue:)) {
                e.addRecurrenceRule(EKRecurrenceRule(recurrenceWith: r.ekFrequency, interval: 1, end: nil))
            }
        }

        // MARK: search (§1) — same window, matching and order as the app's search field

        private func search(_ req: [String: Any]) throws -> [String: Any] {
            try needEvents()
            let q = SearchQuery(req["query"] as? String ?? "")
            guard !q.isEmpty else { throw Failure.bad("Type something to search for.") }
            let now = Date()
            let range = SearchWindow.range(around: now)
            let cals = store.calendars.filter { !store.prefs.hiddenCalendarKeys.contains($0.stableKey) }
                .compactMap { ek.calendar(withIdentifier: $0.id) }
            let found = allEvents(from: range.start, to: range.end, calendars: cals.isEmpty ? nil : cals)
                .filter { q.matches($0, calendarTitle: store.calendarInfo($0.calendarID)?.title ?? "") }
            let ordered = SearchWindow.order(found, now: now)
            let upcoming = ordered.filter { $0.end > now }, past = ordered.filter { $0.end <= now }
            let limit = min(max(req["limit"] as? Int ?? 300, 1), 300)
            return ["upcoming": upcoming.prefix(limit).map { json($0) }, "past": past.prefix(limit).map { json($0) },
                    "totalUpcoming": upcoming.count, "totalPast": past.count,
                    "start": HermesCommand.iso(range.start), "end": HermesCommand.iso(range.end)]
        }

        // MARK: find a time (§3)

        /// Times when the user (this Mac's calendars) and the given people are all free. Read-only.
        private func findTime(_ req: [String: Any]) throws -> [String: Any] {
            try needEvents()
            let cal = Calendar.current
            let prefs = store.prefs
            let minutes = req["durationMinutes"] as? Int ?? 30
            guard (5...480).contains(minutes) else { throw Failure.bad("durationMinutes must be 5–480.") }
            let dayCount = min(max(req["days"] as? Int ?? 5, 1), 14)
            let from = cal.startOfDay(for: max(Date(), HermesCommand.parseDate(req["start"])?.date ?? Date()))
            let includeWeekends = req["includeWeekends"] as? Bool ?? prefs.includeWeekends
            let span = dayCount * 2 + 4
            let days = Array((0..<span).compactMap { cal.date(byAdding: .day, value: $0, to: from) }
                .filter { includeWeekends || !cal.isDateInWeekend($0) }.prefix(dayCount))
            guard let last = days.last else { return ["times": [], "total": 0] }
            let end = cal.date(byAdding: .day, value: 1, to: last)!
            var people = [PersonBusy(who: "me", busy: allEvents(from: from, to: end).filter { !$0.isAllDay && !$0.isFree }
                .map { DateInterval(start: $0.start, end: max($0.start, $0.end)) })]
            for case let o as [String: Any] in (req["others"] as? [Any] ?? []).prefix(20) {
                let busy: [DateInterval] = (o["busy"] as? [Any] ?? []).prefix(2000).compactMap { b in
                    guard let b = b as? [String: Any], let s = HermesCommand.parseDate(b["start"])?.date,
                          let e = HermesCommand.parseDate(b["end"])?.date, e > s else { return nil }
                    return DateInterval(start: s, end: e)
                }
                people.append(PersonBusy(who: String((o["who"] as? String ?? "someone").prefix(200)), busy: busy))
            }
            let startHour = min(max(req["startHour"] as? Int ?? prefs.workdayStartHour, 0), 23)
            let endHour = min(max(req["endHour"] as? Int ?? prefs.workdayEndHour, startHour + 1), 24)
            let all = GroupScheduling.candidates(people: people, days: days, startHour: startHour, endHour: endHour,
                                                 durationMinutes: minutes, now: Date(), calendar: cal)
            let limit = min(max(req["limit"] as? Int ?? GroupScheduling.maxProposedTimes, 1), 50)
            let picked = GroupScheduling.suggest(all, limit: limit, calendar: cal)
            return ["times": picked.map { ["start": HermesCommand.iso($0.start), "end": HermesCommand.iso($0.end)] },
                    "total": all.count, "people": people.map(\.who),
                    "workingHours": "\(startHour):00–\(endHour):00",
                    "text": GroupScheduling.proposalText(title: req["title"] as? String ?? "", times: picked)]
        }

        // MARK: templates (§9)

        private func templateJSON(_ t: EventTemplate) -> [String: Any] {
            var d: [String: Any] = ["name": t.name, "title": t.title, "durationMinutes": t.durationMinutes, "allDay": t.allDay]
            if !t.location.isEmpty { d["location"] = t.location }
            if let k = t.calendarKey {
                if case let .found(c) = CalendarIdentity.resolve(stableKey: k, in: store.calendars) {
                    d["calendar"] = c.title; d["calendarId"] = c.id; d["account"] = c.sourceTitle
                } else {
                    d["calendar"] = k
                }
            }
            if let s = t.startTime { d["startTime"] = s }
            if let a = t.alertMinutes { d["alertMinutes"] = a }
            if let z = t.timeZoneID { d["timeZone"] = z }
            return d
        }

        /// Event fields from a template, with the caller's fields on top. Nothing is saved: the caller shows the
        /// result for approval and then creates it. An explicit start time wins over the template's fixed time.
        private func applyTemplate(_ req: [String: Any]) throws -> [String: Any] {
            let name = (req["template"] as? String ?? "").trimmingCharacters(in: .whitespaces).lowercased()
            guard let t = store.prefs.templates.first(where: { $0.name.lowercased() == name })
                    ?? store.prefs.templates.first(where: { $0.name.lowercased().hasPrefix(name) && !name.isEmpty }) else {
                throw Failure(code: "unknown_template", message: "No template named \"\(req["template"] as? String ?? "")\". Use almanac_lookup what=templates.")
            }
            let given = req["fields"] as? [String: Any] ?? [:]
            // All-day templates are days on this Mac; a zone would move their day.
            let zone = t.allDay ? nil : t.timeZoneID.flatMap(TimeZone.init(identifier:))
            let anchor = HermesCommand.parseDate(given["start"], zone: zone)
            var tt = t
            if t.allDay { tt.timeZoneID = nil }
            if anchor?.hasTime == true { tt.startTime = nil }
            let times = tt.times(anchor: anchor?.date ?? Date(), anchorHasTime: anchor?.hasTime ?? false)
            var f: [String: Any] = ["title": t.title, "allDay": t.allDay]
            if t.allDay {
                let cal = Calendar.current
                f["start"] = HermesCommand.day(times.start)
                f["end"] = HermesCommand.day(cal.date(byAdding: .day, value: -1, to: times.end)!)
            } else {
                f["start"] = HermesCommand.iso(times.start)
                f["end"] = HermesCommand.iso(times.end)
            }
            if !t.location.isEmpty { f["location"] = t.location }
            if !t.notes.isEmpty { f["notes"] = t.notes }
            if !t.url.isEmpty { f["url"] = t.url }
            if let a = t.alertMinutes { f["alertMinutes"] = a }
            if let z = t.timeZoneID { f["timeZone"] = z }
            // The template's calendar, by id. A caller's own calendar/calendarId replaces it below. If the saved
            // calendar is gone, read-only, or its "Account/Calendar" name is shared, refuse rather than use the default.
            if let k = t.calendarKey, given["calendar"] == nil, given["calendarId"] == nil {
                try needEvents()
                switch CalendarIdentity.resolve(stableKey: k, in: store.calendars) {
                case let .found(c) where c.writable:
                    f["calendar"] = c.title; f["calendarId"] = c.id
                case let .found(c):
                    throw Failure(code: "read_only", message: "Template \"\(t.name)\" uses \(CalendarIdentity.label(c)), which is read-only. Pass fields.calendarId to choose another calendar.")
                case let .ambiguous(hits):
                    throw Failure(code: "ambiguous_calendar", message: "Template \"\(t.name)\": " + CalendarIdentity.ambiguityMessage(k, hits))
                default:
                    throw Failure(code: "unknown_calendar", message: "Template \"\(t.name)\" uses calendar \"\(k)\", which isn't on this Mac. Pass fields.calendarId to choose one.")
                }
            }
            for (k, v) in given where k != "start" || anchor?.hasTime == true { f[k] = v }
            if given["end"] == nil, given["start"] != nil, anchor?.hasTime == true, !t.allDay {
                f["end"] = HermesCommand.iso(times.end)
            }
            return ["template": t.name, "fields": f]
        }

        private func create(_ req: [String: Any]) throws -> [String: Any] {
            try needEvents()
            guard let f = req["fields"] as? [String: Any], let title = f["title"] as? String,
                  !title.trimmingCharacters(in: .whitespaces).isEmpty else { throw Failure.bad("A title is required.") }
            guard HermesCommand.parseDate(f["start"]) != nil else { throw Failure.bad("A start date/time is required (ISO 8601).") }
            let e = EKEvent(eventStore: ek)
            e.calendar = ek.defaultCalendarForNewEvents
            try apply(f, to: e, isNew: true)
            guard e.calendar != nil else { throw Failure(code: "no_calendar", message: "There is no default calendar for new events.") }
            try ek.save(e, span: .futureEvents, commit: true)
            return ["event": json(store.model(e), detail: true)]
        }

        private func update(_ req: [String: Any]) throws -> [String: Any] {
            guard let fields = req["fields"] as? [String: Any], !fields.isEmpty else { throw Failure.bad("Nothing to change.") }
            return try guardedEdit(req, fields: fields) { target, e in
                let before = json(target, detail: true)
                try apply(fields, to: e, isNew: false)
                let span: EKSpan = (req["scope"] as? String) == "future" ? .futureEvents : .thisEvent
                try ek.save(e, span: span, commit: true)
                return ["before": before, "event": json(store.model(e), detail: true)]
            }
        }

        private func delete(_ req: [String: Any]) throws -> [String: Any] {
            try guardedEdit(req, fields: nil) { target, e in
                let snapshot = json(target, detail: true)
                let span: EKSpan = (req["scope"] as? String) == "future" ? .futureEvents : .thisEvent
                try ek.remove(e, span: span, commit: true)
                var out: [String: Any] = ["deleted": snapshot, "scope": span == .futureEvents ? "future" : "occurrence"]
                let files = attachments.list(target.itemID)
                if !files.isEmpty {
                    out["attachmentsKept"] = files.count
                    out["attachmentsNote"] = "Attached files were kept on the Mac; Almanac can remove them."
                }
                return out
            }
        }

        // MARK: reminders

        private func reminderJSON(_ r: ReminderItem) -> [String: Any] {
            var d: [String: Any] = ["id": r.id, "title": r.title, "list": store.calendarInfo(r.listID)?.title ?? "",
                                    "color": store.calendarInfo(r.listID)?.colorHex ?? r.colorHex]
            if let due = r.due { d["due"] = r.dueHasTime ? HermesCommand.iso(due) : String(HermesCommand.iso(due).prefix(10)); d["dueHasTime"] = r.dueHasTime }
            if let n = r.notes, !n.isEmpty { d["notes"] = String(n.prefix(1000)) }
            return d
        }

        private func loadedReminders() async throws -> [ReminderItem] {
            try needReminders()
            await store.loadReminders()
            return store.reminders
        }

        private func reminders(_ req: [String: Any]) async throws -> [String: Any] {
            var rs = try await loadedReminders()
            if let q = (req["query"] as? String)?.lowercased(), !q.isEmpty {
                rs = rs.filter { ($0.title + " " + ($0.notes ?? "")).lowercased().contains(q) }
            }
            let limit = min(max(req["limit"] as? Int ?? 50, 1), 200)
            return ["reminders": rs.prefix(limit).map(reminderJSON), "total": rs.count]
        }

        private func createReminder(_ req: [String: Any]) async throws -> [String: Any] {
            try needReminders()
            guard let f = req["fields"] as? [String: Any], let title = f["title"] as? String,
                  !title.trimmingCharacters(in: .whitespaces).isEmpty else { throw Failure.bad("A title is required.") }
            let r = EKReminder(eventStore: ek)
            r.title = String(title.prefix(500))
            guard let id = f["listId"] as? String, !id.isEmpty,
                  let list = ek.calendars(for: .reminder).first(where: { $0.calendarIdentifier == id }),
                  list.allowsContentModifications, list.title == (f["list"] as? String),
                  (list.source?.sourceIdentifier ?? "local") == (f["accountId"] as? String),
                  (list.source?.title ?? "On My Mac") == (f["account"] as? String) else {
                throw Failure(code: "changed", message: "The approved list or account changed. Review the reminder again.")
            }
            r.calendar = list
            if let raw = f["due"] as? String, !raw.trimmingCharacters(in: .whitespaces).isEmpty, HermesCommand.parseDate(raw) == nil {
                throw Failure.bad("due must be a date (2026-11-05) or an ISO 8601 date-time (2026-11-05T09:00:00-05:00).")
            }
            if let due = HermesCommand.parseDate(f["due"]) {
                let comps: Set<Calendar.Component> = due.hasTime ? [.year, .month, .day, .hour, .minute] : [.year, .month, .day]
                r.dueDateComponents = Calendar.current.dateComponents(comps, from: due.date)
                if due.hasTime { r.addAlarm(EKAlarm(absoluteDate: due.date)) }
            }
            if let n = f["notes"] as? String, !n.isEmpty { r.notes = String(n.prefix(10_000)) }
            try ek.save(r, commit: true)
            return ["reminder": ["id": r.calendarItemIdentifier, "title": r.title ?? "", "list": r.calendar?.title ?? ""]]
        }

        private func changeReminder(_ req: [String: Any], delete: Bool) async throws -> [String: Any] {
            try needReminders()
            guard let id = req["id"] as? String, let r = ek.calendarItem(withIdentifier: id) as? EKReminder else { throw Failure.notFound }
            if let t = req["expectTitle"] as? String, t != (r.title ?? "") {
                throw Failure(code: "changed", message: "The reminder changed after it was reviewed. Nothing was changed.")
            }
            let snapshot: [String: Any] = ["id": id, "title": r.title ?? "", "list": r.calendar?.title ?? ""]
            if delete {
                try ek.remove(r, commit: true)
                return ["deleted": snapshot]
            }
            r.isCompleted = true
            try ek.save(r, commit: true)
            return ["completed": snapshot]
        }

        // MARK: attachments

        private func attachmentJSON(_ r: AttachmentRecord) -> [String: Any] {
            ["id": r.id, "fileName": r.fileName, "bytes": r.byteCount, "type": r.contentType, "added": HermesCommand.iso(r.addedAt)]
        }

        private func changedAttachments() {
            DistributedNotificationCenter.default().postNotificationName(HermesCommand.attachmentsChanged, object: nil,
                                                                         userInfo: nil, deliverImmediately: true)
        }

        private func attach(_ req: [String: Any]) throws -> [String: Any] {
            let e = try resolve(req)
            guard let path = req["path"] as? String, path.hasPrefix("/") else { throw Failure.bad("path must be an absolute file path.") }
            let url = URL(fileURLWithPath: path).resolvingSymlinksInPath()
            var isDir: ObjCBool = false
            guard FileManager.default.fileExists(atPath: url.path, isDirectory: &isDir), !isDir.boolValue else {
                throw Failure(code: "no_file", message: "No file at that path.")
            }
            do {
                let r = try attachments.add(file: url, to: e.itemID)
                changedAttachments()
                return ["event": json(e), "attachment": attachmentJSON(r), "storedOnThisMacOnly": true]
            } catch let err as AttachmentError {
                throw Failure(code: "attachment", message: err.localizedDescription)
            }
        }

        /// Absolute path of a stored copy, for the Hermes panel to download. Never follows symlinks.
        private func attachmentFile(_ req: [String: Any]) throws -> [String: Any] {
            let e = try resolve(req)
            guard let id = req["attachmentId"] as? String, let r = attachments.list(e.itemID).first(where: { $0.id == id }) else {
                throw Failure(code: "not_found", message: "That attachment wasn't found on this event.")
            }
            let url = attachments.url(of: r, eventKey: e.itemID)
            let values = try? url.resourceValues(forKeys: [.isSymbolicLinkKey, .isRegularFileKey])
            guard values?.isSymbolicLink != true, values?.isRegularFile == true else {
                throw Failure(code: "not_found", message: "The stored copy of that file is missing.")
            }
            return ["path": url.path, "attachment": attachmentJSON(r), "root": attachments.root.path]
        }

        private func detach(_ req: [String: Any]) throws -> [String: Any] {
            let e = try resolve(req)
            guard let id = req["attachmentId"] as? String, let r = attachments.list(e.itemID).first(where: { $0.id == id }) else {
                throw Failure(code: "not_found", message: "That attachment wasn't found on this event.")
            }
            try attachments.remove(r, from: e.itemID)
            changedAttachments()
            return ["event": json(e), "removed": attachmentJSON(r)]
        }

        // MARK: travel (Apple Maps ETA + depart-by, for the heartbeat)

        /// One event (`event` {id, occurrence} or top-level id/occurrence) or located events in a start/end window.
        /// Read-only: uses the app's travel settings and home address, never returns the address itself.
        private func travelOp(_ req: [String: Any]) async throws -> [String: Any] {
            let r: TravelBridge.Request
            do { r = try TravelBridge.Request.parse(req) } catch let b as TravelBridge.BadRequest { throw Failure.bad(b.message) }
            switch r.target {
            case let .single(ref):
                let e = try resolve(["event": ref])
                let out = await travel.awaitedEstimate(for: e, dayEvents: store.events(onDayOf: e.start), transport: r.transport, timeout: r.timeout)
                var d = TravelBridge.json(out, iso: HermesCommand.iso)
                d["event"] = json(e)
                return d
            case .window:
                try needEvents()
                guard let start = HermesCommand.parseDate(req["start"])?.date else { throw Failure.bad("start must be an ISO 8601 date or date-time.") }
                var end = HermesCommand.parseDate(req["end"])?.date ?? Calendar.current.date(byAdding: .day, value: 1, to: start)!
                if end <= start { end = Calendar.current.date(byAdding: .day, value: 1, to: start)! }
                guard end.timeIntervalSince(start) <= 8 * 86_400 else { throw Failure.bad("Ask for travel over at most 8 days at a time.") }
                let located = allEvents(from: start, to: end).filter { TravelPlanner.needsTravel($0) }
                let picked = Array(located.prefix(r.limit))
                let outs = await TravelBridge.batch(picked) { e, remaining in
                    await self.travel.awaitedEstimate(for: e, dayEvents: self.store.events(onDayOf: e.start), transport: r.transport,
                                                      timeout: min(r.timeout, remaining))
                }
                let items: [[String: Any]] = zip(picked, outs).map { e, o in
                    var d = TravelBridge.json(o, iso: HermesCommand.iso)
                    d["event"] = json(e)
                    return d
                }
                return ["items": items, "total": located.count, "truncated": located.count > picked.count,
                        "start": HermesCommand.iso(start), "end": HermesCommand.iso(end)]
            }
        }
    }
}
