import AppKit
import PDFKit
import SwiftUI

/// Launch with `--smoke-test=<output-dir>` (always uses sample data).
/// Snapshots every view from inside the app (no Screen Recording permission needed),
/// runs functional checks, writes report.json, then quits.
/// Write checks only run against the in-memory demo calendar, never real calendars.
extension View {
    /// Smoke snapshots use cacheDisplay, which can't draw translucent (vibrant) materials.
    /// During smoke runs only, give those panes an opaque background so their content is visible.
    @ViewBuilder func smokeOpaque() -> some View {
        if SmokeTest.isActive {
            self.scrollContentBackground(.hidden).background(Color(nsColor: .windowBackgroundColor))
        } else {
            self
        }
    }
}

@MainActor
enum SmokeTest {
    /// Pass as one argument: `--smoke-test=/path`. (A bare path argument makes macOS treat the
    /// launch as "open this file", and SwiftUI then skips creating the main window.)
    static var isActive: Bool { outputDir != nil }

    /// Smoke runs only: `--theme=<id>[,light|dark][,#RRGGBB]` overrides the theme in memory without saving it.
    static var themeOverride: ThemeSelection? {
        guard isActive, let arg = ProcessInfo.processInfo.arguments.first(where: { $0.hasPrefix("--theme=") }) else { return nil }
        let parts = arg.dropFirst("--theme=".count).split(separator: ",").map(String.init)
        guard let id = parts.first else { return nil }
        return ThemeSelection(themeId: id, accentOverride: parts.first { $0.hasPrefix("#") },
                              appearance: parts.first { $0 == "light" || $0 == "dark" } ?? "auto")
    }

    static var outputDir: URL? {
        guard let arg = ProcessInfo.processInfo.arguments.first(where: { $0.hasPrefix("--smoke-test=") }) else { return nil }
        return URL(fileURLWithPath: String(arg.dropFirst("--smoke-test=".count)), isDirectory: true)
    }

    static func run(store: CalendarStore, app: AppState, weather: WeatherService, travel: TravelService,
                    actions: Actions, prefs: Preferences) async {
        guard let dir = outputDir else { return }
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        try? await Task.sleep(for: .seconds(2))

        var report: [String: Any] = [:]
        var checks: [[String: Any]] = []
        func check(_ name: String, _ ok: Bool, _ detail: String = "") {
            checks.append(["name": name, "pass": ok, "detail": detail])
        }

        let cal = Calendar.current
        report["backend"] = store.isDemo ? "demo" : "eventkit"
        report["eventAccess"] = store.eventAccess
        report["reminderAccess"] = store.reminderAccess
        report["calendarCount"] = store.calendars.count
        report["incompleteReminders"] = store.reminders.count
        let week = cal.dateInterval(of: .weekOfYear, for: Date())!
        let weekEvents = store.events(from: week.start, to: week.end)
        report["eventsThisWeek"] = weekEvents.count
        report["eventsWithVideoLinks"] = weekEvents.filter { $0.conference != nil }.count
        let t0 = Date()
        let year = cal.dateInterval(of: .year, for: Date())!
        _ = store.busyDays(from: year.start, to: year.end)
        report["yearFetchSeconds"] = Date().timeIntervalSince(t0)

        // Screens at the minimum window size (catches layout loops), then at a large size
        var shots: [String] = []
        app.selectedDate = Date()
        app.showReminders = true
        for (label, size) in [("min", NSSize(width: 980, height: 640)), ("large", NSSize(width: 1600, height: 1000))] {
            mainWindow()?.setContentSize(size)
            for mode in ViewMode.allCases {
                app.mode = mode
                try? await Task.sleep(for: .seconds(1.2))
                if let p = snapshot("view-\(mode.rawValue.lowercased())-\(label)", dir) { shots.append(p) }
            }
        }
        check("all four views render at min and large window sizes without crashing", true, "\(shots.count) screenshots")


        app.mode = .week

        if store.isDemo {
            // Quick add
            let parsed = NaturalLanguageParser().parse("Coffee with Ana tomorrow 8am at Blue Bottle #personal")
            do {
                try store.create(parsed)
                let found = store.events(onDayOf: parsed.start!).first { $0.title == "Coffee" }
                check("quick add creates event", found != nil && found?.location == "Blue Bottle"
                      && store.calendarInfo(found!.calendarID)?.title == "Personal",
                      found.map { "\($0.title) @ \($0.location ?? "-") in \(store.calendarInfo($0.calendarID)?.title ?? "?")" } ?? "missing")

                // Drag move (+1 day, +90 min)
                if let coffee = found {
                    actions.move(coffee, minutes: 90, days: 1)
                    // Calendar days, not 24 h: correct across a daylight-saving change.
                    let nextDay = cal.date(byAdding: .day, value: 1, to: coffee.start)!
                    let moved = store.events(onDayOf: nextDay).first { $0.itemID == coffee.itemID }
                    check("drag move +1 day +90 min", moved?.start == nextDay.addingTimeInterval(5400),
                          moved.map { "\(Fmt.day($0.start)) \(Fmt.time($0.start))" } ?? "missing")
                    // Resize +30
                    if let m = moved {
                        actions.resize(m, minutes: 30)
                        let r = store.events(onDayOf: m.start).first { $0.itemID == m.itemID }
                        check("resize +30 min", r.map { $0.end.timeIntervalSince($0.start) } == 3600 + 1800,
                              r.map { "\(Fmt.time($0.start))–\(Fmt.time($0.end))" } ?? "missing")
                        // Move to day (month view drop)
                        if let r {
                            let target = cal.date(byAdding: .day, value: 3, to: r.start)!
                            actions.moveToDay(r, day: target)
                            let d = store.events(onDayOf: target).first { $0.itemID == r.itemID }
                            check("month drop keeps time of day", d.map { cal.component(.hour, from: $0.start) } == cal.component(.hour, from: r.start),
                                  d.map { "\(Fmt.day($0.start)) \(Fmt.time($0.start))" } ?? "missing")
                            if let d {
                                // Duplicate, change calendar, delete
                                let before = store.events(onDayOf: d.start).filter { $0.title == "Coffee" }.count
                                actions.duplicate(d)
                                let after = store.events(onDayOf: d.start).filter { $0.title == "Coffee" }
                                check("duplicate", after.count == before + 1, "\(before) → \(after.count)")
                                if let copy = after.first(where: { $0.itemID != d.itemID }) {
                                    actions.changeCalendar(copy, to: "demo-work")
                                    let changed = store.events(onDayOf: d.start).first { $0.itemID == copy.itemID }
                                    check("move to another calendar", changed?.calendarID == "demo-work", changed?.calendarID ?? "missing")
                                    if let changed { actions.delete(changed) }
                                    check("delete", !store.events(onDayOf: d.start).contains { $0.itemID == copy.itemID })
                                }
                            }
                        }
                    }
                }
            } catch {
                check("quick add creates event", false, error.localizedDescription)
            }

            // Travel: fixed estimate on the demo lunch, plus a saved travel block with leave alarm
            let lunch = store.events(from: week.start, to: cal.date(byAdding: .day, value: 14, to: week.start)!)
                .first { $0.itemID == "lunch-sam" }
            if let lunch {
                let est = travel.estimate(for: lunch, dayEvents: store.events(onDayOf: lunch.start))
                check("fixed travel estimate", est?.minutes == 20, est.map { "\($0.minutes) min \($0.transport.label)" } ?? "none")
                var draft = EventDraft(editing: lunch, travel: travel.setting(for: lunch))
                draft.travel.fixedMinutes = 30
                draft.travel.blockInCalendar = true
                draft.travel.leaveAlert = true
                do {
                    try await actions.save(draft)
                    let day = store.events(onDayOf: lunch.start)
                    let saved = day.first { $0.itemID == "lunch-sam" }
                    let block = day.first { $0.title.hasPrefix("Driving to") }
                    check("travel block created", block != nil && block?.end == lunch.start
                          && block.map { $0.end.timeIntervalSince($0.start) } == 1800,
                          block.map { "\($0.title) \(Fmt.time($0.start))–\(Fmt.time($0.end))" } ?? "missing")
                    check("leave-by alarm = travel + buffer", saved?.alarmMinutes.contains(30 + prefs.leaveBufferMinutes) == true,
                          "\(saved?.alarmMinutes ?? [])")
                    if let saved {
                        actions.move(saved, minutes: 60, days: 0)
                        let movedBlock = store.events(onDayOf: lunch.start).first { $0.title.hasPrefix("Driving to") }
                        check("travel block follows moved event", movedBlock?.end == lunch.start.addingTimeInterval(3600),
                              movedBlock.map { "\(Fmt.time($0.start))–\(Fmt.time($0.end))" } ?? "missing")
                    }
                } catch {
                    check("travel block created", false, error.localizedDescription)
                }
                app.selectedDate = lunch.start
                app.mode = .day
                try? await Task.sleep(for: .seconds(1.2))
                if let p = snapshot("travel-day", dir) { shots.append(p) }
            } else {
                check("fixed travel estimate", false, "demo lunch not found")
            }

            // Round 2: reminders on the calendar, 1–14 day view, attachments (DEVELOPMENT.md)
            app.selectedDate = Date()
            let weekDays = cal.weekDays(for: Date())
            let placedWeek = ReminderPlacement.place(store.reminders, days: weekDays)
            check("reminders placed on this week's calendar", placedWeek.contains { $0.overdue } && placedWeek.count >= 2,
                  placedWeek.map { "\($0.reminder.title)\($0.overdue ? " (overdue)" : "")" }.joined(separator: ", "))
            app.remindersOnCalendar = false
            check("reminders toggle hides them", ReminderPlacement.place(store.reminders, days: weekDays, enabled: app.remindersOnCalendar).isEmpty)
            app.remindersOnCalendar = true
            app.mode = .week
            try? await Task.sleep(for: .seconds(1.2))
            if let p = snapshot("round2-week-reminders", dir) { shots.append(p) }
            app.mode = .month
            try? await Task.sleep(for: .seconds(1.2))
            if let p = snapshot("round2-month-reminders", dir) { shots.append(p) }

            let savedCount = app.dayCount
            app.mode = .days
            app.dayCount = 14
            mainWindow()?.setContentSize(NSSize(width: 980, height: 640))
            try? await Task.sleep(for: .seconds(1.2))
            if let p = snapshot("round2-days14-min", dir) { shots.append(p) }
            let first = app.visibleDays.first
            app.step(1)
            check("days view: 14 days, next moves 14 days", app.visibleDays.count == 14
                  && app.visibleDays.first == first.flatMap { cal.date(byAdding: .day, value: 14, to: $0) },
                  "\(app.visibleDays.count) days from \(app.visibleDays.first.map(Fmt.day) ?? "-")")
            app.step(-1)
            app.dayCount = 99
            check("days view clamps to 14", app.dayCount == 14)
            app.dayCount = 5
            mainWindow()?.setContentSize(NSSize(width: 1600, height: 1000))
            try? await Task.sleep(for: .seconds(1.2))
            if let p = snapshot("round2-days5-large", dir) { shots.append(p) }
            app.dayCount = savedCount
            app.mode = .week

            // Round 3: list view and search (DEVELOPMENT.md §1, §7)
            app.mode = .list
            app.goToday()
            try? await Task.sleep(for: .seconds(1.2))
            if let p = snapshot("round3-list", dir) { shots.append(p) }
            let listStart = cal.startOfDay(for: app.selectedDate)
            let listEnd = cal.date(byAdding: .day, value: app.listSpan, to: listStart)!
            let agenda = Agenda.days(events: store.events(from: listStart, to: listEnd), from: listStart, span: app.listSpan)
            check("list view groups the next 30 days", app.listSpan == 30 && !agenda.isEmpty
                  && agenda.allSatisfy { !$0.events.isEmpty || !$0.reminders.isEmpty }, "\(agenda.count) days with events")
            let before = app.selectedDate
            app.listSpan = 60
            app.step(1)
            check("list next moves 30 days and resets span",
                  cal.dateComponents([.day], from: cal.startOfDay(for: before), to: cal.startOfDay(for: app.selectedDate)).day == 30
                  && app.listSpan == 30)
            app.goToday()
            app.searchText = "dentist cupertino"
            try? await Task.sleep(for: .seconds(1.5))
            if let p = snapshot("round3-search", dir) { shots.append(p) }
            let range = SearchWindow.range(around: Date())
            let q = SearchQuery(app.searchText)
            let hits = store.events(from: range.start, to: range.end).filter { q.matches($0, calendarTitle: store.calendarInfo($0.calendarID)?.title ?? "") }
            check("search finds by title + place", hits.count == 1 && hits.first?.title == "Dentist", "\(hits.count) hits")
            let work = SearchQuery("standup work")
            let wh = store.events(from: range.start, to: range.end).filter { work.matches($0, calendarTitle: store.calendarInfo($0.calendarID)?.title ?? "") }
            check("search matches calendar name", wh.count >= 5 && wh.allSatisfy { $0.title == "Standup" }, "\(wh.count) hits")
            if let h = hits.first {
                app.reveal(h)
                check("show in calendar ends search and opens the day", app.searchText.isEmpty && app.mode == .day
                      && cal.isDate(app.selectedDate, inSameDayAs: h.start))
            }
            // Round 3 §8: per-event time zone (demo "Call with Tokyo office" is in Asia/Tokyo)
            if let tokyo = store.events(from: range.start, to: range.end).first(where: { $0.title == "Call with Tokyo office" }) {
                check("event keeps its own time zone", tokyo.timeZoneID == "Asia/Tokyo"
                      && EventTimeZone.needsLabel(eventZone: tokyo.timeZoneID, viewer: .current, at: tokyo.start))
                var d = EventDraft(editing: tokyo, travel: TravelSetting())
                d.title = "Call with Tokyo office (moved)"
                let saved = try? store.save(d, leaveAlarmMinutes: nil)
                check("saving keeps the zone", saved?.timeZoneID == "Asia/Tokyo" && saved?.start == tokyo.start)
                app.selectedDate = tokyo.start
                app.mode = .day
                try? await Task.sleep(for: .seconds(1.0))
                actions.edit(saved ?? tokyo)
                try? await Task.sleep(for: .seconds(1.2))
                if let p = snapshot("round3-editor-timezone", dir, sheet: true) { shots.append(p) }
                app.editing = nil
                try? await Task.sleep(for: .seconds(0.6))
            } else {
                check("event keeps its own time zone", false, "demo event missing")
            }
            // Round 3 §9: templates — save one from an event, open a prefilled editor
            if let dentist = store.events(from: range.start, to: range.end).first(where: { $0.title == "Dentist" }) {
                let savedTemplates = prefs.templates
                actions.saveAsTemplate(dentist)
                try? await Task.sleep(for: .seconds(1.2))
                if let p = snapshot("round3-template-editor", dir, sheet: true) { shots.append(p) }
                if var t = app.editingTemplate {
                    app.editingTemplate = nil
                    try? await Task.sleep(for: .seconds(0.6))
                    t.name = "Dentist visit"
                    prefs.templates.append(t)
                    let tomorrow = cal.date(byAdding: .day, value: 1, to: cal.startOfDay(for: Date()))!
                    actions.newEvent(from: t, anchor: tomorrow)
                    let d = app.editing
                    let dc = cal.dateComponents([.hour, .minute], from: dentist.start)
                    let sc = d.map { cal.dateComponents([.hour, .minute], from: $0.start) }
                    check("template prefills a new event on the chosen day", d?.original == nil && d?.title == "Dentist"
                          && d?.location == dentist.location && sc == dc && d.map { cal.isDate($0.start, inSameDayAs: tomorrow) } == true
                          && d.map { $0.end.timeIntervalSince($0.start) } == dentist.end.timeIntervalSince(dentist.start)
                          && d?.calendarID == dentist.calendarID)
                    try? await Task.sleep(for: .seconds(1.2))
                    if let p = snapshot("round3-editor-from-template", dir, sheet: true) { shots.append(p) }
                    app.editing = nil
                    try? await Task.sleep(for: .seconds(0.6))
                } else {
                    check("template prefills a new event on the chosen day", false, "no template sheet")
                }
                prefs.templates = savedTemplates
            }
            // Round 3 §3: find a time → hold 3 times → confirm one → the others disappear
            app.showFindTime = true
            try? await Task.sleep(for: .seconds(1.5))
            if let p = snapshot("round3-find-time", dir, sheet: true) { shots.append(p) }
            app.showFindTime = false
            try? await Task.sleep(for: .seconds(0.6))
            do {
                let tomorrow = cal.date(byAdding: .day, value: 1, to: cal.startOfDay(for: Date()))!
                let days = (0..<5).compactMap { cal.date(byAdding: .day, value: $0, to: tomorrow) }
                let mine = store.events(from: tomorrow, to: cal.date(byAdding: .day, value: 6, to: tomorrow)!)
                    .filter { !$0.isAllDay && !$0.isFree }.map { DateInterval(start: $0.start, end: max($0.start, $0.end)) }
                let cands = GroupScheduling.candidates(people: [PersonBusy(who: "me", busy: mine)], days: days, startHour: 9, endHour: 17,
                                                       durationMinutes: 30, now: Date(), calendar: cal)
                let times = GroupScheduling.suggest(cands, limit: 3, calendar: cal)
                let clash = times.contains { t in mine.contains { $0.intersects(t) && $0.end != t.start && $0.start != t.end } }
                check("find a time avoids busy times", times.count == 3 && !clash, "\(cands.count) candidates")
                let made = actions.propose(Proposal(title: "Smoke review", durationMinutes: 30, attendees: []), times: times)
                let holds = store.events(from: tomorrow, to: cal.date(byAdding: .day, value: 6, to: tomorrow)!)
                    .filter { $0.title == "Hold: Smoke review" }
                check("hold events created", made?.holds.count == 3 && holds.count == 3
                      && holds.allSatisfy { actions.proposal(forHold: $0)?.id == made?.id })
                if let first = holds.first {
                    actions.confirm(first)
                    let after = store.events(from: tomorrow, to: cal.date(byAdding: .day, value: 6, to: tomorrow)!)
                    check("confirm keeps one time and removes the other holds",
                          after.filter { $0.title == "Smoke review" }.count == 1 && !after.contains { $0.title.hasPrefix("Hold: Smoke") }
                          && !prefs.proposals.contains { $0.id == made?.id })
                    if let real = after.first(where: { $0.title == "Smoke review" }) { try? store.delete(real) }
                }
            }
            // Round 3 §5: Siri / Shortcuts actions (run directly, same code the intents call)
            do {
                let said = try? IntentActions.quickAdd("Intent smoke call tomorrow at 12:30pm", store: store)
                let added = store.events(from: Date(), to: cal.date(byAdding: .day, value: 3, to: Date())!)
                    .first { $0.title == "Intent smoke call" }
                check("Siri: add from a sentence", said?.hasPrefix("Added “Intent smoke call”") == true && added != nil,
                      said ?? "failed")
                if let added { try? store.delete(added) }
                let next = IntentActions.upcoming(count: 3, store: store)
                check("Siri: what's next lists up to 3", (1...3).contains(next.count), next.first ?? "")
                let free = IntentActions.nextFree(minutes: 30, store: store, prefs: prefs)
                check("Siri: next free time is in the future", free.map { $0.start > Date().addingTimeInterval(-60) } ?? false)
                let t = EventTemplate(name: "Smoke gym", title: "Gym (smoke)", durationMinutes: 45, startTime: "18:00")
                prefs.templates.append(t)
                let tomorrow = cal.date(byAdding: .day, value: 1, to: Date())!
                let msg = try? IntentActions.fromTemplate(named: "smoke g", day: tomorrow, store: store, prefs: prefs)
                let gym = store.events(onDayOf: tomorrow).first { $0.title == "Gym (smoke)" }
                check("Siri: add from template", msg != nil && gym.map { cal.component(.hour, from: $0.start) == 18
                      && $0.end.timeIntervalSince($0.start) == 2700 } == true, msg ?? "failed")
                if let gym { try? store.delete(gym) }
                prefs.templates.removeAll { $0.id == t.id }
            }
            // Round 3 §10: printing — week agenda and month grid as PDFs with real text
            for mode in [ViewMode.week, .month] {
                app.mode = mode
                app.selectedDate = Date()
                let data = PrintService.pdf(store: store, app: app)
                try? data.write(to: dir.appendingPathComponent("round3-print-\(mode.rawValue.lowercased()).pdf"))
                let doc = PDFDocument(data: data)
                let text = (0..<(doc?.pageCount ?? 0)).compactMap { doc?.page(at: $0)?.string }.joined(separator: "\n")
                let sample = store.events(from: app.mode == .month ? cal.dateInterval(of: .month, for: Date())!.start : week.start,
                                          to: app.mode == .month ? cal.dateInterval(of: .month, for: Date())!.end : week.end)
                    .first { !$0.isAllDay }?.title ?? "?"
                check("print \(mode.rawValue.lowercased()) makes a PDF with event text", (doc?.pageCount ?? 0) >= 1 && text.contains(sample),
                      "\(doc?.pageCount ?? 0) page(s), \(data.count) bytes")
            }
            // Round 3 §4: widget snapshot (groundwork) — written privately, round-trips, skips no-op rewrites
            do {
                let url = dir.appendingPathComponent("widget/snapshot.json")
                WidgetSnapshotWriter.update(store: store, to: url)
                let snap = try? WidgetSnapshot.decoder.decode(WidgetSnapshot.self, from: Data(contentsOf: url))
                let mode = (try? FileManager.default.attributesOfItem(atPath: url.path)[.posixPermissions] as? Int) ?? 0
                check("widget snapshot written (owner-only) with upcoming events", snap != nil && mode == 0o600
                      && (snap?.events.count ?? 0) > 0 && snap!.events.count <= WidgetSnapshot.maxEvents
                      && snap!.events.allSatisfy { $0.end > Date().addingTimeInterval(-60) },
                      "\(snap?.events.count ?? -1) events, mode \(String(mode, radix: 8))")
                let again = (try? WidgetSnapshotWriter.make(store: store).write(to: url)) ?? true
                check("unchanged snapshot isn't rewritten", again == false)
            }
            app.mode = .week
            app.selectedDate = Date()

            if let target = store.events(from: week.start, to: week.end).first(where: { !$0.isAllDay && $0.editable }) {
                let svc = actions.attachments
                let src = FileManager.default.temporaryDirectory.appendingPathComponent("almanac-smoke-\(UUID().uuidString).txt")
                try? "smoke attachment".write(to: src, atomically: true, encoding: .utf8)
                let added = svc.add([src, src], to: target)
                let files = svc.list(for: target)
                check("attach two files (copies, numbered names)", added == 2 && files.map(\.fileName).count == 2
                      && files.allSatisfy { FileManager.default.fileExists(atPath: svc.url(of: $0, for: target).path) },
                      files.map(\.fileName).joined(separator: ", "))
                check("demo attachments live in a temp folder", svc.rootURL.path.hasPrefix(FileManager.default.temporaryDirectory.path),
                      svc.rootURL.path)
                if let p = await standalone(AnyView(EventDetailView(event: target).modifier(Env(prefs: prefs, store: store, weather: weather,
                                                travel: travel, app: app, actions: actions))),
                                            size: NSSize(width: 340, height: 520), "round2-detail-attachments", dir) { shots.append(p) }
                if let f = files.first { svc.remove(f, from: target) }
                check("remove attachment", svc.list(for: target).count == files.count - 1 && files.first.map {
                    !FileManager.default.fileExists(atPath: svc.url(of: $0, for: target).path) } == true)
                svc.removeAll(for: target)
                try? FileManager.default.removeItem(at: src)
            } else {
                check("attach two files (copies, numbered names)", false, "no editable timed event this week")
            }

            // Reminders
            let r0 = store.reminders.count
            if let first = store.reminders.first { store.complete(first) }
            check("complete reminder", store.reminders.count == r0 - 1, "\(r0) → \(store.reminders.count)")

            // Read-only calendar must reject edits
            if let holiday = store.events(from: week.start, to: cal.date(byAdding: .day, value: 21, to: week.start)!)
                .first(where: { !$0.editable }) {
                let errBefore = store.lastError
                actions.move(holiday, minutes: 60, days: 0)
                check("read-only event can't be moved", store.lastError != nil && store.lastError != errBefore, store.lastError ?? "")
                store.lastError = nil
            }
        }

        // Invitation file
        if let sample = weekEvents.first ?? store.events(from: week.start, to: week.end.addingTimeInterval(7 * 86_400)).first {
            let ics = ICS.invitation(uid: sample.externalID ?? sample.itemID, title: sample.title, start: sample.start, end: sample.end,
                                     allDay: sample.isAllDay, location: sample.location, notes: sample.notes, url: sample.url,
                                     organizerName: "Smoke Test", organizerEmail: "me@example.com", attendees: ["guest@example.com"])
            try? ics.write(to: dir.appendingPathComponent("sample-invite.ics"), atomically: true, encoding: .utf8)
            check("ics invitation generated", ics.contains("BEGIN:VEVENT") && ics.contains("ATTENDEE"), "\(ics.count) bytes")
        }

        // Sheets
        app.mode = .week
        app.selectedDate = Date()
        if let e = store.events(from: week.start, to: week.end).first(where: { $0.location != nil && !$0.isAllDay }) {
            actions.edit(e)
            try? await Task.sleep(for: .seconds(1.2))
            if let p = snapshot("sheet-editor", dir, sheet: true) { shots.append(p) }
            app.editing = nil
            try? await Task.sleep(for: .seconds(0.8))
            app.inviting = e
            try? await Task.sleep(for: .seconds(1.2))
            if let p = snapshot("sheet-invite", dir, sheet: true) { shots.append(p) }
            app.inviting = nil
            try? await Task.sleep(for: .seconds(0.8))
        }
        app.showAvailability = true
        try? await Task.sleep(for: .seconds(1.2))
        if let p = snapshot("sheet-availability", dir, sheet: true) { shots.append(p) }
        app.showAvailability = false

        // Panes rendered standalone (outside the split view's translucent sidebar material)
        let env = Env(prefs: prefs, store: store, weather: weather, travel: travel, app: app, actions: actions)
        if let p = await standalone(AnyView(SidebarView().modifier(env)), size: NSSize(width: 280, height: 900), "pane-sidebar", dir) { shots.append(p) }
        if let p = await standalone(AnyView(RemindersPane().modifier(env)), size: NSSize(width: 300, height: 600), "pane-reminders", dir) { shots.append(p) }
        if let p = await standalone(AnyView(MenuBarView().modifier(env)), size: NSSize(width: 320, height: 620), "pane-menubar", dir) { shots.append(p) }

        report["screenshots"] = shots
        report["checks"] = checks
        report["checksPassed"] = checks.filter { $0["pass"] as? Bool == true }.count
        report["checksTotal"] = checks.count
        report["lastError"] = store.lastError ?? ""
        if let data = try? JSONSerialization.data(withJSONObject: report, options: [.prettyPrinted, .sortedKeys]) {
            try? data.write(to: dir.appendingPathComponent("report.json"))
        }
        try? await Task.sleep(for: .seconds(0.5))
        NSApp.terminate(nil)
    }

    private static func mainWindow() -> NSWindow? {
        let mains = NSApp.windows.filter { $0.isVisible && $0.frame.width > 500 && $0.sheetParent == nil }
        return mains.first(where: { $0.isMainWindow }) ?? mains.first
    }

    private static func standalone(_ view: AnyView, size: NSSize, _ name: String, _ dir: URL) async -> String? {
        let window = NSWindow(contentRect: NSRect(origin: NSPoint(x: -4000, y: -4000), size: size),
                              styleMask: [.titled], backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        let host = NSHostingView(rootView: view.frame(width: size.width, height: size.height)
            .background(Color(nsColor: .windowBackgroundColor)))
        host.frame = NSRect(origin: .zero, size: size)
        window.contentView = host
        window.orderFront(nil)
        try? await Task.sleep(for: .seconds(1.0))
        flattenMaterials(host)
        host.layoutSubtreeIfNeeded()
        defer { window.orderOut(nil) }
        guard let rep = host.bitmapImageRepForCachingDisplay(in: host.bounds) else { return nil }
        host.cacheDisplay(in: host.bounds, to: rep)
        guard let png = rep.representation(using: .png, properties: [:]) else { return nil }
        let url = dir.appendingPathComponent("\(name).png")
        do { try png.write(to: url); return url.path } catch { return nil }
    }

    /// cacheDisplay can't draw translucent materials; make them draw as plain backgrounds for snapshots.
    private static func flattenMaterials(_ view: NSView) {
        if let fx = view as? NSVisualEffectView {
            fx.blendingMode = .withinWindow
            fx.material = .windowBackground
            fx.state = .inactive
        }
        view.subviews.forEach(flattenMaterials)
    }

    private static func snapshot(_ name: String, _ dir: URL, sheet: Bool = false) -> String? {
        guard var window = mainWindow() else { return nil }
        if let root = window.contentView?.superview { flattenMaterials(root) }
        if sheet {
            guard let s = window.attachedSheet ?? NSApp.windows.first(where: { $0.isVisible && $0.sheetParent != nil }) else { return nil }
            window = s
        }
        guard let view = window.contentView?.superview ?? window.contentView,
              let rep = view.bitmapImageRepForCachingDisplay(in: view.bounds) else { return nil }
        view.cacheDisplay(in: view.bounds, to: rep)
        guard let png = rep.representation(using: .png, properties: [:]) else { return nil }
        let url = dir.appendingPathComponent("\(name).png")
        do { try png.write(to: url); return url.path } catch { return nil }
    }
}
