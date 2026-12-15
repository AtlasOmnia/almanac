import AppKit
import SwiftUI
import UniformTypeIdentifiers

// MARK: - Sidebar

struct SidebarView: View {
    @Environment(CalendarStore.self) private var store
    @Environment(AppState.self) private var app
    @Environment(Preferences.self) private var prefs
    @Environment(\.almanacTheme) private var theme
    @State private var displayedMonth = Date()

    var body: some View {
        @Bindable var prefs = prefs
        let cal = Calendar.current
        let grid = cal.monthGrid(for: displayedMonth)
        let busy = store.busyDays(from: grid.first!, to: cal.date(byAdding: .day, value: 1, to: grid.last!)!)

        List {
            Section {
                VStack(spacing: 6) {
                    HStack {
                        Button { shift(-1) } label: { Image(systemName: "chevron.left") }.buttonStyle(.borderless)
                        Spacer()
                        Text(displayedMonth.formatted(.dateTime.month(.wide).year())).font(.headline)
                        Spacer()
                        Button { shift(1) } label: { Image(systemName: "chevron.right") }.buttonStyle(.borderless)
                    }
                    MiniMonthView(month: displayedMonth, selected: app.selectedDate, busyDays: busy) { app.selectedDate = $0 }
                }
                .padding(.vertical, 4)
            }

            Section("Up Next") { UpNextList(limit: 8) }

            Section("Calendar Set") {
                Picker("Calendar Set", selection: $prefs.activeSetID) {
                    Text("All Calendars").tag(UUID?.none)
                    ForEach(prefs.calendarSets) { Text($0.name).tag(UUID?.some($0.id)) }
                }
                .labelsHidden()
                if prefs.calendarSets.isEmpty {
                    Text("Create sets like “Work” or “Family” in Settings.").font(.caption).foregroundStyle(.secondary)
                }
            }

            ForEach(store.sourceGroups) { group in
                Section(group.title) {
                    ForEach(group.calendars) { c in
                        Toggle(isOn: visibility(c)) {
                            HStack(spacing: 6) {
                                Circle().fill(Color(hex: c.colorHex)).frame(width: 9, height: 9)
                                Text(c.title).lineLimit(1)
                                if !c.writable { Image(systemName: "lock.fill").font(.caption2).foregroundStyle(.tertiary) }
                            }
                        }
                        .toggleStyle(.checkbox)
                        .disabled(prefs.activeSetID != nil)
                    }
                }
            }
        }
        .listStyle(.sidebar)
        .scrollContentBackground(.hidden)
        .background(theme.surface)
        .smokeOpaque()
        .onChange(of: app.selectedDate) { displayedMonth = app.selectedDate }
    }

    private func shift(_ n: Int) {
        displayedMonth = Calendar.current.date(byAdding: .month, value: n, to: displayedMonth) ?? displayedMonth
    }

    private func visibility(_ c: CalendarInfo) -> Binding<Bool> {
        Binding(
            get: { !prefs.hiddenCalendarKeys.contains(c.stableKey) },
            set: { visible in
                if visible { prefs.hiddenCalendarKeys.remove(c.stableKey) } else { prefs.hiddenCalendarKeys.insert(c.stableKey) }
            }
        )
    }
}

struct UpNextList: View {
    @Environment(CalendarStore.self) private var store
    @Environment(AppState.self) private var app
    @Environment(TravelService.self) private var travel
    let limit: Int

    var body: some View {
        let now = Date()
        let all = store.events(from: now, to: now.addingTimeInterval(7 * 86_400))
        let events = Array(all.filter { $0.end > now }.sorted { $0.start < $1.start }.prefix(limit))
        if events.isEmpty {
            Text("Nothing in the next 7 days").font(.caption).foregroundStyle(.secondary)
        }
        ForEach(events) { e in
            HStack(alignment: .top, spacing: 6) {
                RoundedRectangle(cornerRadius: 1.5).fill(store.color(for: e.calendarID)).frame(width: 3, height: 28)
                VStack(alignment: .leading, spacing: 1) {
                    Text(e.title).font(.callout).lineLimit(1)
                    Text(relative(e)).font(.caption).foregroundStyle(.secondary)
                    if let t = travel.estimate(for: e, dayEvents: all) {
                        Label("Leave by \(Fmt.time(TravelPlanner.leaveBy(e, minutes: t.minutes)))", systemImage: t.transport.symbol)
                            .font(.caption2).foregroundStyle(.orange)
                    }
                }
            }
            .contentShape(Rectangle())
            .onTapGesture { app.selectedDate = e.start }
        }
    }

    private func relative(_ e: CalEvent) -> String {
        let cal = Calendar.current
        let day = cal.isDateInToday(e.start) ? "Today" : cal.isDateInTomorrow(e.start) ? "Tomorrow" : Fmt.day(e.start)
        if e.isAllDay { return "\(day) · All day" }
        if e.start <= Date() { return "Now · until \(Fmt.time(e.end))" }
        return "\(day) · \(Fmt.time(e.start))"
    }
}

// MARK: - Mini month

struct MiniMonthView: View {
    @Environment(\.almanacTheme) private var theme
    let month: Date
    var selected: Date?
    var busyDays: Set<Date> = []
    var onSelect: (Date) -> Void

    var body: some View {
        let cal = Calendar.current
        let grid = cal.monthGrid(for: month)
        let m = cal.component(.month, from: month)
        let cols = Array(repeating: GridItem(.flexible(), spacing: 0), count: 7)

        LazyVGrid(columns: cols, spacing: 2) {
            ForEach(Array(cal.orderedVeryShortWeekdaySymbols.enumerated()), id: \.offset) { _, s in
                Text(s).font(.caption2.bold()).foregroundStyle(theme.textSecondary)
            }
            ForEach(grid, id: \.self) { day in
                let isToday = cal.isDateInToday(day)
                let isSelected = selected.map { cal.isDate($0, inSameDayAs: day) } ?? false
                VStack(spacing: 1) {
                    Text("\(cal.component(.day, from: day))")
                        .font(.caption.monospacedDigit())
                        .fontWeight(isToday ? .bold : .regular)
                        .foregroundStyle(isSelected ? Color.white : isToday ? theme.accentColor
                                         : cal.component(.month, from: day) == m ? theme.textPrimary : theme.textSecondary.opacity(0.6))
                        .frame(width: 22, height: 20)
                        .background(Circle().fill(isSelected ? theme.accentColor : .clear))
                    Circle().fill(busyDays.contains(day) ? theme.textSecondary : .clear).frame(width: 3, height: 3)
                }
                .contentShape(Rectangle())
                .onTapGesture { onSelect(day) }
            }
        }
    }
}

// MARK: - Event popover + context menu

struct EventInteractions: ViewModifier {
    let event: CalEvent
    @State private var show = false

    func body(content: Content) -> some View {
        content
            .contentShape(Rectangle())
            .onTapGesture { show = true }
            .popover(isPresented: $show, arrowEdge: .trailing) {
                EventDetailView(event: event) { show = false }
            }
            .contextMenu { EventMenu(event: event) }
    }
}

extension View {
    func eventInteractions(_ e: CalEvent) -> some View { modifier(EventInteractions(event: e)) }
}

struct EventMenu: View {
    @Environment(Actions.self) private var actions
    @Environment(CalendarStore.self) private var store
    @Environment(AppState.self) private var app
    let event: CalEvent

    var body: some View {
        if let link = event.conference {
            Button("Join \(link.service)") { NSWorkspace.shared.open(link.url) }
            Divider()
        }
        if let p = actions.proposal(forHold: event) {
            Button("Confirm This Time") { actions.confirm(event) }
            Button("Cancel Proposal (remove \(p.holds.count) holds)", role: .destructive) { actions.cancelProposal(event) }
            Divider()
        }
        if event.editable { Button("Edit…") { actions.edit(event) } }
        Button("Duplicate") { actions.duplicate(event) }
        Button("Save as Template…") { actions.saveAsTemplate(event) }
        if event.editable {
            Menu("Move to Calendar") {
                ForEach(store.writableCalendars.filter { $0.id != event.calendarID }) { c in
                    Button(c.title) { actions.changeCalendar(event, to: c.id) }
                }
            }
        }
        Button("Send Invitation…") { app.inviting = event }
        Button("Copy Details") { actions.copyDetails(event) }
        if event.editable {
            Divider()
            Button("Delete", role: .destructive) { actions.delete(event) }
        }
    }
}

struct EventDetailView: View {
    @Environment(CalendarStore.self) private var store
    @Environment(Actions.self) private var actions
    @Environment(AppState.self) private var app
    @Environment(Preferences.self) private var prefs
    @Environment(TravelService.self) private var travel
    let event: CalEvent
    var dismiss: () -> Void = {}

    var body: some View {
        let dayEvents = store.events(onDayOf: event.start)
        VStack(alignment: .leading, spacing: 10) {
            HStack(alignment: .firstTextBaseline) {
                Circle().fill(store.color(for: event.calendarID)).frame(width: 10, height: 10)
                Text(event.title.isEmpty ? "Untitled" : event.title).font(.title3.bold()).textSelection(.enabled)
            }
            Label(Fmt.range(start: event.start, end: event.end, allDay: event.isAllDay), systemImage: "clock")
            if !event.isAllDay, EventTimeZone.needsLabel(eventZone: event.timeZoneID, viewer: .current, at: event.start),
               let tz = event.timeZoneID.flatMap(TimeZone.init(identifier:)) {
                Label("\(EventTimeZone.range(start: event.start, end: event.end, zone: tz)) · \(EventTimeZone.city(tz.identifier)) time",
                      systemImage: "globe.americas")
                    .foregroundStyle(.secondary)
                    .accessibilityIdentifier("detail-event-zone")
            }
            if let tz = prefs.secondaryTimeZone, !event.isAllDay {
                Label("\(Fmt.time(event.start, tz: tz)) – \(Fmt.time(event.end, tz: tz)) \(tz.abbreviation(for: event.start) ?? tz.identifier)",
                      systemImage: "globe")
                    .foregroundStyle(.secondary)
            }
            if event.isRecurring { Label("Repeats \(event.recurrence?.rawValue ?? "")", systemImage: "repeat").foregroundStyle(.secondary) }
            Label(store.calendarInfo(event.calendarID)?.title ?? "", systemImage: "calendar").foregroundStyle(.secondary)
            if event.isFree { Label("Shown as free", systemImage: "circle.dashed").foregroundStyle(.secondary) }

            if let loc = event.location, !loc.isEmpty {
                HStack {
                    Label(loc, systemImage: "mappin.and.ellipse").textSelection(.enabled)
                    Spacer()
                    Button("Directions") {
                        let q = loc.addingPercentEncoding(withAllowedCharacters: .urlQueryAllowed) ?? ""
                        if let url = URL(string: "https://maps.apple.com/?daddr=\(q)") { NSWorkspace.shared.open(url) }
                    }
                    .controlSize(.small)
                }
            }
            if let t = travel.estimate(for: event, dayEvents: dayEvents) {
                Label {
                    Text("\(t.minutes) min \(t.transport.label.lowercased())\(t.origin.map { " from \($0)" } ?? "") · leave by \(Fmt.time(TravelPlanner.leaveBy(event, minutes: t.minutes)))")
                } icon: { Image(systemName: t.transport.symbol) }
                .foregroundStyle(.orange)
            } else if let err = travel.error(for: event, dayEvents: dayEvents) {
                Label(err, systemImage: "car").font(.caption).foregroundStyle(.secondary)
            }
            if let link = event.conference {
                Button { NSWorkspace.shared.open(link.url) } label: {
                    Label("Join \(link.service)", systemImage: "video.fill").frame(maxWidth: .infinity)
                }
                .buttonStyle(.borderedProminent)
            } else if let url = event.url {
                Link(destination: url) { Label(url.absoluteString, systemImage: "link").lineLimit(1) }
            }
            if !event.attendees.isEmpty {
                Label(event.attendees.joined(separator: ", "), systemImage: "person.2").lineLimit(3)
            }
            if let notes = event.notes, !notes.isEmpty {
                ScrollView { Text(notes).font(.callout).textSelection(.enabled).frame(maxWidth: .infinity, alignment: .leading) }
                    .frame(maxHeight: 120)
            }
            Divider()
            AttachmentsSection(event: event, compact: true)
            Divider()
            HStack {
                if event.editable { Button("Edit") { dismiss(); actions.edit(event) } }
                Button("Invite…") { dismiss(); app.inviting = event }
                Spacer()
                if event.editable {
                    Button("Delete", role: .destructive) { dismiss(); actions.delete(event) }
                }
            }
        }
        .padding(16)
        .frame(width: 340)
    }
}

// MARK: - Editor

struct EventEditorView: View {
    @Environment(CalendarStore.self) private var store
    @Environment(Actions.self) private var actions
    @Environment(Preferences.self) private var prefs
    @Environment(\.dismiss) private var dismiss
    @State var draft: EventDraft
    @State private var error: String?
    @State private var saving = false

    /// Keeps the typed clock times when the zone changes (9:00 New York → 9:00 Los Angeles).
    private func changeZone(_ new: String?) {
        let old = draft.timeZoneID.flatMap(TimeZone.init(identifier:)) ?? .current
        let to = new.flatMap(TimeZone.init(identifier:)) ?? .current
        let length = draft.end.timeIntervalSince(draft.start)
        draft.start = EventTimeZone.keepWallClock(draft.start, from: old, to: to)
        draft.end = draft.start.addingTimeInterval(length)
        draft.timeZoneID = new
    }

    private static let alertChoices = [0, 5, 10, 15, 30, 60, 120, 1440]

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(draft.original == nil ? "New Event" : "Edit Event").font(.title2.bold())
            Form {
                Section {
                    TextField("Title", text: $draft.title)
                    TextField("Location", text: $draft.location)
                    Toggle("All-day", isOn: $draft.isAllDay)
                    Group {
                        DatePicker("Starts", selection: $draft.start,
                                   displayedComponents: draft.isAllDay ? [.date] : [.date, .hourAndMinute])
                        DatePicker("Ends", selection: $draft.end, in: draft.start...,
                                   displayedComponents: draft.isAllDay ? [.date] : [.date, .hourAndMinute])
                    }
                    // Times are shown and typed in the event's own zone.
                    .environment(\.timeZone, draft.isAllDay ? .current : draft.timeZoneID.flatMap(TimeZone.init(identifier:)) ?? .current)
                    if !draft.isAllDay {
                        TimeZonePicker(zoneID: Binding(get: { draft.timeZoneID }, set: changeZone))
                        if EventTimeZone.needsLabel(eventZone: draft.timeZoneID, viewer: .current, at: draft.start) {
                            Text("Your time: \(Fmt.range(start: draft.start, end: draft.end, allDay: false))")
                                .font(.caption).foregroundStyle(.secondary)
                                .accessibilityIdentifier("editor-local-time")
                        }
                    }
                    Picker("Repeat", selection: $draft.recurrence) {
                        Text("Never").tag(Recurrence?.none)
                        ForEach(Recurrence.allCases, id: \.self) { Text($0.rawValue.capitalized).tag(Recurrence?.some($0)) }
                    }
                    Picker("Alert", selection: $draft.alertMinutes) {
                        Text("None").tag(Int?.none)
                        ForEach(Self.alertChoices, id: \.self) { m in Text(alertLabel(m)).tag(Int?.some(m)) }
                    }
                    Picker("Calendar", selection: $draft.calendarID) {
                        ForEach(store.writableCalendars) { c in Text(c.title).tag(String?.some(c.id)) }
                    }
                }
                if !draft.isAllDay {
                    Section("Travel time") {
                        Picker("Travel", selection: $draft.travel.mode) {
                            Text("None").tag(TravelSetting.Mode.none)
                            Text("Fixed").tag(TravelSetting.Mode.fixed)
                            Text("Automatic (Apple Maps)").tag(TravelSetting.Mode.automatic)
                        }
                        if draft.travel.mode == .fixed {
                            Picker("Duration", selection: $draft.travel.fixedMinutes) {
                                ForEach(TravelSetting.fixedChoices, id: \.self) { Text("\($0) min").tag($0) }
                            }
                        }
                        if draft.travel.mode != .none {
                            Picker("By", selection: $draft.travel.transport) {
                                ForEach(Transport.allCases) { Label($0.label, systemImage: $0.symbol).tag($0) }
                            }
                            Toggle("“Time to leave” alert (+\(prefs.leaveBufferMinutes) min buffer)", isOn: $draft.travel.leaveAlert)
                            Toggle("Block travel time in the calendar", isOn: $draft.travel.blockInCalendar)
                            if draft.travel.mode == .automatic {
                                Text(prefs.homeAddress.isEmpty
                                     ? "Starts from your previous event’s location. Set a home address in Settings → Travel for the first trip of the day."
                                     : "Starts from your previous event’s location, or from home (\(prefs.homeAddress)).")
                                    .font(.caption).foregroundStyle(.secondary)
                            }
                        }
                    }
                }
                Section {
                    TextField("Video call or URL", text: $draft.urlString)
                    TextField("Notes", text: $draft.notes, axis: .vertical).lineLimit(3...8)
                }
                Section {
                    if let original = draft.original {
                        AttachmentsSection(event: original)
                    } else {
                        PendingAttachmentsSection(urls: $draft.pendingAttachments)
                    }
                }
            }
            .formStyle(.grouped)
            if let error { Text(error).font(.caption).foregroundStyle(.red) }
            HStack {
                if let e = draft.original {
                    Button("Delete", role: .destructive) { actions.delete(e); dismiss() }
                }
                Spacer()
                if saving { ProgressView().controlSize(.small) }
                Button("Cancel") { dismiss() }.keyboardShortcut(.cancelAction)
                Button("Save") {
                    saving = true
                    Task {
                        do { try await actions.save(draft); dismiss() } catch { self.error = error.localizedDescription }
                        saving = false
                    }
                }
                .keyboardShortcut(.defaultAction)
                .disabled(saving)
            }
        }
        .padding(20)
        .frame(width: 480, height: 640)
        .onAppear {
            if draft.calendarID == nil { draft.calendarID = store.defaultEventCalendarID }
            if draft.original == nil, prefs.autoTravelForLocations, draft.travel.mode == .none {
                draft.travel = TravelSetting(mode: .automatic, transport: prefs.defaultTransport)
            }
        }
        .onChange(of: draft.start) { old, new in
            draft.end = draft.end.addingTimeInterval(new.timeIntervalSince(old))
        }
    }

    private func alertLabel(_ m: Int) -> String {
        switch m {
        case 0: "At time of event"
        case 60: "1 hour before"
        case 120: "2 hours before"
        case 1440: "1 day before"
        default: "\(m) minutes before"
        }
    }
}

// MARK: - Invitations

struct InviteSheet: View {
    @Environment(Preferences.self) private var prefs
    @Environment(\.dismiss) private var dismiss
    let event: CalEvent
    @State private var recipients = ""
    @State private var message = ""
    @State private var status: String?

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("Send Invitation").font(.title2.bold())
            Text("\(event.title) · \(Fmt.range(start: event.start, end: event.end, allDay: event.isAllDay))")
                .foregroundStyle(.secondary)
            Form {
                TextField("To (emails, comma-separated)", text: $recipients)
                TextField("Message", text: $message, axis: .vertical).lineLimit(3...6)
            }
            .formStyle(.grouped)
            Text("Opens a new email with a standard calendar invitation (.ics) attached. Recipients can add it to Google, Outlook or Apple Calendar. Their replies come back by email; Almanac doesn’t track RSVPs yet.")
                .font(.caption).foregroundStyle(.secondary)
            if prefs.myEmail.isEmpty {
                Text("Tip: add your name and email in Settings → Invitations so you’re listed as the organizer.")
                    .font(.caption).foregroundStyle(.orange)
            }
            if let status { Text(status).font(.caption).foregroundStyle(.red) }
            HStack {
                Spacer()
                Button("Cancel") { dismiss() }.keyboardShortcut(.cancelAction)
                Button("Compose in Mail") { compose() }
                    .keyboardShortcut(.defaultAction)
                    .disabled(emails.isEmpty)
            }
        }
        .padding(20)
        .frame(width: 480)
        .onAppear {
            recipients = event.attendeeEmails.joined(separator: ", ")
            message = "You’re invited: \(event.title)"
        }
    }

    private var emails: [String] {
        recipients.split(whereSeparator: { $0 == "," || $0 == ";" || $0 == " " })
            .map(String.init).filter { $0.contains("@") }
    }

    private func compose() {
        let ics = ICS.invitation(uid: event.externalID ?? "\(event.itemID)@almanac.local", title: event.title,
                                 start: event.start, end: event.end, allDay: event.isAllDay,
                                 location: event.location, notes: event.notes, url: event.conference?.url ?? event.url,
                                 organizerName: prefs.myName.isEmpty ? nil : prefs.myName,
                                 organizerEmail: prefs.myEmail.isEmpty ? nil : prefs.myEmail, attendees: emails)
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("Almanac-Invites", isDirectory: true)
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        let safe = event.title.components(separatedBy: CharacterSet.alphanumerics.inverted).filter { !$0.isEmpty }.joined(separator: "-")
        let file = dir.appendingPathComponent("\(safe.isEmpty ? "invite" : safe).ics")
        do {
            try ics.write(to: file, atomically: true, encoding: .utf8)
        } catch {
            status = error.localizedDescription
            return
        }
        guard let service = NSSharingService(named: .composeEmail) else {
            status = "No email app is set up."
            return
        }
        service.recipients = emails
        service.subject = "Invitation: \(event.title) @ \(Fmt.range(start: event.start, end: event.end, allDay: event.isAllDay))"
        var body = message
        if let c = event.conference { body += "\n\nJoin \(c.service): \(c.url.absoluteString)" }
        if let l = event.location, !l.isEmpty { body += "\nWhere: \(l)" }
        service.perform(withItems: [body, file])
        dismiss()
    }
}


/// Event time zone: floating, this Mac's zone, the event's current zone, then common cities.
struct TimeZonePicker: View {
    @Binding var zoneID: String?

    var body: some View {
        let now = Date()
        let here = TimeZone.current.identifier
        let extra = zoneID.flatMap { id in (id == here || EventTimeZone.common.contains { $0.id == id }) ? nil : id }
        Picker("Time zone", selection: $zoneID) {
            Text("This Mac (\(EventTimeZone.city(here)))").tag(String?.some(here))
            if let extra { Text("\(EventTimeZone.city(extra)) · \(EventTimeZone.offsetLabel(TimeZone(identifier: extra) ?? .current, at: now))").tag(String?.some(extra)) }
            Text("Floating (same clock time everywhere)").tag(String?.none)
            Divider()
            ForEach(EventTimeZone.common.filter { $0.id != here }, id: \.id) { z in
                Text("\(z.city) · \(EventTimeZone.offsetLabel(TimeZone(identifier: z.id)!, at: now))").tag(String?.some(z.id))
            }
        }
        .accessibilityIdentifier("editor-time-zone")
    }
}
